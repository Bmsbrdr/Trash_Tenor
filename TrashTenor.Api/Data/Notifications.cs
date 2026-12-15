using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.WebUtilities;
using System.Security.Cryptography;
using System.Text.Json;
using TrashTenor.Shared;
using TrashTenor.Api.Calendar;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;

namespace TrashTenor.Api.Data;

public record PushInput(int PersonId, string Endpoint, string Auth, string P256dh, bool Early, bool Late, bool Confirmations, bool Chats);
public record PushConfig(string? Public, string? Private, string? Subject)
{
    public bool Enabled => !string.IsNullOrWhiteSpace(Public) && !string.IsNullOrWhiteSpace(Private) && !string.IsNullOrWhiteSpace(Subject);
}

public class Notifications(HouseholdDb db, TimeProvider clock, HouseholdVersion version, PushConfig config)
{
    IQueryable<DeviceProfile> Active()
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.Devices.Where(d => d.Version == version.Value && d.Expires > now && d.Endpoint != null);
    }

    public async Task NotifyOthers(DateOnly date, int? actor, string key, string body, bool chat)
    {
        if (!config.Enabled) return;
        var ids = await Active().Where(d => d.PersonId != actor && (chat ? d.Chats : d.Confirmations))
            .Select(d => d.Id).ToListAsync();
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var id in ids)
            db.Deliveries.Add(new Delivery { DeviceId=id, Date=date, Event=key, Body=body, Until=now.AddMinutes(30), Next=now });
        await db.SaveChangesAsync();
    }

    public async Task<int> Remind()
    {
        var now = clock.GetUtcNow();
        var local = HouseholdClock.Local(now);
        if (!config.Enabled || local.Hour is not (18 or 20)) return 0;
        var date = DateOnly.FromDateTime(local).AddDays(1);
        var key = $"reminder-{date:yyyyMMdd}-{local.Hour}";
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.LockHousehold();
        var day = await db.Days.Include(d => d.Bins).SingleOrDefaultAsync(d => d.Date == date);
        if (day?.PersonId == null || !day.Bins.Any(b => !b.Done)) return 0;
        var ids = await Active().Where(d => d.PersonId == day.PersonId &&
            (local.Hour == 18 ? d.Early : d.Late) && !db.Deliveries.Any(x => x.Event == key && x.DeviceId == d.Id))
            .Select(d => d.Id).ToListAsync();
        foreach (var id in ids)
            db.Deliveries.Add(new Delivery { DeviceId=id, Event=key, Date=date, Body="", Next=now.UtcDateTime,
                Until=now.UtcDateTime.AddMinutes(60-local.Minute).AddSeconds(-local.Second) });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return ids.Count;
    }

    public static bool Valid(PushInput input)
    {
        if (input.Endpoint?.Length is not (> 0 and <= 4096) || input.Auth?.Length is not (22 or 24) ||
            input.P256dh?.Length is not (87 or 88) ||
            !Uri.TryCreate(input.Endpoint,UriKind.Absolute,out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        var host = uri.IdnHost.ToLowerInvariant();
        if (host is not ("fcm.googleapis.com" or "updates.push.services.mozilla.com" or "web.push.apple.com")
            && !host.EndsWith(".push.apple.com",StringComparison.Ordinal)
            && !host.EndsWith(".notify.windows.com",StringComparison.Ordinal)
            && !host.EndsWith(".push.services.mozilla.com",StringComparison.Ordinal)) return false;
        try
        {
            var key = WebEncoders.Base64UrlDecode(input.P256dh.TrimEnd('='));
            if (key.Length != 65 || key[0] != 4 || WebEncoders.Base64UrlDecode(input.Auth.TrimEnd('=')).Length != 16) return false;
            using var point = ECDiffieHellman.Create(new ECParameters { Curve=ECCurve.NamedCurves.nistP256,
                Q=new ECPoint { X=key[1..33], Y=key[33..] } });
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException) { return false; }
    }
}

public enum PushResult { Ok, Gone, Retry }
public interface IPushSender
{
    Task<PushResult> Send(DeviceProfile device, string body, string tag, DateOnly? date, int ttl, CancellationToken token);
}

public sealed class PushSender(PushConfig config, HttpMessageHandler? handler = null) : IPushSender, IDisposable
{
    readonly HttpClient http = new(handler ?? new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false }) {Timeout=TimeSpan.FromSeconds(8)};
    public async Task<PushResult> Send(DeviceProfile device, string body, string tag, DateOnly? date, int ttl, CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var client = new PushServiceClient(http);
            var auth = new VapidAuthentication(config.Public,config.Private) { Subject=config.Subject };
            var payload = JsonSerializer.Serialize(new { body, tag, date, chat=tag.StartsWith("chat-") });
            var subscription = new PushSubscription {
                Endpoint=device.Endpoint, Keys=new Dictionary<string,string> { ["p256dh"]=device.P256dh!, ["auth"]=device.Auth! }
            };
            await client.RequestPushMessageDeliveryAsync(subscription,new PushMessage(payload) {TimeToLive=ttl},auth,timeout.Token);
            return PushResult.Ok;
        }
        catch (PushServiceClientException ex) when ((int)ex.StatusCode is 404 or 410) { return PushResult.Gone; }
        catch (Exception) when (!token.IsCancellationRequested) { return PushResult.Retry; }
    }
    public void Dispose() => http.Dispose();
}

public sealed class PushWorker(IServiceScopeFactory scopes, IPushSender sender, PushConfig config, HouseholdVersion version,
    TimeProvider clock, ILogger<PushWorker> log) : BackgroundService
{
    readonly SemaphoreSlim signal = new(0,1);
    public void Wake()
    {
        try { signal.Release(); } catch (SemaphoreFullException) { }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (!config.Enabled) return;
        while (!token.IsCancellationRequested)
        {
            var retry = true;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                retry = await Drain(scope.ServiceProvider.GetRequiredService<HouseholdDb>(),token);
            }
            catch (Exception) when (!token.IsCancellationRequested) { log.LogWarning("Push-Versand wird erneut versucht."); }
            await signal.WaitAsync(retry ? 30000 : Timeout.Infinite,token);
        }
    }

    public async Task<bool> Drain(HouseholdDb db, CancellationToken token)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Deliveries.Where(x => x.Body != null && x.Until <= now).ExecuteUpdateAsync(s => s.SetProperty(x => x.Body,(string?)null),token);
        var queue = await db.Deliveries.AsNoTracking().Where(x => x.Body != null && x.Next <= now)
            .OrderBy(x => x.Next).Take(100).ToListAsync(token);
        foreach (var item in queue)
        {
            now = clock.GetUtcNow().UtcDateTime;
            var row = db.Deliveries.Where(x => x.DeviceId == item.DeviceId && x.Event == item.Event && x.Body != null);
            // Claim a short lease before contacting the push provider, outside the household write lock.
            if (await row.Where(x => x.Next <= now).ExecuteUpdateAsync(s => s.SetProperty(x => x.Next,now.AddSeconds(30))
                .SetProperty(x => x.Attempts,x => x.Attempts+1),token) == 0) continue;
            var device = await db.Devices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == item.DeviceId && d.Version == version.Value &&
                d.Endpoint != null && d.Expires > now,token);
            var body = item.Body;
            if (device == null || item.Until <= now || item.Date < HouseholdClock.Today(clock.GetUtcNow())) body = null;
            else if (item.Event.StartsWith("reminder-"))
            {
                var day = await db.Days.AsNoTracking().Include(d => d.Bins).Include(d => d.Person)
                    .SingleOrDefaultAsync(d => d.Date == item.Date && d.PersonId == device.PersonId,token);
                var bins = day?.Bins.Where(b => !b.Done).Select(b => new BinDto(b.Id,b.Type,CalendarImport.BinColor(b.Type,b.Color),false,b.IsExample)).ToList();
                body = bins is {Count: >0} && (item.Event.EndsWith("-18") ? device.Early : device.Late)
                    ? ReminderRules.Text(new DashboardDto(item.Date.AddDays(-1),item.Date,[new DayDto(item.Date,day!.Person?.Name,bins)]),clock.GetUtcNow()) : null;
            }
            else if (item.Event.StartsWith("chat-") ? !device.Chats : !device.Confirmations) body = null;
            var result = body == null ? PushResult.Ok : await sender.Send(device!,body,item.Event,item.Date,
                Math.Max(1,(int)(item.Until-now).TotalSeconds),token);
            if (result == PushResult.Gone)
                await db.Devices.Where(d => d.Id == item.DeviceId && d.Endpoint == device!.Endpoint)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Endpoint,(string?)null).SetProperty(d => d.Auth,(string?)null)
                    .SetProperty(d => d.P256dh,(string?)null),token);
            if (result != PushResult.Retry || item.Attempts >= 3)
                await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.Body,(string?)null),token);
            if (result == PushResult.Retry) log.LogWarning("Push konnte nicht zugestellt werden (Versuch {Attempt}).",item.Attempts+1);
        }
        return await db.Deliveries.AnyAsync(x => x.Body != null,token);
    }
}

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;
using TrashTenor.Api.Data;
using TrashTenor.Shared;

namespace TrashTenor.Tests;

public class PersonalTests
{
    class Provider : HttpMessageHandler
    {
        public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Assert.Contains("aes128gcm",req.Content!.Headers.ContentEncoding);
            Assert.Equal("vapid",req.Headers.Authorization?.Scheme);
            Assert.Equal("120",req.Headers.GetValues("TTL").Single());
            Assert.DoesNotContain("private test",await req.Content.ReadAsStringAsync(ct));
            Count++;
            return new HttpResponseMessage(Count == 1 ? HttpStatusCode.Created : HttpStatusCode.Gone);
        }
    }

    [Fact]
    public async Task PushUsesEncryptedPayloadAndVapid()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var e = key.ExportParameters(true);
        string Enc(byte[] b) => Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(b);
        var config = new PushConfig(Enc([4,..e.Q.X!,..e.Q.Y!]), Enc(e.D!), "https://example.org");
        var handler = new Provider();
        using var sender = new PushSender(config,handler);
        var device = new DeviceProfile {Endpoint="https://web.push.apple.com/example",P256dh=config.Public,Auth=Enc(new byte[16])};
        var valid = new PushInput(1,device.Endpoint,device.Auth,device.P256dh!,true,true,true,true);
        Assert.True(Notifications.Valid(valid));
        Assert.False(Notifications.Valid(valid with {Endpoint="https://localhost/push"}));
        Assert.Equal(PushResult.Ok,await sender.Send(device,"private test","test",null,120,default));
        Assert.Equal(PushResult.Gone,await sender.Send(device,"private test","test",null,120,default));
        Assert.Equal(2,handler.Count);
    }

    class Clock : TimeProvider
    {
        public DateTimeOffset Value = new(2026,6,1,16,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Value;
    }
    class Fake : IPushSender
    {
        public List<string> Sent = [];
        public PushResult Result;
        public Task<PushResult> Send(DeviceProfile d,string body,string tag,DateOnly? date,int ttl,CancellationToken ct)
        {
            Sent.Add(body);
            return Task.FromResult(Result);
        }
    }

    [Fact]
    public async Task ReadMarkersFollowPersonAcrossDevicesAndStayWithinDay()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            await using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("HOUSEHOLD_KEY","test");
                b.UseSetting("DATABASE_URL","");
                b.UseSetting("ConnectionStrings:Sqlite",$"Data Source={dir.FullName}/test.db;Pooling=False");
                b.ConfigureServices(s => {
                    s.AddSingleton<TimeProvider>(new Clock());
                    s.PostConfigureAll<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>(o => o.TimeProvider=TimeProvider.System);
                });
            });
            async Task<HttpClient> Login()
            {
                var client = app.CreateClient();
                (await client.PostAsJsonAsync("/api/session",new KeyRequest("test"))).EnsureSuccessStatusCode();
                return client;
            }
            using var a = await Login();
            using var tablet = await Login();
            using var b = await Login();
            Assert.Equal(HttpStatusCode.Unauthorized,(await a.PostAsync("/jobs/reminders",null)).StatusCode);
            foreach (var name in new[]{"A","B"})
                (await a.PostAsJsonAsync("/api/people",new {name})).EnsureSuccessStatusCode();
            foreach (var client in new[]{a,b,tablet})
                (await client.PutAsJsonAsync("/api/profile",new Selection(client == b ? 2 : 1))).EnsureSuccessStatusCode();
            const string prefs = "/api/push/preferences";
            (await a.PutAsJsonAsync(prefs,new PushPreference(1,"early",false))).EnsureSuccessStatusCode();
            (await a.PutAsJsonAsync(prefs,new PushPreference(1,"chats",true))).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict,(await a.PutAsJsonAsync(prefs,new PushPreference(2,"late",false))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,(await a.PutAsJsonAsync(prefs,new PushPreference(1,"endpoint",true))).StatusCode);
            (await a.DeleteAsync("/api/push")).EnsureSuccessStatusCode();
            var options = await a.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push");
            Assert.False(options.GetProperty("early").GetBoolean());
            Assert.True(options.GetProperty("chats").GetBoolean());
            Assert.True(options.GetProperty("late").GetBoolean());
            Assert.False(options.GetProperty("active").GetBoolean());
            var second = await tablet.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/push");
            Assert.True(second.GetProperty("early").GetBoolean());
            Assert.False(second.GetProperty("chats").GetBoolean());
            foreach (var date in new[]{"2026-06-02","2026-06-03"})
            {
                (await a.PostAsJsonAsync("/api/entries",new {date,type="Papier"})).EnsureSuccessStatusCode();
                (await b.PostAsJsonAsync($"/api/days/{date}/messages",new MessageRequest(2,"Hallo"))).EnsureSuccessStatusCode();
            }
            async Task<DashboardDto> Board(HttpClient c) => (await c.GetFromJsonAsync<DashboardDto>("/api/dashboard"))!;
            Assert.Equal(new[]{1,1},(await Board(a)).Days.Select(d => d.Unread));
            Assert.All((await Board(b)).Days,d => Assert.Equal(0,d.Unread));
            Assert.Equal(HttpStatusCode.Conflict,(await a.PostAsJsonAsync("/api/days/2026-06-02/messages",new MessageRequest(2,"Test"))).StatusCode);
            (await a.PutAsJsonAsync("/api/days/2026-06-02/read",new ReadMarker(1,1))).EnsureSuccessStatusCode();
            Assert.Equal(new[]{0,1},(await Board(tablet)).Days.Select(d => d.Unread));
            (await b.DeleteAsync("/api/people/1")).EnsureSuccessStatusCode();
            Assert.Null((await Board(a)).Me);
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public async Task ScheduledPushIsPersonalDeduplicatedAndSkipsDone()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();
        await using var db = new SqliteDb(new DbContextOptionsBuilder<SqliteDb>().UseSqlite(conn).Options);
        await db.Database.MigrateAsync();
        var clock = new Clock();
        var tomorrow = new DateOnly(2026,6,2);
        var config = new PushConfig("public","private","subject");
        var version = new HouseholdVersion("v");
        var fake = new Fake();
        using var worker = new PushWorker(null!,fake,config,version,clock,NullLogger<PushWorker>.Instance);
        var service = new Notifications(db,clock,version,config);
        db.People.AddRange(new Person{Name="A"},new Person{Name="B"});
        await db.SaveChangesAsync();
        foreach(var id in new[]{1,2}) db.Devices.Add(new DeviceProfile{PersonId=id,Endpoint="test"+id,
            Expires=clock.Value.UtcDateTime.AddDays(2),Version="v", Chats=id==2});
        var bin = new Bin {Type="Restmüll",Date=tomorrow};
        db.Days.Add(new PickupDay{Date=tomorrow,PersonId=1,Bins=[bin]});
        await db.SaveChangesAsync();
        Assert.Equal(1,await service.Remind());
        Assert.Equal(0,await service.Remind());
        Assert.False(await worker.Drain(db,default));
        Assert.Contains("A muss",Assert.Single(fake.Sent));
        clock.Value=clock.Value.AddHours(2);
        Assert.Equal(1,await service.Remind());
        bin.Done=true;
        await db.SaveChangesAsync();
        await worker.Drain(db,default);
        Assert.Single(fake.Sent);
        await service.NotifyOthers(tomorrow,1,"done-1","Erledigt",false);
        await service.NotifyOthers(tomorrow,1,"chat-1","Chat",true);
        fake.Result=PushResult.Gone;
        await worker.Drain(db,default);
        Assert.Null(await db.Devices.Where(d=>d.PersonId==2).Select(d=>d.Endpoint).SingleAsync());
        await Retention.Purge(db,tomorrow.AddDays(1));
        Assert.Empty(await db.Deliveries.ToListAsync());
    }
}

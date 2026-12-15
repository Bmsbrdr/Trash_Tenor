using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;

namespace TrashTenor.Api.Data;

public record PushPreference(int PersonId, string Field, bool Enabled);

public static class PushRoutes
{
    public static void AddNotifications(this IServiceCollection services)
    {
        services.AddAuthentication().AddJwtBearer("github-reminders", options =>
        {
            options.Authority="https://token.actions.githubusercontent.com";
            options.Audience="https://trash-tenor.onrender.com/jobs/reminders";
            options.MapInboundClaims=false;
            options.TokenValidationParameters.ClockSkew=TimeSpan.FromSeconds(30);
        });
        services.AddSingleton(sp => {
            var c = sp.GetRequiredService<IConfiguration>();
            return new PushConfig(c["VAPID_PUBLIC_KEY"],c["VAPID_PRIVATE_KEY"],c["VAPID_SUBJECT"]);
        });
        services.AddSingleton<IPushSender,PushSender>();
        services.AddScoped<Notifications>();
        services.AddSingleton<PushWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<PushWorker>());
    }

    public static void MapReminderJob(this WebApplication app)
    {
        app.MapPost("/jobs/reminders",async (HttpContext ctx,IConfiguration config,PushConfig push,
            Notifications notifications,Retention retention,PushWorker worker) =>
        {
            var repo = config["REMINDER_GITHUB_REPO"];
            if (string.IsNullOrEmpty(repo) || !ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer "))
                return Results.Unauthorized();
            var auth = await ctx.AuthenticateAsync("github-reminders");
            var user = auth.Principal;
            if (!auth.Succeeded || user?.FindFirst("repository")?.Value != repo ||
                user.FindFirst("workflow_ref")?.Value != $"{repo}/.github/workflows/reminders.yml@refs/heads/main" ||
                user.FindFirst("ref")?.Value != "refs/heads/main") return Results.Unauthorized();
            if (!push.Enabled) return Results.StatusCode(503);
            if (user.FindFirst("event_name")?.Value == "workflow_run") return Results.Ok(new { ready=true });
            if (user.FindFirst("event_name")?.Value is not ("schedule" or "workflow_dispatch")) return Results.Unauthorized();
            await retention.EnsureCurrent(ctx.RequestAborted);
            var queued = await notifications.Remind();
            worker.Wake();
            return Results.Ok(new { queued });
        });
    }

    public static void MapNotifications(this RouteGroupBuilder api)
    {
        api.MapGet("/push",async (Profile profile,PushConfig config) =>
        {
            var device = await profile.Current();
            return new { publicKey=config.Enabled ? config.Public : null, active=device?.Endpoint != null,
                endpointHash=device?.Endpoint is string endpoint
                    ? Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(endpoint))) : null,
                early=device?.Early ?? true, late=device?.Late ?? true, confirmations=device?.Confirmations ?? true,
                chats=device?.Chats ?? false, personId=device?.PersonId };
        });

        api.MapPut("/push/preferences", async (PushPreference input, Profile profile, HouseholdDb db) =>
        {
            var device = await profile.Current();
            if (device == null || device.PersonId != input.PersonId)
                return Results.Conflict(new {error="Kürzel geändert. Bitte neu laden."});
            switch (input.Field)
            {
                case "early": device.Early = input.Enabled; break;
                case "late": device.Late = input.Enabled; break;
                case "confirmations": device.Confirmations = input.Enabled; break;
                case "chats": device.Chats = input.Enabled; break;
                default: return Results.BadRequest(new {error="Unbekannte Einstellung."});
            }
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        api.MapPut("/push",async (PushInput input, Profile profile, HouseholdDb db, PushConfig config) =>
        {
            var device = await profile.Current();
            if (device == null || device.PersonId != input.PersonId || !config.Enabled || !Notifications.Valid(input))
                return Results.BadRequest(new {error="Bitte Kürzel, Browser und Push-Einstellungen prüfen."});
            await db.Devices.Where(d => d.Id != device.Id && d.Endpoint == input.Endpoint)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.Endpoint,(string?)null).SetProperty(d => d.Auth,(string?)null)
                .SetProperty(d => d.P256dh,(string?)null));
            device.Endpoint=input.Endpoint;
            device.Auth=input.Auth;
            device.P256dh=input.P256dh;
            device.Early=input.Early;
            device.Late=input.Late;
            device.Confirmations=input.Confirmations;
            device.Chats=input.Chats;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        api.MapDelete("/push",async (Profile profile,HouseholdDb db) =>
        {
            var device = await profile.Current();
            if (device != null)
            {
                device.Auth=device.Endpoint=device.P256dh=null;
                await db.Deliveries.Where(x => x.DeviceId == device.Id && x.Body != null)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Body,(string?)null));
                await db.SaveChangesAsync();
            }
            return Results.NoContent();
        });

        api.MapPost("/push/test",async (Profile profile,HouseholdDb db,IPushSender sender,PushConfig config,CancellationToken ct) =>
        {
            var device = await profile.Current();
            if (device?.Endpoint == null || !config.Enabled) return Results.BadRequest(new {error="Bitte Push zuerst aktivieren."});
            var result = await sender.Send(device,"Benachrichtigungen für Trash Tenor funktionieren.","test",null,120,ct);
            if (result == PushResult.Gone)
            {
                device.Auth=device.Endpoint=device.P256dh=null;
                await db.SaveChangesAsync();
            }
            return result == PushResult.Ok ? Results.NoContent() : Results.BadRequest(new {error="Test fehlgeschlagen. Push erneut aktivieren."});
        });
    }
}

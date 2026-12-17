using System.Security.Cryptography;

namespace TrashTenor.Api.Data;

public static class AndroidTests
{
    private sealed record Session(string Token, DateTimeOffset Expires, bool Sent = false);

    public static void MapAndroidTests(this WebApplication app)
    {
        // Only live test sessions, scoped to this server. Never store device names or messages.
        var sessions = new Dictionary<string, Session>();
        var clock = app.Services.GetRequiredService<TimeProvider>();
        var group = app.MapGroup("/api/android-test").RequireRateLimiting("android-tests");
        void Expire()
        {
            var now = clock.GetUtcNow();
            foreach (var code in sessions.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray())
                sessions.Remove(code);
        }

        group.MapPost("/start", () =>
        {
            lock (sessions)
            {
                Expire();
                if (sessions.Count >= 12) return Results.StatusCode(429);
                string code;
                do code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
                while (sessions.ContainsKey(code));
                var token = Guid.NewGuid().ToString("N");
                sessions.Add(code, new(token, clock.GetUtcNow().AddMinutes(2)));
                return Results.Text($"{code}:{token}");
            }
        });
        group.MapPost("/send", (TestCode input) =>
        {
            lock (sessions)
            {
                Expire();
                if (input.Code is not { Length: 6 } || !sessions.TryGetValue(input.Code, out var item) || item.Sent)
                    return Results.BadRequest(new { error = "Code ungültig, abgelaufen oder bereits verwendet." });
                sessions[input.Code] = item with { Sent = true };
                return Results.NoContent();
            }
        });
        group.MapPost("/poll", (HttpContext context) =>
        {
            var token = context.Request.Headers["X-Test-Token"].ToString();
            lock (sessions)
            {
                Expire();
                var entry = sessions.FirstOrDefault(p => p.Value.Token == token);
                if (entry.Value is null) return Results.NotFound();
                if (!entry.Value.Sent) return Results.NoContent();
                sessions.Remove(entry.Key);
                return Results.Text("notify");
            }
        });
    }

    public record TestCode(string Code);
}

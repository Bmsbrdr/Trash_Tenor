using Microsoft.EntityFrameworkCore;
using TrashTenor.Shared;

namespace TrashTenor.Api.Data;

public sealed class Retention(IServiceScopeFactory scopes, TimeProvider clock, ILogger<Retention> logger) : BackgroundService
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private int cleanedThrough;

    public async Task EnsureCurrent(CancellationToken token)
    {
        var today = HouseholdClock.Today(clock.GetUtcNow());
        if (Volatile.Read(ref cleanedThrough) >= today.DayNumber) return;

        await gate.WaitAsync(token);
        try
        {
            if (cleanedThrough >= today.DayNumber) return;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HouseholdDb>();
            await Purge(db, today, token);
            Volatile.Write(ref cleanedThrough, today.DayNumber);
        }
        finally { gate.Release(); }
    }

    public static async Task Purge(HouseholdDb db, DateOnly today, CancellationToken token = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        await db.LockHousehold(token);
        var last = await db.Days.Where(d => d.Date < today && d.PersonId != null)
            .OrderByDescending(d => d.Date).Select(d => d.PersonId).FirstOrDefaultAsync(token);
        if (last.HasValue)
        {
            var settings = await db.Settings.SingleOrDefaultAsync(s => s.Id == 1, token);
            if (settings == null) db.Settings.Add(settings = new HouseholdSettings { Id = 1 });
            settings.LastPersonId = last;
            await db.SaveChangesAsync(token);
        }

        // Both database schemas cascade day deletion to bins and messages.
        await db.Days.Where(d => d.Date < today).ExecuteDeleteAsync(token);
        var cutoff = DateTime.SpecifyKind(today.ToDateTime(TimeOnly.MinValue),DateTimeKind.Utc).AddDays(-1);
        await db.Devices.Where(d => d.Expires < cutoff).ExecuteDeleteAsync(token);
        await db.Deliveries.Where(d => d.Until < cutoff).ExecuteDeleteAsync(token);
        await db.Absences.Where(a => a.End < today).ExecuteDeleteAsync(token);
        await tx.CommitAsync(token);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await EnsureCurrent(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Tagesbereinigung fehlgeschlagen. Neuer Versuch in einer Minute.");
            }
        }
    }
}

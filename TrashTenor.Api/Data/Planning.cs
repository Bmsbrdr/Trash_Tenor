using Microsoft.EntityFrameworkCore;
using TrashTenor.Shared;
using TrashTenor.Api.Calendar;

namespace TrashTenor.Api.Data;

public record Assignment(int? PersonId, DateOnly? Swap);
public record Entry(DateOnly Date, string Type, string? Color);

public static class Planning
{
    static IResult Error(string error) => Results.BadRequest(new { error });
    static DateOnly Today(TimeProvider clock) => HouseholdClock.Today(clock.GetUtcNow());

    public static void MapPlanning(this RouteGroupBuilder api)
    {
        api.MapGet("/absences", (HouseholdDb db, TimeProvider clock) =>
            db.Absences.Where(a => a.End >= Today(clock)).OrderBy(a => a.Start).ToListAsync());
        api.MapPost("/absences", async (Absence a, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
        {
            if (a.Start > a.End || a.End < Today(clock) || a.Start == default ||
                !await db.People.AnyAsync(p => p.Active && p.Id == a.PersonId))
                return Error("Zeitraum oder Kürzel ungültig.");
            a.Id = 0;
            db.Absences.Add(a);
            await db.SaveChangesAsync();
            await schedule.Rotate(Today(clock));
            return Results.NoContent();
        });
        api.MapDelete("/absences/{id:int}", async (int id, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
        {
            await db.Absences.Where(a => a.Id == id).ExecuteDeleteAsync();
            await schedule.Rotate(Today(clock));
            return Results.NoContent();
        });
        api.MapPut("/days/{date}/assignment", async (DateOnly date, Assignment input, HouseholdDb db, TimeProvider clock) =>
        {
            var today = Today(clock);
            async Task<PickupDay?> Open(DateOnly d) => await db.Days.SingleOrDefaultAsync(x =>
                x.Date == d && x.Date >= today && !x.Bins.Any(b => b.Done));
            async Task<bool> Available(int? id, DateOnly d) =>
                await db.People.AnyAsync(p => p.Id == id && p.Active) &&
                !await db.Absences.AnyAsync(a => a.PersonId == id && a.Start <= d && d <= a.End);
            var day = await Open(date);
            if (day == null) return Error("Nur offene Tage können geändert werden.");
            if (input.Swap is DateOnly other)
            {
                var partner = await Open(other);
                if (partner == null || date == other || !await Available(partner.PersonId,date) ||
                    !await Available(day.PersonId,other)) return Error("Tausch wegen Abwesenheit oder Belegung nicht möglich.");
                (day.PersonId, partner.PersonId) = (partner.PersonId, day.PersonId);
                partner.Pinned = true;
            }
            else
            {
                if (!await Available(input.PersonId,date)) return Error("Dieses Kürzel ist nicht verfügbar.");
                day.PersonId = input.PersonId;
            }
            day.Pinned = true;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
        api.MapPut("/bins/{id:int}", async (int id, DoneRequest input, HouseholdDb db, TimeProvider clock, Profile profile, Notifications push) =>
        {
            var bin = await db.Bins.FindAsync(id);
            if (bin == null || bin.Date < Today(clock)) return Results.NotFound();
            if (bin.Done == input.Done) return Results.NoContent();
            var me = await profile.Me();
            if (me != null && input.PersonId != me.Id) return Results.Conflict(new {error="Kürzel geändert. Bitte neu laden."});
            var name = await db.People.Where(p => p.Active && p.Id == input.PersonId).Select(p => p.Name).SingleOrDefaultAsync();
            if (input.Done && input.PersonId != null && name == null) return Error("Kürzel nicht mehr aktiv.");
            bin.Done = input.Done;
            if (input.Done)
                await push.NotifyOthers(bin.Date,input.PersonId,$"done-{id}-{Guid.NewGuid():N}",
                    $"{name ?? "Jemand"} hat die Tonne für {bin.Type} am {bin.Date:dd.MM.} als herausgestellt bestätigt.",false);
            else await db.Deliveries.Where(d => d.Event.StartsWith($"done-{id}-")).ExecuteDeleteAsync();
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
        api.MapPost("/entries", async (Entry input, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
            await Change(null, input, db, schedule, Today(clock)));
        api.MapPut("/entries/{id:int}", async (int id, Entry input, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
            await Change(id, input, db, schedule, Today(clock)));
        api.MapDelete("/entries/{id:int}", async (int id, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
            await Change(id, null, db, schedule, Today(clock)));
    }

    static async Task<IResult> Change(int? id, Entry? input, HouseholdDb db, Schedule schedule, DateOnly today)
    {
        var type = input?.Type?.Trim();
        if (input != null && (input.Date < today || string.IsNullOrEmpty(type) || type.Length > 100 || input.Color?.Length > 30))
            return Error("Datum, Tonnenart oder Farbe ungültig.");
        if (input != null && (await db.Bins.Where(b => b.Date == input.Date && b.Id != id).ToListAsync())
            .Any(b => b.Type.Equals(type, StringComparison.OrdinalIgnoreCase))) return Error("Diese Leerung gibt es bereits.");
        if (id != null)
        {
            var bin = await db.Bins.FindAsync(id.Value);
            if (bin == null || bin.Done || bin.Date < today) return Error("Nur offene Leerungen lassen sich ändern.");
            if (input?.Date == bin.Date)
            {
                bin.Type = type!;
                bin.Color = CalendarImport.BinColor(type!, input.Color);
                bin.IsExample = false;
                await db.SaveChangesAsync();
                return Results.NoContent();
            }
            if (!await db.Bins.AnyAsync(b => b.Date == bin.Date && b.Id != id))
            {
                if (await db.Messages.AnyAsync(m => m.Date == bin.Date))
                    return Error("Die letzte Leerung mit Tageschat bleibt zum Schutz der Nachrichten erhalten.");
                db.Days.Remove((await db.Days.FindAsync(bin.Date))!);
            }
            else db.Bins.Remove(bin);
            await db.SaveChangesAsync();
        }
        if (input != null) await schedule.Import([new CalendarItem(input.Date,type!,input.Color)],today);
        else await schedule.Rotate(today);
        return Results.NoContent();
    }
}

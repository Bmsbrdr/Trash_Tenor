using Microsoft.EntityFrameworkCore;
using TrashTenor.Api.Calendar;

namespace TrashTenor.Api.Data;

public class Schedule(HouseholdDb db)
{
    public async Task<int> Import(IReadOnlyList<CalendarItem> items, DateOnly today, bool isExample = false)
    {
        items = items.Where(i => i.Date >= today).ToArray();
        if (items.Count == 0) return 0;
        var first = items.Min(i => i.Date);
        var last = items.Max(i => i.Date);
        var days = await db.Days.Include(d => d.Bins).Where(d => d.Date >= first && d.Date <= last)
            .ToDictionaryAsync(d => d.Date);
        int added = 0;
        foreach (var item in items)
        {
            if (!days.TryGetValue(item.Date, out var day))
            {
                day = new PickupDay { Date = item.Date };
                days.Add(day.Date, day);
                db.Days.Add(day);
            }
            var existing = day.Bins.FirstOrDefault(b => b.Type.Equals(item.Type, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                if (!isExample)
                {
                    existing.Color = item.Color ?? (existing.IsExample ? null : existing.Color);
                    existing.IsExample = false;
                }
                continue;
            }
            day.Bins.Add(new Bin { Date = day.Date, Type = item.Type, Color = item.Color, IsExample = isExample });
            added++;
        }
        await db.SaveChangesAsync();
        if (added > 0) await Rotate(today);
        return added;
    }

    public async Task Rotate(DateOnly today)
    {
        var people = await db.People.Where(p => p.Active).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync();
        var away = await db.Absences.Where(a => a.End >= today).ToListAsync();
        var last = await db.Days.Where(d => d.Date < today && d.PersonId != null)
            .OrderByDescending(d => d.Date).Select(d => d.PersonId).FirstOrDefaultAsync();
        last ??= await db.Settings.Where(s => s.Id == 1).Select(s => s.LastPersonId).SingleOrDefaultAsync();
        var days = await db.Days.Include(d => d.Bins).Where(d => d.Date >= today).OrderBy(d => d.Date).ToListAsync();
        foreach (var day in days)
        {
            var available = people.Where(id => !away.Any(a => a.PersonId == id && a.Start <= day.Date && a.End >= day.Date)).ToList();
            if (day.Bins.All(b => !b.Done) &&
                ((!day.Pinned && day.Date > today) || !available.Contains(day.PersonId ?? 0)))
            {
                day.Pinned = false;
                day.PersonId = available.Count == 0 ? null : available.FirstOrDefault(id => id > (last ?? 0), available[0]);
            }
            if (day.PersonId.HasValue) last = day.PersonId;
        }
        await db.SaveChangesAsync();
    }
}

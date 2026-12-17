using System.Globalization;

namespace TrashTenor.Shared;

public static class ReminderRules
{
    public static string? Window(DateTimeOffset now)
    {
        var local = HouseholdClock.Local(now);
        return local.Hour is >= 18 and <= 21 ? local.ToString("yyyy-MM-dd-HH", CultureInfo.InvariantCulture) : null;
    }

    public static string? Text(DashboardDto dashboard, DateTimeOffset now, string? person = null)
    {
        var today = HouseholdClock.Today(now);
        if (Window(now) == null || dashboard.Today != today || dashboard.Tomorrow != today.AddDays(1)) return null;
        var day = dashboard.Days.FirstOrDefault(d => d.Date == dashboard.Tomorrow);
        if (day == null || (!string.IsNullOrWhiteSpace(person) &&
            !string.Equals(day.Person, person, StringComparison.OrdinalIgnoreCase))) return null;
        var open = day.Bins.Where(b => !b.Done).Select(BinLabel).ToList();
        if (open.Count == 0) return null;
        var names = string.Join(", ", open);
        return day.Person == null ? $"Heute herausstellen: {names}. Noch nicht zugeteilt." : $"{day.Person} muss heute herausstellen: {names}.";
    }

    public static (string Snapshot, string? Message) Confirmations(DashboardDto dashboard, string previous)
    {
        var open = new List<string>();
        var newlyDone = new List<string>();
        var previouslyOpen = previous.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        foreach (var day in dashboard.Days)
        foreach (var bin in day.Bins)
        {
            var id = FormattableString.Invariant($"{day.Date:yyyyMMdd}-{bin.Id}");
            if (!bin.Done) open.Add(id);
            else if (previouslyOpen.Contains(id)) newlyDone.Add($"{BinLabel(bin)} am {day.Date:dd.MM.}");
        }
        return (string.Join("|", open), newlyDone.Count == 0 ? null : string.Join(", ", newlyDone));
    }

    private static string BinLabel(BinDto bin)
    {
        var name = string.IsNullOrWhiteSpace(bin.Color) ? bin.Type : $"{bin.Type} ({bin.Color})";
        return bin.IsExample ? name + " [Beispiel]" : name;
    }
}

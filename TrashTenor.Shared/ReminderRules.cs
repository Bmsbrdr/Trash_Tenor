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

    private static string BinLabel(BinDto bin)
    {
        var name = string.IsNullOrWhiteSpace(bin.Color) ? bin.Type : $"{bin.Type} ({bin.Color})";
        return bin.IsExample ? name + " [Beispiel]" : name;
    }
}

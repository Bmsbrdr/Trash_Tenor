namespace TrashTenor.Api.Calendar;

public sealed record CalendarItem(DateOnly Date, string Type, string? Color)
{
    public string? Color { get; init; } = CalendarImport.BinColor(Type, Color);
}

public interface IWasteCalendarProvider
{
    IReadOnlyList<CalendarItem> Fetch(string address, string postalCode, DateOnly today);
}

public sealed class MockWasteCalendarProvider : IWasteCalendarProvider
{
    private static readonly (string Type, string Color)[] WasteTypes =
    [
        ("Restmülltonne", "Rot"),
        ("Biotonne", "Braun"),
        ("Wertstofftonne", "Gelb"),
        ("Papiertonne", "Blau")
    ];

    public IReadOnlyList<CalendarItem> Fetch(string address, string postalCode, DateOnly today)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(postalCode);

        var daysUntilTuesday = ((int)DayOfWeek.Tuesday - (int)today.DayOfWeek + 7) % 7;
        var firstCollection = today.AddDays(daysUntilTuesday);

        return Enumerable.Range(0, 12).Select(week =>
        {
            var date = firstCollection.AddDays(week * 7);
            var waste = WasteTypes[date.DayNumber / 7 % WasteTypes.Length];
            return new CalendarItem(date, waste.Type, waste.Color);
        }).ToArray();
    }
}

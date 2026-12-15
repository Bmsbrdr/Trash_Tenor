using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;
using IcalCalendar = Ical.Net.Calendar;

namespace TrashTenor.Api.Calendar;

public static class CalendarImport
{
    private const string CollectionTimeZone = "Europe/Berlin";
    private const int MaxOccurrences = 10_000;

    public static IReadOnlyList<CalendarItem> Parse(string content, DateOnly today)
    {
        content = content.Trim().TrimStart('\uFEFF');
        ValidateStructure(content);

        try
        {
            var calendar = IcalCalendar.Load(content)
                ?? throw new FormatException("Die Datei enthält keinen iCalendar-Kalender.");
            return ReadEvents(calendar, today);
        }
        catch (Exception exception) when (exception is ArgumentException or EvaluationException
            or InvalidOperationException or OverflowException)
        {
            throw new FormatException("Der iCalendar-Kalender enthält ungültige Termindaten.", exception);
        }
    }

    private static IReadOnlyList<CalendarItem> ReadEvents(IcalCalendar calendar, DateOnly today)
    {
        var events = calendar.Events.ToArray();
        if (events.Any(item => item.IsActive && item.DtStart is null))
            throw new FormatException("Ein Kalendertermin hat kein gültiges Startdatum.");

        var overrides = events
            .Where(item => item.RecurrenceIdentifier is not null)
            .GroupBy(item => (item.Uid, RecurrenceKey(item.RecurrenceIdentifier!.StartTime)))
            .ToDictionary(group => group.Key, group => group.OrderBy(item => item.Sequence).Last());

        var masters = events
            .Where(item => item.RecurrenceIdentifier is null && item.Uid is not null && item.Summary is not null)
            .GroupBy(item => item.Uid!)
            .ToDictionary(group => group.Key, group => group.OrderBy(item => item.Sequence).Last());

        var items = new Dictionary<(DateOnly Date, string Type), CalendarItem>();
        var end = today.AddYears(2);
        var options = new EvaluationOptions { MaxUnmatchedIncrementsLimit = 2000 };
        var occurrenceCount = 0;
        foreach (var item in events.Where(item => item.IsActive))
        {
            if (item.RecurrenceIdentifier is { } recurrence
                && !ReferenceEquals(overrides[(item.Uid, RecurrenceKey(recurrence.StartTime))], item))
                continue;

            var summary = item.Summary;
            if (string.IsNullOrWhiteSpace(summary) && item.Uid is not null
                && masters.TryGetValue(item.Uid, out var master))
                summary = master.Summary;

            var title = string.IsNullOrWhiteSpace(summary) ? "Leerung" : summary.Trim();
            var type = Classify(title);
            var color = GetColor(item, title);
            var recurring = item.Properties.ContainsKey("RRULE") || item.Properties.ContainsKey("RDATE");
            foreach (var rule in item.Properties.GetMany<RecurrencePattern>("RRULE")
                .Concat(item.Properties.GetMany<RecurrencePattern>("EXRULE")))
                ValidateRule(rule, item.DtStart!.Date, today);

            var cutoff = recurring ? StartOfDay(today, item.DtStart!) : null;
            foreach (var occurrence in item.GetOccurrences(cutoff, options))
            {
                var start = occurrence.Period.StartTime;
                var date = CollectionDate(start);
                if (recurring && date > end)
                    break;
                if (++occurrenceCount > MaxOccurrences)
                    throw new FormatException("Der Kalender enthält zu viele Einzeltermine.");
                if (recurring && date < today)
                    continue;
                if (item.RecurrenceIdentifier is null && overrides.ContainsKey((item.Uid, RecurrenceKey(start))))
                    continue;

                var key = (date, type.ToUpperInvariant());
                if (!items.TryGetValue(key, out var existing) || (existing.Color is null && color is not null))
                    items[key] = new CalendarItem(date, type, color);
            }
        }

        return items.Values.OrderBy(item => item.Date).ThenBy(item => item.Type, StringComparer.Ordinal).ToArray();
    }

    private static CalDateTime StartOfDay(DateOnly day, CalDateTime start) => start.HasTime
        ? new CalDateTime(day.ToDateTime(TimeOnly.MinValue), start.IsFloating ? null : CollectionTimeZone)
        : new CalDateTime(day);

    private static DateOnly CollectionDate(CalDateTime start) =>
        !start.HasTime || start.IsFloating ? start.Date : start.ToTimeZone(CollectionTimeZone).Date;

    private static DateTime RecurrenceKey(CalDateTime start) =>
        !start.HasTime || start.IsFloating ? start.Value : start.AsUtc;

    private static void ValidateRule(RecurrencePattern rule, DateOnly start, DateOnly today)
    {
        if (rule.Interval < 1 || rule.Count is <= 0)
            throw new FormatException("Eine Kalender-Wiederholung hat ein ungültiges Intervall oder eine ungültige Anzahl.");

        if (rule.Frequency is FrequencyType.Secondly or FrequencyType.Minutely or FrequencyType.Hourly)
            throw new FormatException("Leerungstermine können frühestens am nächsten Tag wiederholt werden.");

        var timesPerDay = (long)Math.Max(1, rule.ByHour.Count) * Math.Max(1, rule.ByMinute.Count)
            * Math.Max(1, rule.BySecond.Count);
        if (timesPerDay > 24 || today.DayNumber - start.DayNumber > 36_600)
            throw new FormatException("Die Kalender-Wiederholung kann zu viele Einzeltermine erzeugen.");
    }

    public static string? BinColor(string type, string? fallback) => Classify(type) switch
    {
        "Restmülltonne" => "Rot",
        "Wertstofftonne" => "Gelb",
        "Papiertonne" => "Blau",
        _ => fallback
    };

    private static string Classify(string title) => title.ToLowerInvariant() switch
        {
            var text when text.Contains("restmüll") || text.Contains("restabfall") ||
                text.Contains("restmuell") || text.Trim() is "rest" or "resttonne" => "Restmülltonne",
            var text when text.Contains("bioabfall") || text.Contains("biomüll") ||
                text.Contains("biotonne") || text.Contains("biomuell") => "Biotonne",
            var text when text.Contains("wertstoff") || text.Contains("gelbe") ||
                text.Contains("leichtverpackung") => "Wertstofftonne",
            var text when text.Contains("papier") || text.Contains("blaue tonne") ||
                text.Contains("pappe") || text.Trim() == "ppk" => "Papiertonne",
            _ => title
        };

    private static string? GetColor(CalendarEvent item, string title)
    {
        var colorProperty = item.Properties.Get<string>("COLOR")?.Trim();
        if (!string.IsNullOrEmpty(colorProperty))
            return NormalizeColor(colorProperty) ?? colorProperty;

        return title.Split([' ', '(', ')', '[', ']', ',', '.', ':', '/', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeColor)
            .FirstOrDefault(candidate => candidate is not null);
    }

    private static string? NormalizeColor(string color) => color.ToLowerInvariant() switch
    {
        "rot" or "rote" or "red" => "Rot",
        "braun" or "braune" or "brown" => "Braun",
        "gelb" or "gelbe" or "yellow" => "Gelb",
        "blau" or "blaue" or "blue" => "Blau",
        "grün" or "grüne" or "green" => "Grün",
        "grau" or "graue" or "gray" or "grey" => "Grau",
        "schwarz" or "schwarze" or "black" => "Schwarz",
        _ => null
    };

    private static void ValidateStructure(string content)
    {
        var components = new Stack<string>();
        using var reader = new StringReader(content);
        if (!string.Equals(reader.ReadLine(), "BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Die Datei beginnt nicht mit einem iCalendar-Kalender.");

        components.Push("VCALENDAR");
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
                continue;
            if (components.Count == 0)
                throw new FormatException("Nach dem Kalenderende befinden sich weitere Daten.");
            if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
            {
                if (components.Count >= 8)
                    throw new FormatException("Die Kalenderdatei ist zu tief verschachtelt.");
                components.Push(line[6..]);
            }
            else if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(components.Pop(), line[4..], StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("Die Kalenderdatei enthält einen falsch abgeschlossenen Abschnitt.");
            }
        }

        if (components.Count != 0)
            throw new FormatException("Die Kalenderdatei ist unvollständig.");
    }
}

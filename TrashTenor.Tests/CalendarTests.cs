using TrashTenor.Api.Calendar;
using Xunit;

namespace TrashTenor.Tests;

public sealed class CalendarTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);

    [Theory]
    [InlineData("Restmüll", "Rot")]
    [InlineData("Restabfall", "Rot")]
    [InlineData("Wertstofftonne", "Gelb")]
    [InlineData("Gelber Sack", "Gelb")]
    [InlineData("Altpapier", "Blau")]
    [InlineData("Papier", "Blau")]
    [InlineData("Glas", "Grün")]
    public void HouseholdColorsOverrideProviderColors(string type, string expected)
    {
        Assert.Equal(expected, new CalendarItem(Today,type,"Grün").Color);
    }

    [Fact]
    public void ParseMergesEquivalentEntriesAndKeepsDifferentBinsOnTheSameDay()
    {
        var result = CalendarImport.Parse(Calendar("""
            BEGIN:VEVENT
            UID:a
            DTSTART;VALUE=DATE:20261208
            SUMMARY:Restabfall
            END:VEVENT
            BEGIN:VEVENT
            UID:b
            DTSTART:20261207T233000Z
            SUMMARY:Restmülltonne
            COLOR:red
            END:VEVENT
            BEGIN:VEVENT
            UID:c
            DTSTART;VALUE=DATE:20261208
            SUMMARY:Papier
            END:VEVENT
            BEGIN:VEVENT
            UID:d
            DTSTART;VALUE=DATE:20261208
            SUMMARY:Schadstoffmobil
            END:VEVENT
            BEGIN:VEVENT
            UID:e
            DTSTART;VALUE=DATE:20261208
            SUMMARY:Biotonne (Braun)
            END:VEVENT
            """), Today);

        var date = Today.AddDays(1);
        Assert.Equal(
            [new(date, "Biotonne", "Braun"), new(date, "Papiertonne", "Blau"),
                new(date, "Restmülltonne", "Rot"), new(date, "Schadstoffmobil", null)],
            result);
    }

    [Fact]
    public void ParseAppliesExcludedAndMovedOccurrences()
    {
        var result = CalendarImport.Parse(Calendar("""
            BEGIN:VEVENT
            UID:b
            DTSTART;VALUE=DATE:20261208
            RRULE:FREQ=WEEKLY;COUNT=4
            EXDATE;VALUE=DATE:20261215
            SUMMARY:Biotonne
            END:VEVENT
            BEGIN:VEVENT
            UID:b
            RECURRENCE-ID;VALUE=DATE:20261222
            DTSTART;VALUE=DATE:20261223
            END:VEVENT
            """), Today);

        Assert.Equal(
            [new(2026, 12, 8), new(2026, 12, 23), new(2026, 12, 29)],
            result.Select(item => item.Date));
        Assert.All(result, item => Assert.Equal("Biotonne", item.Type));
    }

    [Fact]
    public void ParseRejectsMissingStartAndIncompleteCalendar()
    {
        Assert.Throws<FormatException>(() => CalendarImport.Parse(Calendar("""
            BEGIN:VEVENT
            UID:a
            SUMMARY:Biotonne
            END:VEVENT
            """), Today));
        Assert.Throws<FormatException>(() => CalendarImport.Parse("BEGIN:VCALENDAR\nVERSION:2.0", Today));
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;INTERVAL=0")]
    [InlineData("FREQ=SECONDLY")]
    [InlineData("FREQ=NOTAFREQUENCY")]
    public void ParseRejectsInvalidOrExcessivelyFrequentRules(string rule)
    {
        Assert.Throws<FormatException>(() => CalendarImport.Parse(Calendar($"""
            BEGIN:VEVENT
            UID:a
            DTSTART:20261208T040000Z
            SUMMARY:Biotonne
            RRULE:{rule}
            END:VEVENT
            """), Today));
    }

    private static string Calendar(string events) => $"""
        BEGIN:VCALENDAR
        VERSION:2.0
        PRODID:-//Trash Tenor//Tests//DE
        {events}
        END:VCALENDAR
        """;
}

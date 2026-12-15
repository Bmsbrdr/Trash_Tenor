using TrashTenor.Shared;

namespace TrashTenor.Tests;

public class ReminderTests
{
    [Fact]
    public void PersonalReminderMatchesOnlyAssignedPerson()
    {
        var now = new DateTimeOffset(2026,12,7,18,0,0,TimeSpan.Zero);
        var today = HouseholdClock.Today(now);
        var dashboard = new DashboardDto(today,today.AddDays(1),
            [new DayDto(today.AddDays(1),"B",[new BinDto(1,"Bio",null,false)])]);
        Assert.Null(ReminderRules.Text(dashboard,now,"A"));
        Assert.NotNull(ReminderRules.Text(dashboard,now,"b"));
    }

    private static readonly DateOnly Today = new(2026,12,7);
    private static DashboardDto Dashboard(bool done) => new(Today, Today.AddDays(1),
        [new(Today.AddDays(1), "A", [new(1,"Papier","Blau",done), new(2,"Bio","Braun",true)])]);

    [Theory]
    [InlineData(16, null)]
    [InlineData(17, "2026-12-07-18")]
    [InlineData(18, "2026-12-07-19")]
    [InlineData(19, "2026-12-07-20")]
    [InlineData(20, "2026-12-07-21")]
    [InlineData(21, null)]
    public void BerlinEveningWindows(int utcHour,string? window)
    {
        var time = new DateTimeOffset(2026,12,7,utcHour,59,59,TimeSpan.Zero);
        Assert.Equal(window,ReminderRules.Window(time));
        Assert.Null(ReminderRules.Text(Dashboard(true),time));
        var message = ReminderRules.Text(Dashboard(false),time);
        if (window == null) Assert.Null(message);
        else { Assert.Contains("Papier (Blau)",message); Assert.DoesNotContain("Bio",message); }
    }

    [Fact]
    public void IgnoresStaleDashboardAndObservesSummerTime()
    {
        var summer = new DateTimeOffset(2026,7,1,16,0,0,TimeSpan.Zero);
        Assert.Equal("2026-07-01-18",ReminderRules.Window(summer));
        Assert.Null(ReminderRules.Text(Dashboard(false),summer));
    }
}

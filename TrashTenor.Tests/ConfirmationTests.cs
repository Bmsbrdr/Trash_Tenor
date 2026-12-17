using TrashTenor.Shared;

public class ConfirmationTests
{
    [Fact]
    public void ReportsOnlyObservedTransitionsAndAllowsReopening()
    {
        var date = new DateOnly(2026, 12, 17);
        DashboardDto State(bool done) => new(date, date.AddDays(1),
            [new(date, "A", [new(1, "Papier", null, done), new(2, "Bio", null, true)])]);
        var first = ReminderRules.Confirmations(State(false), "");
        Assert.Null(first.Message);
        var next = ReminderRules.Confirmations(State(true), first.Snapshot);
        Assert.Equal("Papier am 17.12.", next.Message);
        Assert.Null(ReminderRules.Confirmations(State(true), next.Snapshot).Message);
        var reopened = ReminderRules.Confirmations(State(false), next.Snapshot);
        Assert.Equal(next.Message, ReminderRules.Confirmations(State(true), reopened.Snapshot).Message);
    }
}

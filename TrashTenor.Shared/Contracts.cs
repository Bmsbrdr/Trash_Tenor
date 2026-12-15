namespace TrashTenor.Shared;

public record PersonDto(int Id, string Name);
public record NameRequest(string Name);
public record KeyRequest(string Key);
public record SettingsDto(string Address, string PostalCode);
public record BinDto(int Id, string Type, string? Color, bool Done, bool IsExample = false);
public record DayDto(DateOnly Date, string? Person, List<BinDto> Bins, int Unread = 0);
public record DashboardDto(DateOnly Today, DateOnly Tomorrow, List<DayDto> Days, int LastMessageId = 0, PersonDto? Me = null);
public record DoneRequest(bool Done, int? PersonId = null);
public record MessageRequest(int PersonId, string Text);
public record MessageDto(int Id, string Author, string Text, DateTime CreatedAt);
public record ImportResult(int Added);

public static class HouseholdClock
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
    public static DateTime Local(DateTimeOffset now) => TimeZoneInfo.ConvertTime(now, Zone).DateTime;
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(Local(now));
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TrashTenor.Api.Calendar;
using TrashTenor.Api.Data;

namespace TrashTenor.Tests;

public class ScheduleTests
{
    [Fact]
    public async Task RotationGroupsBinsPreservesStartedDaysAndRebalancesOpenFutureDays()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteDb(new DbContextOptionsBuilder<SqliteDb>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var schedule = new Schedule(db);
        var today = new DateOnly(2026,12,7);
        var tomorrow = today.AddDays(1);
        CalendarItem[] items = [new(tomorrow,"Papier","Blau"),new(tomorrow,"Bio","Braun"),
            new(today.AddDays(3),"Bio","Braun"),new(today.AddDays(4),"Bio","Braun")];
        Assert.Equal(4,await schedule.Import(items,today));
        Assert.All(await db.Days.ToListAsync(),d => Assert.Null(d.PersonId));
        var people = new[]{new Person{Name="A"},new Person{Name="B"}};
        db.AddRange(people);
        await db.SaveChangesAsync();
        await schedule.Rotate(today);
        async Task<int?[]> Assignments() => await db.Days.OrderBy(d => d.Date).Select(d => d.PersonId).ToArrayAsync();
        Assert.Equal(new int?[]{1,2,1},await Assignments());
        var first = await db.Bins.FirstAsync(b => b.Date == tomorrow);
        first.Done = true;
        db.Messages.Add(new DayMessage {Date=tomorrow,Author="A",Text="Erledigt",CreatedAt=DateTime.UtcNow});
        await db.SaveChangesAsync();
        Assert.Equal(0,await schedule.Import(items,today));
        Assert.True(first.Done);
        Assert.Single(await db.Messages.ToListAsync());
        db.Add(new Person{Name="C"});
        await db.SaveChangesAsync();
        await schedule.Import([new(today.AddDays(2),"Rest","Rot")],today);
        Assert.Equal(new int?[]{1,2,3,1},await Assignments());
        people[0].Active = false;
        await db.SaveChangesAsync();
        await schedule.Rotate(today);
        Assert.Equal(new int?[]{1,2,3,2},await Assignments());
    }

    [Fact]
    public async Task CleanupAfterSleepKeepsTodayAndRotationWithoutKeepingHistory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteDb(new DbContextOptionsBuilder<SqliteDb>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var today = TrashTenor.Shared.HouseholdClock.Today(new DateTimeOffset(2026,6,1,22,0,0,TimeSpan.Zero));
        Assert.Equal(new DateOnly(2026,6,2),today);
        var old = today.AddDays(-4);
        db.People.AddRange(new Person{Name="A"},new Person{Name="B"});
        db.Settings.Add(new HouseholdSettings {Id=1, Address="Testweg 1", PostalCode="12345"});
        await db.SaveChangesAsync();
        var schedule = new Schedule(db);
        await schedule.Import([new(old,"Bio",null),new(today,"Papier",null)],old);
        foreach (var date in new[]{old,today})
        {
            db.Messages.Add(new DayMessage {Date=date,Author="A",Text="Test",CreatedAt=DateTime.UtcNow});
            db.Absences.Add(new Absence {PersonId=1,Start=date,End=date});
            (await db.Bins.SingleAsync(b => b.Date == date)).Done = true;
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await Retention.Purge(db,today);
        await Retention.Purge(db,today);
        Assert.Equal(today,(await db.Messages.SingleAsync()).Date);
        Assert.Equal(today,(await db.Absences.SingleAsync()).End);
        Assert.True((await db.Bins.SingleAsync()).Done);
        Assert.Equal(today,(await db.Days.SingleAsync()).Date);
        Assert.Equal("Testweg 1",(await db.Settings.SingleAsync()).Address);
        Assert.Equal(1,(await db.Settings.SingleAsync()).LastPersonId);
        db.ChangeTracker.Clear();
        await Retention.Purge(db,today.AddDays(1));
        Assert.Empty(await db.Days.ToListAsync());
        Assert.Equal(2,(await db.Settings.SingleAsync()).LastPersonId);
        Assert.Equal(1,await schedule.Import([new(old,"Bio",null),new(today.AddDays(2),"Rest",null)],today.AddDays(1)));
        Assert.Equal(1,(await db.Days.SingleAsync()).PersonId);
    }

    [Fact]
    public void RenderConnectionDecodesCredentialsAndSslMode()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(
            Connections.Postgres("postgres://user:p%40ss%3Aword@example.invalid:5433/test?sslmode=verify-full"));
        Assert.Equal("p@ss:word",connection.Password);
        Assert.Equal(5433,connection.Port);
        Assert.Equal(Npgsql.SslMode.VerifyFull,connection.SslMode);
    }
}

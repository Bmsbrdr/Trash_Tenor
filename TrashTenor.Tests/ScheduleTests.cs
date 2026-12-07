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
    public void RenderConnectionDecodesCredentialsAndSslMode()
    {
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(
            Connections.Postgres("postgres://user:p%40ss%3Aword@example.invalid:5433/test?sslmode=verify-full"));
        Assert.Equal("p@ss:word",connection.Password);
        Assert.Equal(5433,connection.Port);
        Assert.Equal(Npgsql.SslMode.VerifyFull,connection.SslMode);
    }
}

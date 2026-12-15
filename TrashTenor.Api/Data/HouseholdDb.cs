using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;

namespace TrashTenor.Api.Data;

public class Person
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public bool Active { get; set; } = true;
}

public class PickupDay
{
    public DateOnly Date { get; set; }
    public bool Pinned { get; set; }
    public int? PersonId { get; set; }
    public Person? Person { get; set; }
    public List<Bin> Bins { get; set; } = [];
}

public class Absence
{
    public int Id { get; set; }
    public int PersonId { get; set; }
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
}

public class Bin
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public required string Type { get; set; }
    public string? Color { get; set; }
    public bool Done { get; set; }
    public bool IsExample { get; set; }
}

public class DayMessage
{
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public required string Author { get; set; }
    public required string Text { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class HouseholdSettings
{
    public int Id { get; set; }
    public int? LastPersonId { get; set; }
    public string Address { get; set; } = "";
    public string PostalCode { get; set; } = "";
}

public abstract class HouseholdDb(DbContextOptions options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<PickupDay> Days => Set<PickupDay>();
    public DbSet<Bin> Bins => Set<Bin>();
    public DbSet<DayMessage> Messages => Set<DayMessage>();
    public DbSet<HouseholdSettings> Settings => Set<HouseholdSettings>();

    // Serialize writes and cleanup across PostgreSQL instances. SQLite takes a write lock at transaction start.
    public async Task LockHousehold(CancellationToken token = default)
    {
        if (Database.IsNpgsql()) await Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(84157314)", token);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Person>().HasIndex(p => p.Name).IsUnique();
        model.Entity<PickupDay>().HasKey(d => d.Date);
        model.Entity<PickupDay>().HasMany(d => d.Bins).WithOne().HasForeignKey(b => b.Date);
        model.Entity<Bin>().HasIndex(b => new { b.Date, b.Type }).IsUnique();
        model.Entity<DayMessage>().HasOne<PickupDay>().WithMany().HasForeignKey(m => m.Date);
        model.Entity<DayMessage>().HasIndex(m => new { m.Date, m.Id });
        model.Entity<DayMessage>().Property(m => m.CreatedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}
public class SqliteDb(DbContextOptions<SqliteDb> options) : HouseholdDb(options);
public class PostgresDb(DbContextOptions<PostgresDb> options) : HouseholdDb(options);

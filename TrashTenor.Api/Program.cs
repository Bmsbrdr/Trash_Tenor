using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using TrashTenor.Api.Calendar;
using TrashTenor.Api.Data;
using TrashTenor.Shared;

var builder = WebApplication.CreateBuilder(args);
var key = builder.Configuration["HOUSEHOLD_KEY"];
if (string.IsNullOrWhiteSpace(key))
    throw new InvalidOperationException("Bitte HOUSEHOLD_KEY setzen.");
var keyHash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
var cookieVersion = Convert.ToHexString(keyHash)[..16];
bool ValidKey(string candidate) => CryptographicOperations.FixedTimeEquals(keyHash, SHA256.HashData(Encoding.UTF8.GetBytes(candidate)));
if (builder.Configuration["PORT"] is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{int.Parse(port)}");
var url = builder.Configuration["DATABASE_URL"];
if (string.IsNullOrWhiteSpace(url))
{
    builder.Services.AddDbContext<SqliteDb>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Sqlite") ?? "Data Source=trash-tenor.db"));
    builder.Services.AddScoped<HouseholdDb>(sp => sp.GetRequiredService<SqliteDb>());
}
else
{
    var connection = Connections.Postgres(url);
    builder.Services.AddDbContext<PostgresDb>(o => o.UseNpgsql(connection));
    builder.Services.AddScoped<HouseholdDb>(sp => sp.GetRequiredService<PostgresDb>());
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDataProtection().SetApplicationName("TrashTenor")
    .PersistKeysToDbContext<HouseholdDb>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<Abfallnavi>(c => {
    c.Timeout = TimeSpan.FromSeconds(8);
    c.MaxResponseContentBufferSize = 8000000;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<Schedule>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton(new HouseholdVersion(cookieVersion));
builder.Services.AddScoped<Profile>();
builder.Services.AddNotifications();
builder.Services.AddSingleton<Retention>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Retention>());
builder.Services.AddSingleton<IWasteCalendarProvider, MockWasteCalendarProvider>();
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 4 * 1024 * 1024);
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "trash-tenor.session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    o.ExpireTimeSpan = TimeSpan.FromDays(90);
    o.Events.OnValidatePrincipal = ctx =>
    {
        if (ctx.Principal?.FindFirstValue("version") != cookieVersion) ctx.RejectPrincipal();
        return Task.CompletedTask;
    };
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("android-tests", _ => RateLimitPartition.GetFixedWindowLimiter("tests",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 150, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});
var app = builder.Build();
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<HouseholdDb>().Database.MigrateAsync();
var retention = app.Services.GetRequiredService<Retention>();
await retention.EnsureCurrent(CancellationToken.None);
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api"))
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (ctx.Request.Path != "/api/session" && ctx.User.Identity?.IsAuthenticated != true)
        {
            var auth = ctx.Request.Headers.Authorization.ToString();
            if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !ValidKey(auth[7..]))
            {
                ctx.Response.StatusCode = 401;
                return;
            }
        }
        if (ctx.Request.Method != "GET" && ctx.Request.Headers["Sec-Fetch-Site"] == "cross-site")
        {
            ctx.Response.StatusCode = 403;
            return;
        }
    }
    await next();
});
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapPost("/api/session", async (KeyRequest input, HttpContext ctx) =>
{
    if (string.IsNullOrEmpty(input.Key) || !ValidKey(input.Key)) return Results.Unauthorized();
    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("version", cookieVersion)], "household"));
    await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new AuthenticationProperties { IsPersistent = true });
    return Results.NoContent();
}).RequireRateLimiting("login");
app.MapReminderJob();
app.MapAndroidTests();
var api = app.MapGroup("/api");
api.AddEndpointFilter(async (context, next) =>
{
    await retention.EnsureCurrent(context.HttpContext.RequestAborted);
    if (HttpMethods.IsGet(context.HttpContext.Request.Method)) return await next(context);
    var db = context.HttpContext.RequestServices.GetRequiredService<HouseholdDb>();
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.LockHousehold(context.HttpContext.RequestAborted);
    var result = await next(context);
    await tx.CommitAsync();
    if (db.ChangeTracker.Entries<Delivery>().Any())
        context.HttpContext.RequestServices.GetRequiredService<PushWorker>().Wake();
    return result;
});
api.MapProfiles();
api.MapNotifications();
api.MapGet("/dashboard", async (HouseholdDb db, TimeProvider clock, Profile profile) =>
{
    var today = HouseholdClock.Today(clock.GetUtcNow());
    var me = await profile.Me();
    var unread = me == null ? new Dictionary<DateOnly,int>() : await db.Messages
        .Where(m => m.Date >= today && m.Author != me.Name &&
            !db.Reads.Any(r => r.Date == m.Date && r.PersonId == me.Id && r.Through >= m.Id))
        .GroupBy(m => m.Date).Select(g => new {Date=g.Key, Count=g.Count()})
        .ToDictionaryAsync(g => g.Date,g => g.Count);
    var days = await db.Days.AsNoTracking().Where(d => d.Date >= today).OrderBy(d => d.Date)
        .Select(d => new DayDto(d.Date, d.Person == null ? null : d.Person.Name,
            d.Bins.OrderBy(b => b.Id).Select(b => new BinDto(b.Id,b.Type,CalendarImport.BinColor(b.Type,b.Color),b.Done,b.IsExample)).ToList())).ToListAsync();
    return new DashboardDto(today, today.AddDays(1), days.Select(d => d with { Unread=unread.GetValueOrDefault(d.Date) }).ToList(),
        await db.Messages.MaxAsync(m => (int?)m.Id) ?? 0, me);
});
api.MapPlanning();
api.MapNavi();
api.MapGet("/people", (HouseholdDb db) => db.People.Where(p => p.Active).OrderBy(p => p.Id)
    .Select(p => new PersonDto(p.Id,p.Name)).ToListAsync());
api.MapPost("/people", async (NameRequest input, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
{
    var name = input.Name?.Trim().ToUpperInvariant();
    if (string.IsNullOrEmpty(name) || name.Length > 20 || name.Any(char.IsControl)) return Error("Bitte ein Kürzel mit 1 bis 20 Zeichen eingeben.");
    var person = await db.People.SingleOrDefaultAsync(p => p.Name == name);
    if (person?.Active == true) return Results.Conflict(new {error = "Dieses Kürzel ist bereits aktiv."});
    if (person == null) db.People.Add(person = new Person { Name = name });
    person.Active = true;
    await db.SaveChangesAsync();
    await schedule.Rotate(HouseholdClock.Today(clock.GetUtcNow()));
    return Results.Ok(new PersonDto(person.Id,person.Name));
});
api.MapDelete("/people/{id:int}", async (int id, HouseholdDb db, Schedule schedule, TimeProvider clock) =>
{
    var person = await db.People.FindAsync(id);
    if (person?.Active != true) return Results.NotFound();
    person.Active = false;
    await db.Devices.Where(d => d.PersonId == id).ExecuteDeleteAsync();
    await db.Reads.Where(r => r.PersonId == id).ExecuteDeleteAsync();
    await db.SaveChangesAsync();
    await schedule.Rotate(HouseholdClock.Today(clock.GetUtcNow()));
    return Results.NoContent();
});
api.MapGet("/settings", async (HouseholdDb db) => await db.Settings.Select(s => new SettingsDto(s.Address,s.PostalCode)).FirstOrDefaultAsync() ?? new SettingsDto("",""));
api.MapPut("/settings", async (SettingsDto input, HouseholdDb db) =>
{
    if (string.IsNullOrWhiteSpace(input.Address) || input.Address.Length > 250 ||
        input.PostalCode?.Length != 5 || !input.PostalCode.All(char.IsAsciiDigit)) return Error("Adresse und fünfstellige PLZ eingeben.");
    var settings = await db.Settings.FindAsync(1);
    if (settings == null) db.Add(settings = new HouseholdSettings { Id = 1 });
    settings.Address = input.Address.Trim();
    settings.PostalCode = input.PostalCode;
    await db.SaveChangesAsync();
    return Results.NoContent();
});
api.MapPost("/provider/refresh", async (HouseholdDb db, IWasteCalendarProvider provider, Schedule schedule, TimeProvider clock) =>
{
    var settings = await db.Settings.FindAsync(1);
    if (string.IsNullOrWhiteSpace(settings?.Address)) return Error("Bitte zuerst Adresse und PLZ speichern.");
    var today = HouseholdClock.Today(clock.GetUtcNow());
    return Results.Ok(new ImportResult(await schedule.Import(provider.Fetch(settings.Address,settings.PostalCode,today),today,provider is MockWasteCalendarProvider)));
});
api.MapPost("/import", async (HttpRequest req, Schedule schedule, TimeProvider clock) =>
{
    if (!req.HasFormContentType) return Error("Kalenderdatei als Formular hochladen.");
    try
    {
        var file = (await req.ReadFormAsync()).Files.GetFile("file");
        if (file == null || file.Length is 0 or > 4000000 ||
            Path.GetExtension(file.FileName).ToLowerInvariant() is not (".ics" or ".ical")) return Error("Eine .ics- oder .ical-Datei bis 4 MB auswählen.");
        using var reader = new StreamReader(file.OpenReadStream());
        var today = HouseholdClock.Today(clock.GetUtcNow());
        var items = CalendarImport.Parse(await reader.ReadToEndAsync(),today);
        return Results.Ok(new ImportResult(await schedule.Import(items,today)));
    }
    catch (FormatException ex) { return Error(ex.Message); }
    catch (InvalidDataException) { return Error("Ungültige oder zu große Datei."); }
});
api.MapGet("/days/{date}/messages", (DateOnly date, HouseholdDb db) => db.Messages.Where(m => m.Date == date)
    .OrderBy(m => m.Id).Select(m => new MessageDto(m.Id,m.Author,m.Text,m.CreatedAt)).ToListAsync());
api.MapPost("/days/{date}/messages", async (DateOnly date, MessageRequest input, HouseholdDb db, TimeProvider clock, Profile profile, Notifications push) =>
{
    var me = await profile.Me();
    if (me != null && me.Id != input.PersonId) return Results.Conflict(new {error="Kürzel geändert. Bitte neu laden."});
    var message = input.Text?.Trim();
    if (string.IsNullOrEmpty(message) || message.Length > 2000) return Error("Nachricht mit 1 bis 2000 Zeichen eingeben.");
    if (!await db.Days.AnyAsync(d => d.Date == date)) return Results.NotFound();
    var person = await db.People.SingleOrDefaultAsync(p => p.Id == input.PersonId && p.Active);
    if (person == null) return Error("Bitte ein aktives Schreibkürzel wählen.");
    var entry = new DayMessage { Date = date, Author = person.Name, Text = message, CreatedAt = clock.GetUtcNow().UtcDateTime };
    db.Messages.Add(entry);
    await db.SaveChangesAsync();
    await push.NotifyOthers(date,person.Id,$"chat-{entry.Id}",$"Neue Nachricht von {person.Name} zur Abholung am {date:dd.MM.}",true);
    return Results.Ok(new MessageDto(entry.Id,entry.Author,entry.Text,entry.CreatedAt));
});
app.Run();

static IResult Error(string message) => Results.BadRequest(new {error = message});

public partial class Program { }

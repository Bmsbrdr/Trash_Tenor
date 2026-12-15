using Microsoft.Extensions.Caching.Memory;
using TrashTenor.Shared;
using TrashTenor.Api.Data;

namespace TrashTenor.Api.Calendar;

public record Choice(int Id, string Name, string? OrtsteilName = null);
public record House(int Id, string Nr, string? Plz);
public record Street(House[] HausNrList);
public record District(int FraktionId);
public record Collection(DateOnly Datum, District Bezirk);
public record Place(string Name);
public record Location(string Region, int Id, string Name);

public class Abfallnavi(HttpClient client, IMemoryCache cache)
{
    static readonly string[] Regions = "aachen zew2 aw-bgl2 bav din dorsten gt2 hlv coe krhs pi krwaf lindlar stl nds nuernberg roe solingen wml2".Split(' ');

    async Task<T> Read<T>(string url, CancellationToken token) where T : class =>
        await cache.GetOrCreateAsync(url, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);
            using var response = await client.GetAsync(url, token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(token) ?? throw new InvalidDataException();
        }) ?? throw new InvalidDataException();

    public Task<T> Fetch<T>(string region, string path, CancellationToken token) where T : class
    {
        if (!Regions.Contains(region)) throw new InvalidDataException();
        return Read<T>($"https://{region}-abfallapp.regioit.de/abfall-app-{region}/rest/{path}",token);
    }

    public async Task<object> Search(string q, CancellationToken token)
    {
        q = q.Trim();
        if (q.Length is < 2 or > 80) throw new InvalidDataException();
        var postal = q.All(char.IsAsciiDigit);
        if (postal && q.Length != 5) throw new InvalidDataException();
        var names = postal ? (await Read<Place[]>($"https://openplzapi.org/de/Localities?postalCode={q}&pageSize=50",token))
            .Select(p => p.Name).ToArray() : [q];
        var results = await Task.WhenAll(Regions.Select(async region =>
        {
            try
            {
                var towns = await Fetch<Choice[]>(region,"orte",token);
                return towns.Where(t => names.Any(n => postal ? t.Name.Equals(n,StringComparison.OrdinalIgnoreCase)
                    : t.Name.Contains(n,StringComparison.OrdinalIgnoreCase)))
                    .Select(t => new Location(region,t.Id,t.Name)).ToArray();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidDataException)
            { return null; }
        }));
        return new { towns = results.OfType<Location[]>().SelectMany(t => t).OrderBy(t => t.Name), unavailable = results.Count(t => t == null) };
    }

    public async Task<CalendarItem[]> Dates(string region, int id, bool house, DateOnly today, CancellationToken token)
    {
        var path = (house ? "hausnummern/" : "strassen/") + id;
        var types = await Fetch<Choice[]>(region,path+"/fraktionen",token);
        if (types.Length == 0) return [];
        var query = string.Join("&",types.Select(t => "fraktion="+t.Id));
        var dates = await Fetch<Collection[]>(region,path+"/termine?"+query,token);
        return dates.Where(d => d.Datum >= today && d.Bezirk != null)
            .Join(types,d => d.Bezirk.FraktionId,t => t.Id,(d,t) => new CalendarItem(d.Datum,t.Name,null))
            .Distinct().OrderBy(i => i.Date).ToArray();
    }
}

public static class NaviRoutes
{
    public static void MapNavi(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/navi");
        group.AddEndpointFilter(async (ctx,next) =>
        {
            try { return await next(ctx); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidDataException)
            { return Results.BadRequest(new {error="Orts- oder Kalenderdaten nicht verfügbar. Eingabe prüfen oder Kalenderdatei importieren."}); }
        });
        group.MapGet("/towns", (string q, Abfallnavi service, CancellationToken ct) => service.Search(q,ct));
        group.MapGet("/{region}/streets/{id:int}", (string region,int id, Abfallnavi service,CancellationToken ct) =>
            service.Fetch<Choice[]>(region,$"orte/{id}/strassen",ct));
        group.MapGet("/{region}/houses/{id:int}", async (string region,int id, Abfallnavi service,CancellationToken ct) =>
            (await service.Fetch<Street>(region,$"strassen/{id}",ct)).HausNrList ?? []);
        group.MapGet("/{region}/dates/{id:int}", (string region,int id,bool house,Abfallnavi service,TimeProvider clock,CancellationToken ct) =>
            service.Dates(region,id,house,HouseholdClock.Today(clock.GetUtcNow()),ct));
        group.MapPost("/import", async (CalendarItem[] items,Schedule schedule,TimeProvider clock) =>
        {
            var today = HouseholdClock.Today(clock.GetUtcNow());
            if (items.Length is 0 or > 2000 || items.Any(i => i == null || i.Date < today ||
                string.IsNullOrWhiteSpace(i.Type) || i.Type.Length > 100 || i.Color?.Length > 30))
                return Results.BadRequest(new {error="Ungültige Termine. Bitte erneut suchen."});
            return Results.Ok(new ImportResult(await schedule.Import(items,today)));
        });
    }
}

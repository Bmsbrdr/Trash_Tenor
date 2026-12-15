using Microsoft.EntityFrameworkCore;
using TrashTenor.Shared;

namespace TrashTenor.Api.Data;

public record Selection(int PersonId);
public record ReadMarker(int PersonId, int Through);

// This random cookie identifies a device only after household authentication.
public sealed class Profile(HouseholdDb db, TimeProvider clock, HouseholdVersion version, IHttpContextAccessor accessor)
{
    const string Cookie = "trash-tenor.device";
    HttpContext Context => accessor.HttpContext!;
    DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<DeviceProfile?> Current()
    {
        if (!Guid.TryParse(Context.Request.Cookies[Cookie], out var id)) return null;
        var now = Now;
        return await db.Devices.SingleOrDefaultAsync(d => d.Id == id && d.Version == version.Value && d.Expires > now);
    }

    public async Task<PersonDto?> Me()
    {
        var device = await Current();
        if (device == null) return null;
        return await db.People.Where(p => p.Active && p.Id == device.PersonId)
            .Select(p => new PersonDto(p.Id,p.Name)).SingleOrDefaultAsync();
    }

    public async Task<IResult> Choose(Selection input)
    {
        var person = await db.People.SingleOrDefaultAsync(p => p.Active && p.Id == input.PersonId);
        if (person == null) return Results.BadRequest(new {error="Dieses Kürzel ist nicht mehr aktiv."});
        var old = await Current();
        if (old != null && old.PersonId != person.Id)
        {
            db.Devices.Remove(old);
            old = null;
        }
        var device = old ?? new DeviceProfile { Id = Guid.NewGuid(), PersonId = person.Id, Version = version.Value };
        device.Expires = Now.AddDays(90);
        if (old == null) db.Devices.Add(device);
        await db.SaveChangesAsync();
        Context.Response.Cookies.Append(Cookie,device.Id.ToString(),new CookieOptions {
            HttpOnly=true, SameSite=SameSiteMode.Strict, Path="/",
            Secure=Context.Request.IsHttps || !Context.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment(),
            MaxAge=TimeSpan.FromDays(90)
        });
        return Results.Ok(new PersonDto(person.Id,person.Name));
    }
}

public record HouseholdVersion(string Value);

public static class Profiles
{
    public static void MapProfiles(this RouteGroupBuilder api)
    {
        api.MapPut("/profile", (Selection input, Profile profile) => profile.Choose(input));
        api.MapPut("/days/{date}/read", async (DateOnly date, ReadMarker input, HouseholdDb db, Profile profile) =>
        {
            var me = await profile.Me();
            if (me == null || me.Id != input.PersonId) return Results.Conflict();
            if (!await db.Messages.AnyAsync(m => m.Date == date && m.Id == input.Through)) return Results.NotFound();
            var marker = await db.Reads.FindAsync(me.Id,date);
            if (marker == null) db.Reads.Add(new ChatRead { PersonId=me.Id, Date=date, Through=input.Through });
            else marker.Through = Math.Max(marker.Through,input.Through);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }
}

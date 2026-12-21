using System.Security.Claims;
using System.Text;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Infrastructure;

namespace LogicMaple.Api;

internal static class CalendarEndpoints
{
    static Guid? Owner(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static void MapCalendar(this RouteGroupBuilder root, RouteGroupBuilder admin)
    {
        var events = root.MapGroup("/deadlines").RequireRateLimiting("public-search");
        events.MapGet("/", (ClaimsPrincipal user, CalendarStore store, CancellationToken ct) =>
            store.Browse(Owner(user), ct));
        events.MapGet("/export.ics", async (Guid? id, string? country, CalendarStore store, CancellationToken ct) =>
        {
            if ((id == null) == (country == null)) return Results.BadRequest();
            var rows = (await store.Browse(null, ct)).Items.Where(i => i.Details.Closes != null &&
                (id != null ? i.Id == id : i.Details.Country == country)).ToArray();
            return rows.Length == 0 ? Results.NotFound() :
                Results.File(Encoding.UTF8.GetBytes(CalendarExport.Render(rows)), "text/calendar", "LogicMaple.ics");
        });
        events.MapGet("/private.ics", async (string token, CalendarStore store, CancellationToken ct) =>
            Results.Text(await store.Feed(token, ct), "text/calendar", Encoding.UTF8));
        events.MapPost("/subscription", async (bool revoke, ClaimsPrincipal user, CalendarStore store, CancellationToken ct) =>
            Owner(user) is Guid owner ? Results.Ok(await store.Rotate(owner, revoke, ct)) : Results.Unauthorized())
            .Produces<Subscription>();
        events.MapPost("/{id:guid}/track", async (Guid id, int sequence, ClaimsPrincipal user, CalendarStore store, CancellationToken ct) =>
        {
            if (Owner(user) is not Guid owner) return Results.Unauthorized();
            await store.Watch(owner, id, sequence, ct);
            return Results.NoContent();
        });
        admin.MapPost("/deadlines", async (CalendarWrite input, ClaimsPrincipal user, CalendarStore store, CancellationToken ct) =>
            AdmissionsEndpoints.CanPublish(user) && Owner(user) is Guid actor
                ? Results.Ok(await store.Publish(input, actor, ct)) : Results.Forbid()).Produces<Guid>();
    }
}

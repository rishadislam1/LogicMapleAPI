using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.DataProtection;

namespace LogicMaple.Api;

internal sealed class SupportCipher(IDataProtectionProvider keys) : ISupportCipher
{
    IDataProtector Key(Guid ticket) => keys.CreateProtector("support.v1", ticket.ToString());
    public string Seal(Guid ticket, string text) => Key(ticket).Protect(text);
    public string Open(Guid ticket, string text) => Key(ticket).Unprotect(text);
}
internal static class SupportEndpoints
{
    static Guid Actor(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static bool Staff(ClaimsPrincipal user) => Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    public static void MapSupport(this RouteGroupBuilder root)
    {
        root.MapGet("/navigation", (SupportStore store, CancellationToken ct) => store.Menu(ct));
        root.MapPost("/navigation", (ClaimsPrincipal user, SiteMenu input, SupportStore store, CancellationToken ct) =>
            Staff(user) ? store.Publish(Actor(user), input, ct) : throw new UnauthorizedAccessException()).RequireAuthorization();
        foreach (var staff in new[] { false, true })
        {
            var group = root.MapGroup(staff ? "/admin/support" : "/me/support").RequireAuthorization();
            // Support agents work on purchased-tool tickets only. They cannot publish menus or change licences.
            if (staff) group.AddEndpointFilter((ctx, next) => Staff(ctx.HttpContext.User) || Access.HasRole(ctx.HttpContext.User, "support")
                ? next(ctx) : ValueTask.FromResult<object?>(Results.Forbid()));
            group.MapGet("/", (ClaimsPrincipal user, int? page, bool? resolved, SupportStore store, CancellationToken ct) => store.List(Actor(user), staff, page, resolved, ct, staff && !Staff(user)));
            group.MapPost("/", async (ClaimsPrincipal user, TicketChange input, SupportStore store, LicensingStore licences, CancellationToken ct) =>
            {
                string? context = null;
                if (!staff && input.Id == null && input.Licence is Guid licence)
                {
                    var owned = (await licences.Mine(Actor(user), ct)).SingleOrDefault(x => x.Id == licence) ?? throw new KeyNotFoundException();
                    context = $"{owned.Title} · licence {owned.Id}";
                }
                return await store.Write(Actor(user), staff, input, ct, context, staff && !Staff(user));
            });
        }
    }
}

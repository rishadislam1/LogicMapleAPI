using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed record LicenceRequest(Guid Licence);
internal sealed record ReleaseRequest(Guid Activation);
internal sealed record LicenceAction(Guid Licence, string Action, string Reason, string? Email);

internal static class LicensingEndpoints
{
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static bool Staff(ClaimsPrincipal user) => new[] { "owner", "administrator", "finance" }.Any(role => Access.HasRole(user, role));

    public static void MapLicensing(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/licensing").WithTags("Licensing").RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException e) { return Results.Problem(statusCode: 400, title: e.Message); }
            catch (LicenceDenied) { return Results.Problem(statusCode: 403, title: "No active licence for this request."); }
            catch (SeatsExhausted) { return Results.Problem(statusCode: 409, title: "No seat or release is available."); }
            catch (CheckoutConflict) { return Results.Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });
        group.MapGet("/offers", (LicensingStore store, CancellationToken ct) => store.Offers(false, ct));

        var device = group.MapGroup("/device");
        device.MapPost("/activate", (DeviceActivation input, LicensingStore store, CancellationToken ct) => store.Activate(input, ct));
        device.MapPost("/check", (DeviceProof input, LicensingStore store, CancellationToken ct) => store.Check(input, ct));
        device.MapPost("/deactivate", async (DeviceProof input, LicensingStore store, CancellationToken ct) =>
        {
            await store.Deactivate(input, ct);
            return Results.NoContent();
        });

        var member = group.MapGroup("").RequireAuthorization();
        member.MapGet("/mine", (ClaimsPrincipal user, LicensingStore store, CancellationToken ct) => store.Mine(Member(user), ct));
        member.MapPost("/codes", (LicenceRequest input, ClaimsPrincipal user, LicensingStore store, CancellationToken ct) =>
            store.Code(Member(user), input.Licence, ct));
        member.MapPost("/release", async (ReleaseRequest input, ClaimsPrincipal user, LicensingStore store, CancellationToken ct) =>
        {
            await store.Release(Member(user), input.Activation, ct);
            return Results.NoContent();
        });

        var admin = group.MapGroup("/admin").RequireAuthorization();
        // Support may look up one licence, order or account to answer a ticket, and change nothing.
        admin.AddEndpointFilter(async (context, next) => Staff(context.HttpContext.User) ||
            (Access.HasRole(context.HttpContext.User, "support") && context.HttpContext.Request.Method == "GET" &&
             Guid.TryParse(context.HttpContext.Request.Query["q"], out _) && context.HttpContext.Request.Path == "/v1/licensing/admin")
            ? await next(context) : Results.Forbid());
        admin.MapGet("", (Guid? q, LicensingStore store, CancellationToken ct) => store.Inspect(q, ct));
        admin.MapGet("/offers", (LicensingStore store, CancellationToken ct) => store.Offers(true, ct));
        admin.MapPost("/offers", (LicenceOffer input, LicensingStore store, CancellationToken ct) => store.Save(input, ct));
        admin.MapPost("", async (LicenceAction input, ClaimsPrincipal user, UserManager<Member> users, LicensingStore store, CancellationToken ct) =>
        {
            Guid? recipient = null;
            if (input.Action == "transfer")
                recipient = (await users.FindByEmailAsync(input.Email ?? "") is { EmailConfirmed: true } found ? found.Id : (Guid?)null)
                    ?? throw new ArgumentException("No verified account has that email.");
            return await store.Manage(Member(user), input.Licence, input.Action, input.Reason, recipient, ct);
        });
    }
}

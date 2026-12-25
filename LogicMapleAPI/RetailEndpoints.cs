using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class AcademyProducts(AcademyStore academy, AcademyMedia media, LicensingStore licences) : IRetailSource
{
    public async Task<RetailProduct[]> Offers(CancellationToken ct)
    {
        var offers = await academy.Catalogue(ct);
        var courses = offers.Where(o => o.Includes.Length == 0).ToDictionary(o => o.Id);
        ItemGrant Grant(Guid id) => new(new(RetailKind.Course, id), courses[id].Edition, "course-access");
        var learning = offers.Select(o => new RetailProduct(new(o.Includes.Length == 0 ? RetailKind.Course : RetailKind.Bundle, o.Id),
            o.Title, o.Edition, o.Prices.Select(p => new RetailPrice(p.Currency, p.Amount)).ToArray(),
            o.Includes.Length == 0 ? [Grant(o.Id)] : o.Includes.Select(Grant).ToArray()));
        // Tool variants are priced in BDT. A variant is not offered while any bundled course is unreleased.
        var tools = (await licences.Offers(false, ct)).Where(x => x.Offer.Courses.All(courses.ContainsKey)).Select(x =>
        {
            var separate = x.ToolPrice * x.Offer.Seats + x.Offer.Courses.Sum(id =>
                courses[id].Prices.FirstOrDefault(p => p.Currency == "BDT")?.Amount ?? 0);
            ItemGrant licence = new(new(RetailKind.ToolLicence, x.Offer.Tool), x.Edition, "tool-licence", x.Offer.Seats);
            return new RetailProduct(new(x.Offer.Courses.Length == 0 ? RetailKind.ToolLicence : RetailKind.Bundle, x.Offer.Id),
                x.Offer.Title, x.Edition, [new("BDT", x.Offer.PriceBdt)], [licence, .. x.Offer.Courses.Select(Grant)], separate);
        });
        return learning.Concat(tools).ToArray();
    }

    public async Task<HashSet<ProductRef>> Owned(Guid member, CancellationToken ct) =>
        (await media.OwnedCourses(member, ct)).Select(id => new ProductRef(RetailKind.Course, id))
            .Concat(await licences.Owned(member, ct)).ToHashSet();

    public async Task<PriceEntry[]> History(Guid id, CancellationToken ct) =>
        (await academy.PriceHistory(id, ct)).Select(o => new PriceEntry(id, o.Title, o.Revision, o.Release,
            o.Prices.Select(p => new RetailPrice(p.Currency, p.Amount)).ToArray())).ToArray();
}

internal static class RetailEndpoints
{
    static Guid Buyer(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void MapRetail(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/retail").WithTags("Retail").RequireAuthorization().RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: ex.Message); }
            catch (GatewayUnavailable) { return Results.Problem(statusCode: 503); }
            catch (VerificationFailed) { return Results.BadRequest(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (CheckoutConflict) { return Results.Conflict(); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });
        group.MapPost("/quotes", (CartInput input, ClaimsPrincipal user, CheckoutStore store, CancellationToken ct) =>
            store.Quote(Buyer(user), input, ct));
        group.MapPost("/orders", (ConfirmOrder input, ClaimsPrincipal user, CheckoutStore store, CancellationToken ct) =>
            store.Place(Buyer(user), input, ct));
        group.MapGet("/orders", (int page, string? q, ClaimsPrincipal user, CheckoutStore store, CancellationToken ct) =>
            store.Orders(Buyer(user), q, page, ct));
        group.MapGet("/orders/{id:guid}", (Guid id, ClaimsPrincipal user, CheckoutStore store, CancellationToken ct) =>
            store.Receipt(Buyer(user), id, ct));
        var admin = group.MapGroup("/admin");
        admin.AddEndpointFilter(async (context, next) =>
            new[] { "owner", "administrator", "finance" }.Any(role => Access.HasRole(context.HttpContext.User, role))
                ? await next(context) : Results.Forbid());
        group.MapGet("/orders/{id:guid}/payment", (Guid id, ClaimsPrincipal user, PaymentStore store, CancellationToken ct) =>
            store.View(id, Buyer(user), ct));
        group.MapPost("/orders/{id:guid}/payment", (Guid id, PaymentCommand command, ClaimsPrincipal user, PaymentStore store, CancellationToken ct) =>
            store.Apply(id, Buyer(user), false, command, ct));
        admin.MapGet("/orders/{id:guid}/payment", (Guid id, PaymentStore store, CancellationToken ct) =>
            store.View(id, null, ct));
        admin.MapPost("/orders/{id:guid}/payment", (Guid id, PaymentCommand command, ClaimsPrincipal user, PaymentStore store, CancellationToken ct) =>
            store.Apply(id, Buyer(user), true, command, ct));
        admin.MapGet("/orders", (int page, string? q, CheckoutStore store, CancellationToken ct) => store.Orders(null, q, page, ct));
        admin.MapGet("/orders/{id:guid}", (Guid id, CheckoutStore store, CancellationToken ct) => store.Receipt(null, id, ct));
        admin.MapGet("/prices/{id:guid}", (Guid id, IRetailSource source, CancellationToken ct) => source.History(id, ct));
        admin.MapGet("/coupons", (CheckoutStore store, CancellationToken ct) => store.Coupons(ct));
        admin.MapPost("/coupons", (CouponPlan input, ClaimsPrincipal user, CheckoutStore store, CancellationToken ct) =>
            store.Campaign(Buyer(user), input, ct));
    }
}

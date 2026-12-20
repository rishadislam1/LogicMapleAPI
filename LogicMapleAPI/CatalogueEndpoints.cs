using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal static class CatalogueEndpoints
{
    public static void MapCatalogue(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/catalogue").WithTags("Destination catalogue");
        group.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var admin = request.Path.StartsWithSegments("/v1/catalogue/admin");
            if (admin && !(CanEdit(context.HttpContext) ||
                (HttpMethods.IsGet(request.Method) && CanPublish(context.HttpContext))))
                return Results.Problem(statusCode: 403);
            if (!configured) return Results.Problem(statusCode: 503);

            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (InvalidCountry error) { return Results.Problem(statusCode: 400, title: error.Message); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (CatalogueConflict error) { return Results.Problem(statusCode: 409, title: error.Message); }
            catch (DbUpdateConcurrencyException) { return Results.Problem(statusCode: 409, title: "The saved version changed."); }
            catch (Exception error) when ((error as PostgresException ?? error.InnerException as PostgresException)?.SqlState
                is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.SerializationFailure)
            { return Results.Problem(statusCode: 409, title: "The catalogue changed. Reload and retry."); }
            catch (Exception error) when (error is NpgsqlException or TimeoutException || error.InnerException is NpgsqlException)
            { return Results.Problem(statusCode: 503); }
        });

        MapReads(group, false);
        var admin = group.MapGroup("/admin");
        MapReads(admin, true);
        admin.MapPut("/destinations/{code}", async (string code, DestinationWrite input, CatalogueStore store,
            HttpContext ctx, CancellationToken ct) =>
            Reply(await store.SaveDestination(code, input, CanPublish(ctx), Actor(ctx), ct)))
            .Produces<DestinationView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        admin.MapPost("/institutions", async (InstitutionWrite input, CatalogueStore store, HttpContext ctx, CancellationToken ct) =>
            Reply(await store.SaveInstitution(null, input, CanPublish(ctx), Actor(ctx), ct)))
            .Produces<InstitutionView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        admin.MapPut("/institutions/{id:guid}", async (Guid id, InstitutionWrite input, CatalogueStore store,
            HttpContext ctx, CancellationToken ct) =>
            Reply(await store.SaveInstitution(id, input, CanPublish(ctx), Actor(ctx), ct)))
            .Produces<InstitutionView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(503);
        admin.MapGet("/access", (HttpContext ctx) => new CataloguePermissions(CanEdit(ctx), CanPublish(ctx)));
    }

    private static bool CanPublish(HttpContext ctx) =>
        Access.HasRole(ctx.User, "reviewer") || Access.HasRole(ctx.User, "administrator") || Access.HasRole(ctx.User, "owner");
    private static bool CanEdit(HttpContext ctx) => Access.CanManageDirectory(ctx.User) || CanPublish(ctx);
    private static Guid? Actor(HttpContext ctx) =>
        Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier), out var value) ? value : null;

    private static IResult Reply<T>(T? item) where T : class =>
        item == null ? Results.Problem(statusCode: 403) : Results.Ok(item);

    private static void MapReads(RouteGroupBuilder group, bool admin)
    {
        group.MapGet("/destinations", (string? q, string? after, CatalogueStore store, CancellationToken ct) =>
            store.Destinations(q, after, admin, ct));
        group.MapGet("/destinations/{code}", async (string code, CatalogueStore store, CancellationToken ct) =>
            await store.Destination(code, admin, ct) is { } row ? Results.Ok(row) : Results.NotFound())
            .Produces<DestinationView>();
        group.MapGet("/institutions", (string? q, string? destination, Guid? after, CatalogueStore store, CancellationToken ct) =>
            store.Institutions(q, destination, after, admin, ct));
        group.MapGet("/institutions/{id:guid}", async (Guid id, CatalogueStore store, CancellationToken ct) =>
            await store.Institution(id, admin, ct) is { } row ? Results.Ok(row) : Results.NotFound())
            .Produces<InstitutionView>();
    }
}

public sealed record CataloguePermissions(bool Edit, bool Publish);

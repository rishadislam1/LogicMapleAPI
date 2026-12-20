using System.Security.Claims;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;

namespace LogicMaple.Api;

internal static class CountryExpansionEndpoints
{
    public static void AddCountryExpansion(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(_ => new ExpansionCountries(config.GetSection("CountryExpansion:Groups")
            .Get<Dictionary<string, string[]>>() ?? new(StringComparer.Ordinal)));
        services.AddScoped<CountryExpansion>();
    }

    public static void MapCountryExpansion(this WebApplication app)
    {
        var group = app.MapGroup("/v1/country-connectors").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            try { return await next(context); }
            catch (ReconciliationFailure error)
            {
                return Results.Json(new Outcome(error.Status, error.Code), statusCode: error.Status);
            }
        });
        group.MapGet("/coverage", async (ClaimsPrincipal user, CountryExpansion expansion, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await expansion.QueueAsync(ct)) : Results.Forbid())
            .Produces<ExpansionQueue>();

        var commands = group.MapGroup("").RequireRateLimiting("account");
        commands.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(24_576));
        commands.MapPost("/verify", async (CountryConnector connector, ClaimsPrincipal user, CountryExpansion expansion, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await expansion.VerifyAsync(connector, ct)) : Results.Forbid())
            .Produces<ConnectorScope>();
        commands.MapPost("/dry-run", async (CountryImport input, ClaimsPrincipal user, CountryExpansion expansion, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await expansion.PreviewAsync(input, ct)) : Results.Forbid())
            .Produces<ConnectorPreview>();
        commands.MapPost("/stage", async (CountryImport input, ClaimsPrincipal user, CountryExpansion expansion, CancellationToken ct) =>
        {
            if (!SourceAccess.CanSubmit(user) || !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) ||
                actor == Guid.Empty) return Results.Forbid();
            return Results.Ok(await expansion.StageAsync(input, actor, ct));
        }).Produces<Staged>();
    }
}

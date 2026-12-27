using System.Security.Claims;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;

namespace LogicMaple.Api;

internal sealed class SourceCatalogue(CatalogueStore directory, ProgrammeCatalogue programmes) : ISourceCatalogue
{
    public async Task<bool> DestinationExists(string destination, CancellationToken ct) =>
        await directory.Destination(destination, true, ct) is { Coverage: not "archived" };

    public async Task<InstitutionScope[]> Institutions(Guid[] ids, CancellationToken ct) =>
        (await directory.InstitutionsForSources(ids, ct)).Select(row => new InstitutionScope(row.Id,
            row.DestinationCode, row.Facts.Names.FirstOrDefault(n => n.Language == "en")?.Name
                ?? row.Facts.Names[0].Name)).ToArray();

    public async Task<ProgrammeScope[]> Programmes(Guid[] ids, CancellationToken ct) =>
        (await programmes.PublishedScopes(ids, ct)).Select(p => new ProgrammeScope(p.Id, p.InstitutionId, p.Cycle, p.Revision)).ToArray();
}

internal static class SourceEndpoints
{
    public static void AddSources(this IServiceCollection services, string? connection)
    {
        services.AddDbContext<IngestionDb>(o => { if (!string.IsNullOrWhiteSpace(connection)) IngestionDb.Configure(o, connection); });
        services.AddScoped<ISourceRegistry, SourceRegistry>();
        services.AddScoped<ISourceCatalogue, SourceCatalogue>();
    }

    // Unsafe methods under /v1 already require the anti-forgery token.
    public static void MapSources(this WebApplication app)
    {
        var sources = app.MapGroup("/v1/sources").RequireAuthorization();
        sources.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        sources.MapGet("/", async (string? state, string? query, int? page, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            await registry.ListAsync(user, state, query, page ?? 0, ct) is { } data ? Results.Ok(data) : Results.Forbid())
            .Produces<SourcePage>();
        sources.MapGet("/coverage", async (string? destination, string? category, int? cycle, int? page, ClaimsPrincipal user,
            Guid? institution, ISourceRegistry registry, CancellationToken ct) =>
            await registry.CoverageAsync(user, destination, category, cycle, page ?? 0, ct, institution) is { } data
                ? Results.Ok(data) : Results.Forbid()).Produces<CoveragePage>();
        sources.MapGet("/documents", async (string? country, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            await registry.DocumentsAsync(user, country, ct) is { } data ? Results.Ok(data) : Results.Forbid())
            .Produces<DocumentRow[]>();
        sources.MapGet("/documents/{country}/{name}", async (string country, string name, ClaimsPrincipal user,
            ISourceRegistry registry, CancellationToken ct) =>
        {
            if (!SourceAccess.CanRead(user)) return Results.Forbid();
            return await registry.DocumentAsync(user, country, name, ct) is { } content
                ? Results.Content(content, "application/json") : Results.NotFound();
        });
        sources.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
        {
            if (!SourceAccess.CanRead(user)) return Results.Forbid();
            return await registry.DetailAsync(user, id, ct) is { } data ? Results.Ok(data) : Results.NotFound();
        }).Produces<SourceDetail>();
        var write = sources.MapGroup("").RequireRateLimiting("account");
        write.MapPost("/", async (NewSource input, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            Reply(await registry.SubmitAsync(user, input, ct))).Produces<Outcome>(201);
        write.MapPost("/{id:guid}/revisions", async (Guid id, NewRevision input, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            Reply(await registry.ReviseAsync(user, id, input, ct))).Produces<Outcome>(201);
        write.MapPost("/{id:guid}/decisions", async (Guid id, Decision input, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            Reply(await registry.DecideAsync(user, id, input, ct))).Produces(204);
        write.MapPost("/{id:guid}/schedule", async (Guid id, ScheduleRequest input, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            Reply(await registry.ScheduleAsync(user, id, input, ct))).Produces(204);
        write.MapPost("/{id:guid}/fields", async (Guid id, FieldInput input, ClaimsPrincipal user, ISourceRegistry registry, CancellationToken ct) =>
            Reply(await registry.PublishAsync(user, id, input, ct))).Produces<Outcome>(201);
    }

    private static IResult Reply(Outcome outcome) => outcome.Status switch
    {
        204 => Results.NoContent(),
        _ => Results.Json(outcome, statusCode: outcome.Status)
    };
}

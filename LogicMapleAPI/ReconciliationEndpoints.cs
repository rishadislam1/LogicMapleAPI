using System.Security.Claims;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;

namespace LogicMaple.Api;

internal static class ReconciliationEndpoints
{
    public static void AddReconciliation(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton<IOcrText>(new TesseractText(config["Extraction:TesseractPath"],
            config["Extraction:TesseractLanguages"] ?? "eng"));
        services.AddHttpClient("local-extraction").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false
        });
        services.AddScoped<ISchemaExtraction>(sp => new LocalSchemaExtraction(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("local-extraction"), config["Extraction:OllamaModel"]));
        services.AddScoped<SnapshotExtractor>();
        services.AddScoped<ReconciliationStore>();
    }

    public static void MapReconciliation(this WebApplication app)
    {
        var group = app.MapGroup("/v1/extraction/reviews").RequireAuthorization();
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            try { return await next(context); }
            catch (ReconciliationFailure error)
            {
                return Results.Json(new Outcome(error.Status, error.Code), statusCode: error.Status);
            }
        });
        group.MapGet("/", async (int? page, string? country, ClaimsPrincipal user, ReconciliationStore store, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await store.ListAsync(page ?? 0, SourceAccess.CanReview(user),
                SourceAccess.CanSubmit(user), ct, country)) : Results.Forbid()).Produces<ReviewPage>();
        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, ReconciliationStore store, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await store.DetailAsync(id, SourceAccess.CanReview(user), ct))
                : Results.Forbid()).Produces<ReviewDetail>();

        var mutations = group.MapGroup("").RequireRateLimiting("account");
        mutations.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(24_576));
        mutations.MapPost("/", async (ExtractRequest request, ClaimsPrincipal user, ReconciliationStore store, CancellationToken ct) =>
        {
            if (!SourceAccess.CanSubmit(user) || !TryActor(user, out var actor)) return Results.Forbid();
            return Results.Ok(await store.StageAsync(request, actor, ct));
        }).Produces<Staged>();
        mutations.MapPost("/{id:guid}/decisions", async (Guid id, ReviewDecision request, ClaimsPrincipal user,
            ReconciliationStore store, CancellationToken ct) =>
        {
            if (!SourceAccess.CanReview(user) || !TryActor(user, out var actor)) return Results.Forbid();
            await store.DecideAsync(id, request, actor, ct);
            return Results.NoContent();
        }).Produces(204);
    }

    private static bool TryActor(ClaimsPrincipal user, out Guid actor) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out actor) && actor != Guid.Empty;
}

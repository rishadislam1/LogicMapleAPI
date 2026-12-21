using System.Security.Claims;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal static class DataQualityEndpoints
{
    private static readonly string[] BulkFields = ["name", "field", "level", "modality", "mode", "language", "credits", "duration"];

    public static void MapDataQuality(this WebApplication app)
    {
        var admin = app.MapGroup("/v1/data-quality").RequireAuthorization();
        admin.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        admin.MapGet("/", async (int? page, Guid? source, ClaimsPrincipal user, DataQualityStore store, CancellationToken ct) =>
            SourceAccess.CanRead(user) ? Results.Ok(await store.ReadAsync(page ?? 0, source, SourceAccess.CanReview(user), ct))
                : Results.Forbid()).Produces<QualityPage>();

        var writes = admin.MapGroup("").RequireRateLimiting("account").WithMetadata(new RequestSizeLimitAttribute(16_384));
        writes.MapPost("/{source:guid}/{category}/{cycle:int}/release", async (Guid source, string category, int cycle,
            QualityRelease input, ClaimsPrincipal user, DataQualityStore store, CancellationToken ct) =>
            Reviewer(user, out var actor) ? Reply(await store.ReleaseAsync(source, category, cycle, input, actor, ct))
                : Results.Forbid()).Produces(204);
        writes.MapPost("/reports/{id:guid}/resolve", async (Guid id, QualityResolution input, ClaimsPrincipal user,
            DataQualityStore store, CancellationToken ct) => Reviewer(user, out var actor)
                ? Reply(await store.ResolveAsync(id, input.Note, actor, ct)) : Results.Forbid()).Produces(204);
        writes.MapPost("/bulk-review", BulkReview).Produces<BulkReviewResult[]>();

        app.MapPost("/v1/data-reports", async (ErrorReportInput input, DataQualityStore store, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var result = await store.ReportAsync(input, ct);
            return Results.Json(new Outcome(result.Status, result.Reason), statusCode: result.Status);
        }).RequireRateLimiting("data-report").WithMetadata(new RequestSizeLimitAttribute(4096)).Produces<Outcome>(202);
    }

    private static async Task<IResult> BulkReview(BulkReviewInput input, ClaimsPrincipal user, IServiceScopeFactory scopes,
        CancellationToken ct)
    {
        if (!Reviewer(user, out var actor)) return Results.Forbid();
        if (input.Items is not { Length: >= 1 and <= 20 } || input.Items.Any(x => x == null || x.Id == Guid.Empty) ||
            input.Items.Select(x => x.Id).Distinct().Count() != input.Items.Length ||
            string.IsNullOrWhiteSpace(input.Note) || input.Note.Trim().Length > 500)
            return Results.BadRequest(new Outcome(400, "invalid-bulk-review"));
        var results = new List<BulkReviewResult>();
        foreach (var item in input.Items)
        {
            await using var scope = scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ReconciliationStore>();
            try
            {
                var detail = await store.DetailAsync(item.Id, true, ct);
                if (detail.Review.State != "resolved" || detail.Review.Version != item.Version || detail.TargetVersion != item.TargetVersion ||
                    detail.Withdrawn || detail.Review.Category is not ("institutions" or "programmes") ||
                    detail.Fields.Any(x => x.Value == null || x.Issue != null || !BulkFields.Contains(x.Field)) ||
                    detail.Current.Any(old => detail.Fields.Any(x => x.Field == old.Field && x.Value != old.Value)))
                {
                    results.Add(new(item.Id, 409, "individual-review-required"));
                    continue;
                }
                await store.DecideAsync(item.Id, new(item.Version, "approve", null, null, null, input.Note.Trim(),
                    TargetVersion: item.TargetVersion), actor, ct);
                results.Add(new(item.Id, 204));
            }
            catch (ReconciliationFailure error) { results.Add(new(item.Id, error.Status, error.Code)); }
        }
        return Results.Ok(results);
    }

    private static bool Reviewer(ClaimsPrincipal user, out Guid actor) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out actor) && actor != Guid.Empty && SourceAccess.CanReview(user);

    private static IResult Reply(Outcome result) => result.Status == 204 ? Results.NoContent() :
        Results.Json(result, statusCode: result.Status);
}

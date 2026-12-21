using System.Security.Claims;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal static class ScholarshipEndpoints
{
    public static void MapScholarships(this RouteGroupBuilder root, RouteGroupBuilder admin)
    {
        var awards = root.MapGroup("/scholarships").RequireRateLimiting("public-search");
        awards.MapGet("/", (string? q, string? provider, int? page, ScholarshipStore store, CancellationToken ct) =>
            store.Browse(q, provider, page ?? 0, false, ct));
        awards.MapGet("/{id:guid}", async (Guid id, ScholarshipStore store, CancellationToken ct) =>
            await store.Find(id, ct) is { } item ? Results.Ok(item) : Results.NotFound()).Produces<AwardView>();
        awards.MapPost("/match", (FundingRequest input, ScholarshipStore store, CancellationToken ct) =>
            store.Match(input, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        admin.MapGet("/scholarships", (string? q, int? page, ScholarshipStore store, CancellationToken ct) =>
            store.Browse(q, null, page ?? 0, true, ct));
        admin.MapPost("/scholarships", async (AwardWrite input, ClaimsPrincipal user, ScholarshipStore store, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var actor) ||
                input.Action != "draft" && !AdmissionsEndpoints.CanPublish(user)) return Results.Forbid();
            return Results.Ok(await store.Write(input, actor, ct));
        }).Produces<AwardView>().WithMetadata(new RequestSizeLimitAttribute(131072));
    }
}

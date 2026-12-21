using System.Security.Claims;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal static class StudyCostEndpoints
{
    public static void MapStudyCosts(this RouteGroupBuilder root, RouteGroupBuilder admin)
    {
        root.MapPost("/budget", (BudgetInput input, StudyCostStore store, CancellationToken ct) =>
            store.Calculate(input, ct)).RequireRateLimiting("public-search").WithMetadata(new RequestSizeLimitAttribute(32768));
        root.MapGet("/guides", (string country, StudyCostStore store, CancellationToken ct) =>
            store.List(country, false, ct)).RequireRateLimiting("public-search");
        admin.MapGet("/guides", (StudyCostStore store, CancellationToken ct) => store.List(null, true, ct));
        admin.MapPost("/guides", async (GuideRevision input, ClaimsPrincipal user, StudyCostStore store, CancellationToken ct) =>
            AdmissionsEndpoints.CanPublish(user) && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)
                ? Results.Ok(await store.Write(input, actor, ct)) : Results.Forbid())
            .Produces<int>().WithMetadata(new RequestSizeLimitAttribute(131072));
        admin.MapPost("/rates", async (RateImport input, ClaimsPrincipal user, StudyCostStore store, CancellationToken ct) =>
            AdmissionsEndpoints.CanPublish(user) && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var actor)
                ? Results.Ok(await store.Import(input, actor, ct)) : Results.Forbid())
            .Produces<int>().WithMetadata(new RequestSizeLimitAttribute(131072));
    }
}

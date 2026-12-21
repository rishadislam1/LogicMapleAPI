using System.Security.Claims;
using System.Text.Json;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal sealed class PlanPrivacy(IDataProtectionProvider keys, AssetLibrary assets) : IPlanPrivacy
{
    private IDataProtector Scope(Guid owner) => keys.CreateProtector("LogicMaple.Applications.v1", owner.ToString("D"));
    public string Protect(Guid owner, PersonalPlan value) => Scope(owner).Protect(JsonSerializer.Serialize(value));
    public PersonalPlan Read(Guid owner, string payload) => JsonSerializer.Deserialize<PersonalPlan>(Scope(owner).Unprotect(payload))!;
    public async Task<VaultFile[]> Available(Guid owner, CancellationToken ct) =>
        (await assets.AvailableDocuments(owner, ct)).Select(x => new VaultFile(x.Id, x.Name)).ToArray();
}

internal static class PlannerEndpoints
{
    static Guid Owner(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    public static void MapPlanner(this RouteGroupBuilder root)
    {
        var plans = root.MapGroup("/applications").RequireAuthorization().RequireRateLimiting("public-search")
            .WithMetadata(new RequestSizeLimitAttribute(131072));
        plans.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return Owner(user) != Guid.Empty && Access.HasRole(user, "student") ? await next(context) : Results.Forbid();
        });
        plans.MapGet("/", (ClaimsPrincipal user, PlannerStore store, CancellationToken ct) =>
            store.List(Owner(user), ct));
        plans.MapGet("/vault", (ClaimsPrincipal user, IPlanPrivacy privacy, CancellationToken ct) =>
            privacy.Available(Owner(user), ct));
        plans.MapPost("/", (PlanWrite input, ClaimsPrincipal user, PlannerStore store, CancellationToken ct) =>
            store.Save(Owner(user), input, ct));
        plans.MapDelete("/{id:guid}", async (Guid id, int version, ClaimsPrincipal user, PlannerStore store, CancellationToken ct) =>
        {
            await store.Delete(Owner(user), id, version, ct);
            return Results.NoContent();
        });
    }
}

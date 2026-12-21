using System.Security.Claims;
using System.Text.Json;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal sealed class ShortlistPrivacy(IDataProtectionProvider keys) : IShortlistPrivacy
{
    private IDataProtector Scope(Guid owner) => keys.CreateProtector("LogicMaple.Shortlists.v1", owner.ToString("D"));
    public string Protect(Guid owner, Shortlist value) => Scope(owner).Protect(JsonSerializer.Serialize(value));
    public Shortlist Read(Guid owner, string payload) => JsonSerializer.Deserialize<Shortlist>(Scope(owner).Unprotect(payload))!;
}

internal static class ShortlistEndpoints
{
    private static Guid Owner(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    public static void MapShortlists(this RouteGroupBuilder root)
    {
        root.MapPost("/comparisons/read", async (ReadComparison input, ShortlistStore store, CancellationToken ct) =>
        {
            var result = await store.Resolve(input.Token, ct);
            return result == null ? Results.NotFound() : Results.Ok(result);
        }).Produces<PublicComparison>().RequireRateLimiting("public-search").WithMetadata(new RequestSizeLimitAttribute(1024));

        var saved = root.MapGroup("/saved").RequireAuthorization().RequireRateLimiting("public-search")
            .WithMetadata(new RequestSizeLimitAttribute(524288));
        saved.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return Owner(user) != Guid.Empty && Access.HasRole(user, "student") ? await next(context) : Results.Forbid();
        });
        saved.MapGet("/", (ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) => store.Load(Owner(user), ct));
        saved.MapPut("/", (ShortlistState input, ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) =>
            store.Save(Owner(user), input, ct));
        saved.MapPost("/merge", (MergeChoices input, ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) =>
            store.Merge(Owner(user), input, ct));
        saved.MapGet("/links", (ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) => store.Links(Owner(user), ct));
        saved.MapPost("/links", (ShareSelection input, ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) =>
            store.Share(Owner(user), input, ct));
        saved.MapDelete("/links/{token:guid}", async (Guid token, ClaimsPrincipal user, ShortlistStore store, CancellationToken ct) =>
            await store.Revoke(Owner(user), token, ct) == 1 ? Results.NoContent() : Results.NotFound()).Produces(204);
    }
}

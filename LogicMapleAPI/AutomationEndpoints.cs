using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class FreeTutorials(TutorialStore books) : IToolTutorials
{
    public async Task Check(Guid id, CancellationToken ct)
    {
        try { await books.Read(id, false, ct); }
        catch (KeyNotFoundException) { throw new ArgumentException("Select a published free tutorial."); }
    }
}

internal static class AutomationEndpoints
{
    static bool Admin(ClaimsPrincipal user) => Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    static bool Reviewer(ClaimsPrincipal user) => Admin(user) || Access.HasRole(user, "reviewer");
    static Guid? Member(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public static void MapAutomation(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/automation").WithTags("Automation").RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException e) { return Results.Problem(statusCode: 400, title: e.Message); }
            catch (ToolConflict) { return Results.Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });
        group.MapGet("", (AutomationStore store, string? q, string? category, string? useCase, string? os,
            string? format, decimal? min, decimal? max, int? page, CancellationToken ct) =>
            store.List(false, q, category, useCase, os, format, min, max, page ?? 0, ct));
        group.MapGet("/products/{slug}", (string slug, ClaimsPrincipal user, AutomationStore store, CancellationToken ct) =>
            store.Read(slug, Member(user), false, ct));
        var staff = group.MapGroup("/admin").RequireAuthorization();
        staff.MapGet("", (ClaimsPrincipal user, AutomationStore store, string? q, int? page, CancellationToken ct) =>
            Reviewer(user) ? store.List(true, q, null, null, null, null, null, null, page ?? 0, ct) : throw new UnauthorizedAccessException());
        staff.MapGet("/{slug}", async (string slug, ClaimsPrincipal user, IScopedAccess access, AutomationStore store, CancellationToken ct) =>
        {
            if (!Reviewer(user) && !Access.HasRole(user, "product-manager")) throw new UnauthorizedAccessException();
            var detail = await store.Read(slug, Member(user), true, ct);
            if (!Reviewer(user) && !await access.AllowsAsync(user, new(ScopeKind.Product, detail.Card.Id), "product-manager", ct))
                throw new UnauthorizedAccessException();
            return detail;
        });
        staff.MapPost("", async (ToolCommand input, ClaimsPrincipal user, IScopedAccess access, AutomationStore store, CancellationToken ct) =>
        {
            var manage = Admin(user) || input.Id is Guid id && await access.AllowsAsync(user, new(ScopeKind.Product, id), "product-manager", ct);
            return await store.Change(input, new(Member(user) ?? Guid.Empty, manage, Reviewer(user)), ct);
        });
    }
}

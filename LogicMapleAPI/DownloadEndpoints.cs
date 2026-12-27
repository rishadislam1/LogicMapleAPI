using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Notifications.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed class BuildScanner(IMalwareScanner scanner) : IBuildScanner
{
    public Task<bool> Clean(byte[] content, CancellationToken ct) => scanner.CleanAsync(content, ct);
}

internal sealed record DownloadRequest(Guid Licence, Guid Build);
internal sealed record DownloadLink(string Url, DateTimeOffset Expires);
internal sealed record Announced(int Eligible, int Delivered);

internal static class DownloadEndpoints
{
    const string Purpose = "tool-build";
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static bool Admin(ClaimsPrincipal user) => Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    static bool Reviewer(ClaimsPrincipal user) => Admin(user) || Access.HasRole(user, "reviewer");

    static async Task<bool> Manages(ClaimsPrincipal user, Guid tool, IScopedAccess scopes, CancellationToken ct) =>
        Admin(user) || await scopes.AllowsAsync(user, new(ScopeKind.Product, tool), "product-manager", ct);

    public static void MapDownloads(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/downloads").WithTags("Downloads").RequireAuthorization().RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            // Purchased files and libraries must never be stored by a shared cache.
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            context.HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException e) { return Results.Problem(statusCode: 400, title: e.Message); }
            catch (DownloadDenied) { return Results.Problem(statusCode: 403, title: "This download is not available for your licence."); }
            catch (CheckoutConflict) { return Results.Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });
        group.MapGet("/library", (ClaimsPrincipal user, BuildStore store, CancellationToken ct) => store.Library(Member(user), ct));
        group.MapPost("/links", async (DownloadRequest input, ClaimsPrincipal user, BuildStore store, ISignedAccess links,
            TimeProvider clock, CancellationToken ct) =>
        {
            await store.Authorize(Member(user), input.Licence, input.Build, ct);
            var expires = clock.GetUtcNow().AddMinutes(5);
            var signed = links.Issue(new(input.Build, Member(user), Purpose, expires)).Url;
            return new DownloadLink("/api/v1/downloads/file?ticket=" + Uri.EscapeDataString(signed[(signed.IndexOf('#') + 1)..]), expires);
        }).Gate(ReleaseGates.Downloads);
        group.MapGet("/file", async (string ticket, ClaimsPrincipal user, HttpResponse response, BuildStore store,
            ISignedAccess links, CancellationToken ct) =>
        {
            // The link works only for the account it was made for, and only until it expires.
            var read = links.Read(ticket);
            if (read?.Variant != Purpose || read.Subject != Member(user)) throw new DownloadDenied();
            var file = await store.Open(Member(user), read.Asset, ct);
            response.Headers["X-Content-SHA256"] = file.Sha256;
            return Results.File(file.Content, "application/zip", file.Name);
        }).Gate(ReleaseGates.Downloads);

        group.MapGet("/admin/{tool:guid}", async (Guid tool, ClaimsPrincipal user, IScopedAccess scopes, BuildStore store, CancellationToken ct) =>
            Reviewer(user) || await Manages(user, tool, scopes, ct) ? Results.Ok(await store.List(tool, ct)) : Results.Forbid())
            .Produces<BuildView[]>();
        group.MapPost("/admin/{tool:guid}", async (Guid tool, [FromForm] string version, [FromForm] string guide, IFormFile file,
            ClaimsPrincipal user, IScopedAccess scopes, BuildStore store, CancellationToken ct) =>
        {
            if (!await Manages(user, tool, scopes, ct)) return Results.Forbid();
            if (file.Length > BuildPolicy.MaximumBytes) throw new ArgumentException("Upload a ZIP package up to 20 MB.");
            using var content = new MemoryStream();
            await file.CopyToAsync(content, ct);
            return Results.Ok(await store.Upload(Member(user), tool, version, guide, content.ToArray(), ct));
            // The application's own middleware already requires the antiforgery header.
        }).DisableAntiforgery().WithMetadata(new RequestSizeLimitAttribute(BuildPolicy.MaximumBytes + 65536)).Produces<BuildView>();
        group.MapPost("/admin/builds/{id:guid}", async (Guid id, BuildAction input, ClaimsPrincipal user, IScopedAccess scopes,
            BuildStore store, HttpContext context, CancellationToken ct) =>
        {
            // Only releasing is gated. Scanning and withdrawing must keep working.
            if (input.Action == "release" && !ReleaseGates.Open(context.RequestServices, ReleaseGates.ToolRelease))
                return ReleaseGates.Closed();
            var tool = await store.ToolOf(id, ct);
            // Releasing needs a reviewer. Withdrawing also works for a reviewer, to stop a bad release quickly.
            var allowed = input.Action == "release" ? Reviewer(user)
                : await Manages(user, tool, scopes, ct) || (input.Action == "withdraw" && Reviewer(user));
            return allowed ? Results.Ok(await store.Act(Member(user), id, input, ct)) : Results.Forbid();
        }).Produces<BuildView>();
        group.MapPost("/admin/builds/{id:guid}/notify", async (Guid id, ClaimsPrincipal user, BuildStore store,
            NoticePublisher notices, CancellationToken ct) =>
        {
            if (!Reviewer(user)) return Results.Forbid();
            var targets = await store.Targets(Member(user), id, ct);
            var delivered = 0;
            foreach (var target in targets.Members)
                if (await notices.PublishAsync(new(target.Member, "tool-update", target.Licence.ToString(),
                        ChangeKey.For(targets.Build, target.Member), targets.Title), ct))
                    delivered++;
            return Results.Ok(new Announced(targets.Members.Length, delivered));
        }).Produces<Announced>();
    }
}

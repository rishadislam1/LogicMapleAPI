using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal static class PublishingEndpoints
{
    static bool Publisher(ClaimsPrincipal user) => new[] { "reviewer", "owner", "administrator" }.Any(r => Access.HasRole(user, r));
    static Guid Actor(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static Guid? Author(ClaimsPrincipal user) => Publisher(user) || Access.HasRole(user, "editor") ? null : Actor(user);

    public static void MapPublishing(this WebApplication app, bool configured)
    {
        var publishing = app.MapGroup("/v1").WithTags("Publishing").RequireRateLimiting("public-search");
        publishing.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: ex.Message); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (RevisionConflict) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
            { return Results.Conflict(); }
            catch (NpgsqlException) { return Results.Problem(statusCode: 503); }
        });
        publishing.MapCommunity();
        publishing.MapSupport();
        publishing.MapVideoHub();
        var library = publishing.MapGroup("/me/reading").RequireAuthorization();
        library.MapGet("/", (ClaimsPrincipal user, ReadingStore store, CancellationToken ct) =>
            store.Get(Actor(user), ct));
        library.MapPost("/", (ClaimsPrincipal user, ReadingChange change, ReadingStore store, CancellationToken ct) =>
            store.Save(Actor(user), change, ct)).WithMetadata(new RequestSizeLimitAttribute(524288));
        library.MapGet("/offline/{page:guid}", (Guid page, ReadingStore store, CancellationToken ct) =>
            store.Download(page, ct));
        var books = publishing.MapGroup("/tutorials");
        books.MapGet("/", (string? q, int? page, TutorialStore store, CancellationToken ct) =>
            store.List(false, false, q, page ?? 0, ct));
        books.MapGet("/{id:guid}", (Guid id, TutorialStore store, CancellationToken ct) => store.Read(id, false, ct));
        books.MapPost("/{id:guid}/check/{lesson:guid}", (Guid id, Guid lesson, [FromBody] string answer, TutorialStore store, CancellationToken ct) => store.Check(id, lesson, answer, ct));
        var edits = books.MapGroup("/cms").RequireAuthorization();
        edits.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return Publisher(user) || Access.HasRole(user, "editor") ? await next(context) : Results.Forbid();
        });
        edits.MapGet("/", (string? q, int? page, ClaimsPrincipal user, TutorialStore store, CancellationToken ct) =>
            store.List(true, Publisher(user), q, page ?? 0, ct));
        edits.MapGet("/{id:guid}", (Guid id, TutorialStore store, CancellationToken ct) => store.Read(id, true, ct));
        edits.MapPost("/", (SaveBook input, ClaimsPrincipal user, TutorialStore store, CancellationToken ct) =>
            store.Save(input, Actor(user), Publisher(user), ct)).WithMetadata(new RequestSizeLimitAttribute(524288));

        var root = publishing.MapGroup("/articles");
        root.MapGet("/", (string? q, string? language, int? page, ArticleStore store, CancellationToken ct) =>
            store.Browse(false, null, q, language, page ?? 0, ct));
        root.MapGet("/read/{language}/{slug}", (string language, string slug, ArticleStore store, CancellationToken ct) =>
            store.Read(language, slug, ct));
        var cms = root.MapGroup("/cms").RequireAuthorization();
        cms.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return Publisher(user) || Access.HasRole(user, "author") || Access.HasRole(user, "editor")
                ? await next(context) : Results.Forbid();
        });
        cms.MapGet("/access", (ClaimsPrincipal user) => new EditorialAccess(Publisher(user)));
        cms.MapGet("/", (string? q, int? page, ClaimsPrincipal user, ArticleStore store, CancellationToken ct) =>
            store.Browse(true, Author(user), q, null, page ?? 0, ct));
        cms.MapGet("/{id:guid}", (Guid id, int? revision, ClaimsPrincipal user, ArticleStore store, CancellationToken ct) =>
            store.Draft(id, revision, Author(user), ct));
        cms.MapPost("/", (ArticleCommand input, ClaimsPrincipal user, ArticleStore store, CancellationToken ct) =>
            store.Write(input, Actor(user), Author(user), Publisher(user), ct))
            .WithMetadata(new RequestSizeLimitAttribute(524288));
    }
}

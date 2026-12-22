using System.Security.Claims;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal static class VideoEndpoints
{
    public static void MapVideos(this WebApplication app)
    {
        var group = app.MapGroup("/v1/media/video").WithTags("Video");
        group.AddEndpointFilter(async (context, next) =>
        {
            var response = context.HttpContext.Response;
            response.Headers.CacheControl = "private, no-store";
            response.Headers.XContentTypeOptions = "nosniff";
            if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Postgres")))
                return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException) { return Results.BadRequest(); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
            { return Results.Conflict(); }
        });
        group.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Read(user, id, ct));
        group.MapGet("/{id:guid}/files/{file}", async (Guid id, string file, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
        {
            var bytes = await store.Content(user, id, file, ct);
            var mime = Path.GetExtension(file) switch
            {
                ".ts" => "video/mp2t",
                ".jpg" => "image/jpeg",
                ".vtt" => "text/vtt",
                _ => "application/vnd.apple.mpegurl"
            };
            return Results.File(bytes, mime, enableRangeProcessing: true);
        });
        var member = group.MapGroup("").RequireAuthorization();
        member.MapPost("/", (OwnedVideo input, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Create(user, input, ct)).WithMetadata(new RequestSizeLimitAttribute(1048576));
        member.MapGet("/{id:guid}/upload", (Guid id, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Inspect(user, id, ct));
        member.MapPost("/{id:guid}/upload", (Guid id, VideoChunk chunk, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Append(user, id, chunk, ct)).WithMetadata(new RequestSizeLimitAttribute(750000));
        member.MapPost("/{id:guid}/retry", (Guid id, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Retry(user, id, ct));
        member.MapGet("/{id:guid}/progress", (Guid id, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Progress(user, id, null, ct));
        member.MapPost("/{id:guid}/progress", (Guid id, WatchState input, ClaimsPrincipal user, VideoStore store, CancellationToken ct) =>
            store.Progress(user, id, input, ct)).WithMetadata(new RequestSizeLimitAttribute(524288));
    }
}

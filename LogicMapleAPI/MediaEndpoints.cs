using System.Security.Claims;
using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Api;

internal static class MediaEndpoints
{
    private static readonly SemaphoreSlim UploadSlots = new(4);

    public static void AddMedia(this IServiceCollection services, string? connection)
    {
        services.AddDbContext<MediaDb>(o => { if (connection != null) MediaDb.Configure(o, connection); });
        services.AddScoped<IAssetReferences>(sp => sp.GetRequiredService<MediaDb>());
        services.AddScoped<AssetLibrary>();
        services.AddSingleton<IMalwareScanner, ClamScanner>();
        services.AddSingleton<ISignedAccess, SignedAccess>();
    }

    public static void MapMedia(this WebApplication app)
    {
        var media = app.MapGroup("/v1/media");
        media.AddEndpointFilter(async (context, next) =>
        {
            var response = context.HttpContext.Response;
            response.Headers.CacheControl = "private, no-store";
            response.Headers.XContentTypeOptions = "nosniff";
            response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            try { return await next(context); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or BadHttpRequestException)
            { return Results.BadRequest(); }
        });
        media.MapGet("/", async (string kind, Guid? scope, string? query, int page, ClaimsPrincipal user,
            AssetLibrary library, CancellationToken ct) =>
            await library.Search(user, kind, scope, query, page, ct) is { } result
                ? Results.Ok(result) : Results.Forbid()).RequireAuthorization().Produces<AssetPage>();
        media.MapGet("/{id:guid}/link", async (Guid id, string variant, ClaimsPrincipal user, AssetLibrary library, CancellationToken ct) =>
            await library.Link(user, id, variant, ct) is { } link ? Results.Ok(link) : Results.NotFound()).Produces<SignedLink>();
        media.MapGet("/content", async ([FromHeader(Name = "X-Media-Link")] string token,
            ClaimsPrincipal user, AssetLibrary library, CancellationToken ct) =>
        {
            var result = await library.Download(user, token, ct);
            if (result == null) return Results.NotFound();
            var (bytes, name) = result.Value;
            return name == null ? Results.File(bytes, "image/jpeg") : Results.File(bytes, "application/octet-stream", name);
        });
        var write = media.MapGroup("").RequireAuthorization().RequireRateLimiting("account");
        write.MapPost("/upload", Upload).WithMetadata(new RequestSizeLimitAttribute(Library.Limit + 32768));
        write.MapPut("/{id:guid}", async (Guid id, Details input, ClaimsPrincipal user, AssetLibrary library, CancellationToken ct) =>
            Results.StatusCode(await library.Modify(user, id, "edit", input, ct)));
        write.MapPost("/{id:guid}/scan", async (Guid id, ClaimsPrincipal user, AssetLibrary library, CancellationToken ct) =>
            Results.StatusCode(await library.Modify(user, id, "scan", null, ct)));
        write.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal user, AssetLibrary library, CancellationToken ct) =>
            Results.StatusCode(await library.Modify(user, id, "delete", null, ct)));
    }

    private static async Task<IResult> Upload(HttpRequest request, ClaimsPrincipal user, AssetLibrary library, CancellationToken ct)
    {
        if (request.ContentLength is null or > Library.Limit + 32768) return Results.StatusCode(413);
        if (!request.HasFormContentType || !request.Headers.ContainsKey("X-CSRF")) return Results.BadRequest();
        if (!await UploadSlots.WaitAsync(0, ct)) return Results.StatusCode(429);
        try
        {
            var form = await request.ReadFormAsync(ct);
            if (form.Files.Count != 1 || form["metadata"].ToString().Length > 4096) return Results.BadRequest();
            var file = form.Files[0];
            if (file.Length > Library.Limit) return Results.StatusCode(413);
            var details = JsonSerializer.Deserialize<Details>(form["metadata"].ToString(), JsonSerializerOptions.Web);
            if (details == null) return Results.BadRequest();
            var kind = form["kind"].ToString();
            Guid? scope = Guid.TryParse(form["scope"], out var id) ? id : null;
            var bytes = new byte[file.Length];
            await using var stream = file.OpenReadStream();
            await stream.ReadExactlyAsync(bytes, ct);
            return Results.StatusCode(await library.Upload(user, kind, scope, file.FileName,
                file.ContentType, details, bytes, ct));
        }
        finally { UploadSlots.Release(); }
    }
}

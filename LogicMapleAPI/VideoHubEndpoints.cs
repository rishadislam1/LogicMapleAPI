using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace LogicMaple.Api;

internal static class VideoHubEndpoints
{
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void MapVideoHub(this RouteGroupBuilder publishing)
    {
        var hub = publishing.MapGroup("/videos");
        hub.MapGet("/", (HubStore store, CancellationToken ct) => store.Browse(ct));
        hub.MapGet("/{id:guid}/{kind}", async (Guid id, string kind, HubStore store, PublicPlayback media,
            HttpContext context, CancellationToken ct) =>
        {
            var video = (await store.Browse(ct)).Videos.SingleOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException();
            var poster = kind == "poster";
            var asset = poster ? video.Poster : kind == "play" && video.Asset.HasValue ? video.Asset.Value : throw new KeyNotFoundException();
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(await media.Read(asset, poster, ct), poster ? "image/jpeg" : "video/mp4", enableRangeProcessing: true);
        });
        var me = hub.MapGroup("/me").RequireAuthorization();
        me.MapGet("/", (ClaimsPrincipal user, HubStore store, CancellationToken ct) => store.Personal(Member(user), ct));
        me.MapPost("/", (HubAction input, ClaimsPrincipal user, HubStore store, CancellationToken ct) =>
            store.Change(Member(user), input, ct));
        me.MapPost("/reports", (ReportVideo input, ClaimsPrincipal user, HubStore store, CancellationToken ct) =>
            store.Report(Member(user), input, ct));
        var cms = hub.MapGroup("/cms").RequireAuthorization();
        cms.AddEndpointFilter(async (context, next) =>
            new[] { "editor", "owner", "administrator" }.Any(role => Access.HasRole(context.HttpContext.User, role))
                ? await next(context) : Results.Forbid());
        cms.MapGet("/", (HubStore store, CancellationToken ct) => store.Workspace(ct));
        cms.MapPost("/", async (HubEdition input, ClaimsPrincipal user, HubStore store, VideoStore media, CancellationToken ct) =>
        {
            ArgumentNullException.ThrowIfNull(input.Catalogue);
            input.Catalogue.Validate();
            var ids = input.Catalogue.Videos.Where(v => v.Stream.HasValue && !v.Broken && v.Rights && v.Visible)
                .Select(v => v.Stream!.Value).Distinct().ToArray();
            await media.RequirePublicStreams(ids, ct);
            return await store.Publish(Member(user), input, ct);
        }).WithMetadata(new RequestSizeLimitAttribute(2097152));
    }
}

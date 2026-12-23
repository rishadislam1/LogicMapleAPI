using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class AcademyMedia(MediaDb db, TimeProvider clock, ICourseRights purchases)
{
    public async Task<(Guid Id, string Label, string Kind)[]> Choices(Guid product, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var assets = await db.Assets.Where(a => a.Scope == product && a.Kind == Library.Paid && a.State == "ready" &&
            (a.Metadata.Expires == null || a.Metadata.Expires > now)).Select(a => new { a.Id, a.Name }).ToArrayAsync(ct);
        var videos = await db.Set<VideoRow>().Where(v => v.State == "ready" && (v.Product == product || v.Product == null))
            .Select(v => new { v.Id, v.Metadata, v.Product }).ToArrayAsync(ct);
        return videos.Select(v => (v.Id, JsonSerializer.Deserialize<OwnedVideo>(v.Metadata)!.Title, v.Product == null ? "preview" : "lesson"))
            .Concat(assets.Select(a => (a.Id, a.Name, "resource"))).ToArray();
    }

    public async Task<Guid[]> OwnedCourses(Guid member, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var original = await db.Entitlements.Where(e => e.Member == member && e.Kind == Library.Paid && e.Until > now)
            .Select(e => e.Product).ToArrayAsync(ct);
        return original.Union(await purchases.List(member, ct)).ToArray();
    }

    public async Task<bool> HasAccess(Guid member, Guid product, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await purchases.Allows(member, product, ct) || await db.Entitlements.AnyAsync(e => e.Member == member && e.Product == product && e.Kind == Library.Paid && e.Until > now, ct);
    }
}

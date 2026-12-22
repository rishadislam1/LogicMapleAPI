using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class PublicPlayback(MediaDb db, TimeProvider clock)
{
    public async Task<byte[]> Read(Guid id, bool poster, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var query = db.Assets.Where(x => x.Id == id && x.Kind == Library.Public && x.State == "ready" &&
            (x.Metadata.Expires == null || x.Metadata.Expires > now));
        query = poster ? query.Where(x => x.Type.StartsWith("image/")) : query.Where(x => x.Type == "video/mp4");
        var variant = poster ? "preview" : "original";
        return await query.SelectMany(x => x.Objects).Where(x => x.Variant == variant)
            .Select(x => x.Content).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
    }
}

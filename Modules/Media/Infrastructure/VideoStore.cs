using System.Security.Claims;
using System.Text.Json;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class VideoStore(MediaDb db, AssetLibrary assets, TimeProvider clock)
{
    static Guid Member(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    static VideoStatus Status(VideoRow row) => new(row.Id, row.Offset, row.Size, row.State, row.Attempts);
    async Task Check(ClaimsPrincipal user, Guid? product, bool manage, CancellationToken ct)
    {
        if (!await assets.Allows(user, product == null ? Library.Public : Library.Paid, product, null, manage, ct))
            throw new UnauthorizedAccessException();
    }
    async Task<VideoRow> Get(ClaimsPrincipal user, Guid id, bool manage, CancellationToken ct)
    {
        var row = await db.Set<VideoRow>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        if (manage && row.Owner != Member(user)) throw new UnauthorizedAccessException();
        if (!manage && row.State != "ready") throw new KeyNotFoundException();
        await Check(user, row.Product, manage, ct);
        return row;
    }
    public async Task<VideoStatus> Create(ClaimsPrincipal user, OwnedVideo input, CancellationToken ct)
    {
        await Check(user, input.Product, true, ct);
        input.Validate();
        var row = new VideoRow
        {
            Id = Guid.NewGuid(),
            Owner = Member(user),
            Product = input.Product,
            Size = input.Size,
            Metadata = JsonSerializer.Serialize(input),
            Changed = clock.GetUtcNow()
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return Status(row);
    }
    public async Task<VideoStatus> Inspect(ClaimsPrincipal user, Guid id, CancellationToken ct) =>
        Status(await Get(user, id, true, ct));

    public async Task<VideoStatus> Append(ClaimsPrincipal user, Guid id, VideoChunk part, CancellationToken ct)
    {
        var row = await Get(user, id, true, ct);
        if (row.State != "uploading" || row.Offset != part.Offset) throw new DbUpdateConcurrencyException();
        if (part.Bytes == null || part.Bytes.Length != Math.Min(524288, row.Size - row.Offset) ||
            (part.Offset == 0 && !part.Bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8))) throw new ArgumentException();
        db.Add(new VideoPart(id, $"raw-{row.Offset:D9}", part.Bytes));
        row.Offset += part.Bytes.Length;
        row.Changed = clock.GetUtcNow();
        if (row.Offset == row.Size) row.State = "queued";
        await db.SaveChangesAsync(ct);
        return Status(row);
    }
    public async Task<VideoStatus> Retry(ClaimsPrincipal user, Guid id, CancellationToken ct)
    {
        var row = await Get(user, id, true, ct);
        if (row.State != "failed" || row.Attempts >= 3) throw new ArgumentException();
        row.State = "queued";
        row.Changed = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Status(row);
    }
    public async Task RequirePublicStreams(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return;
        var count = await db.Set<VideoRow>().CountAsync(x => ids.Contains(x.Id) && x.State == "ready" && x.Product == null, ct);
        if (count != ids.Length) throw new ArgumentException("Choose ready public videos.");
    }

    public async Task<OwnedVideo> Read(ClaimsPrincipal user, Guid id, CancellationToken ct) =>
        JsonSerializer.Deserialize<OwnedVideo>((await Get(user, id, false, ct)).Metadata)!;

    public async Task<byte[]> Content(ClaimsPrincipal user, Guid id, string file, CancellationToken ct)
    {
        await Get(user, id, false, ct);
        if (!VideoEncoder.Allowed(file)) throw new KeyNotFoundException();
        return await db.Set<VideoPart>().Where(x => x.Video == id && x.Name == file)
            .Select(x => x.Bytes).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
    }
    public async Task<WatchState> Progress(ClaimsPrincipal user, Guid id, WatchState? input, CancellationToken ct)
    {
        await Get(user, id, false, ct);
        var owner = Member(user);
        var row = await db.Set<WatchRow>().SingleOrDefaultAsync(x => x.Member == owner && x.Video == id, ct);
        if (input == null) return row == null ? new(0, 0, []) : JsonSerializer.Deserialize<WatchState>(row.Payload)!;
        if (input.Revision != (row?.Revision ?? 0)) throw new DbUpdateConcurrencyException();
        if (!double.IsFinite(input.Seconds) || input.Seconds is < 0 or > 600 || input.Notes is not { Length: <= 100 } ||
            input.Notes.Any(x => x == null || x.Second is < 0 or > 600 || string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > 1000))
            throw new ArgumentException();
        var state = input with { Revision = input.Revision + 1 };
        var next = new WatchRow(owner, id, state.Revision, JsonSerializer.Serialize(state));
        if (row == null) db.Add(next);
        else db.Entry(row).CurrentValues.SetValues(next);
        await db.SaveChangesAsync(ct);
        return state;
    }
}

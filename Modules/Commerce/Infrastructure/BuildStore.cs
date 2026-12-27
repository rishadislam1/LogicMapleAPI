using System.IO.Compression;
using System.Security.Cryptography;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

internal sealed record BuildRow(Guid Id, Guid Tool, string Version, string Guide, string FileName, int Size, string Sha256,
    byte[] Content, string State, Guid Uploader, DateTimeOffset Created, DateTimeOffset? Released, string Reason);
internal sealed record BuildAudit(Guid Id, Guid Build, Guid Actor, string Action, string Detail, DateTimeOffset Created);
internal sealed record DownloadRow(Guid Id, Guid Build, Guid Licence, Guid Member, DateTimeOffset At);

public sealed class BuildStore(CommerceDb db, IBuildScanner scanner, TimeProvider clock)
{
    void Audit(Guid build, Guid actor, string action, string detail = "") =>
        db.Add(new BuildAudit(Guid.NewGuid(), build, actor, action, detail, clock.GetUtcNow()));

    // The package bytes are never loaded for listings.
    IQueryable<BuildView> Views(IQueryable<BuildRow> rows) => rows.AsNoTracking().Select(x => new BuildView(x.Id, x.Tool,
        x.Version, db.Set<ToolRow>().Where(t => t.Id == x.Tool && t.Release == x.Version).Select(t => t.Changes).FirstOrDefault() ?? "",
        x.Guide, x.FileName, x.Size, x.Sha256, x.State, x.Reason, x.Created, x.Released));

    public Task<BuildView[]> List(Guid tool, CancellationToken ct) =>
        Views(db.Set<BuildRow>().Where(x => x.Tool == tool).OrderByDescending(x => x.Created).Take(50)).ToArrayAsync(ct);

    async Task<BuildView> One(Guid id, CancellationToken ct) => await Views(db.Set<BuildRow>().Where(x => x.Id == id)).SingleAsync(ct);

    public async Task<Guid> ToolOf(Guid build, CancellationToken ct) =>
        await db.Set<BuildRow>().Where(x => x.Id == build).Select(x => (Guid?)x.Tool).SingleOrDefaultAsync(ct)
        ?? throw new KeyNotFoundException();

    static void Inspect(byte[] content)
    {
        if (content.Length is < 22 or > BuildPolicy.MaximumBytes) throw new ArgumentException("Upload a ZIP package up to 20 MB.");
        try
        {
            using var zip = new ZipArchive(new MemoryStream(content, false), ZipArchiveMode.Read);
            if (zip.Entries.Count is 0 or > 1000 || zip.Entries.Any(e => e.FullName.StartsWith('/') || e.FullName.Contains('\\') ||
                e.FullName.Contains(':') || e.FullName.Split('/').Contains("..")))
                throw new ArgumentException("The package has no files or unsafe paths.");
        }
        catch (InvalidDataException) { throw new ArgumentException("Upload a ZIP package up to 20 MB."); }
    }

    public async Task<BuildView> Upload(Guid actor, Guid tool, string version, string guide, byte[] content, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(guide) || guide.Length > 4000 || guide.Contains('\0'))
            throw new ArgumentException("Write an installation guide of up to 4,000 characters.");
        var slug = await db.Set<ToolRow>().Where(x => x.Id == tool && x.Release == version).Select(x => x.Slug).FirstOrDefaultAsync(ct)
            ?? throw new ArgumentException("Publish this version of the product first.");
        Inspect(content);
        var row = new BuildRow(Guid.NewGuid(), tool, version, guide.Trim(), $"{slug}-{version}.zip", content.Length,
            Convert.ToHexStringLower(SHA256.HashData(content)), content, BuildPolicy.Quarantined, actor, clock.GetUtcNow(), null, "");
        db.Add(row);
        Audit(row.Id, actor, "upload", row.Sha256);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return await Scan(actor, row.Id, ct);
    }

    async Task<BuildView> Scan(Guid actor, Guid id, CancellationToken ct)
    {
        var content = await db.Set<BuildRow>().Where(x => x.Id == id && x.State == BuildPolicy.Quarantined)
            .Select(x => x.Content).SingleOrDefaultAsync(ct) ?? throw new ArgumentException("Only a quarantined build can be scanned.");
        string state, reason = "";
        try { state = await scanner.Clean(content, ct) ? BuildPolicy.Clean : BuildPolicy.Rejected; }
        // Without a verdict the file stays in quarantine and can be scanned again.
        catch (IOException) { (state, reason) = (BuildPolicy.Quarantined, "Scanner unavailable"); }
        catch (System.Net.Sockets.SocketException) { (state, reason) = (BuildPolicy.Quarantined, "Scanner unavailable"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { (state, reason) = (BuildPolicy.Quarantined, "Scanner timed out"); }
        if (state == BuildPolicy.Rejected) reason = "Rejected by the safety scan";
        await db.Set<BuildRow>().Where(x => x.Id == id && x.State == BuildPolicy.Quarantined)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.Reason, reason), ct);
        Audit(id, actor, "scan", state);
        await db.SaveChangesAsync(ct);
        return await One(id, ct);
    }

    public async Task<BuildView> Act(Guid actor, Guid id, BuildAction input, CancellationToken ct)
    {
        if (input.Action == "scan") return await Scan(actor, id, ct);
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 300 || input.Reason.Contains('\0'))
            throw new ArgumentException("Give a reason of up to 300 characters.");
        var row = await db.Set<BuildRow>().Where(x => x.Id == id).Select(x => new { x.State, x.Uploader, x.Released }).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException();
        var state = BuildPolicy.Next(row.State, input.Action, row.Uploader != actor);
        var released = state == BuildPolicy.Released ? row.Released ?? clock.GetUtcNow() : row.Released;
        var changed = await db.Set<BuildRow>().Where(x => x.Id == id && x.State == row.State).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.State, state).SetProperty(x => x.Reason, input.Reason).SetProperty(x => x.Released, released), ct);
        if (changed != 1) throw new CheckoutConflict();
        Audit(id, actor, input.Action, input.Reason);
        await db.SaveChangesAsync(ct);
        return await One(id, ct);
    }

    async Task<(DateTimeOffset Purchased, int SupportMonths)> Coverage(LicenceRow licence, CancellationToken ct)
    {
        var purchased = await db.Set<LicenceAudit>().Where(x => x.Licence == licence.Id && x.Action == "purchase")
            .Select(x => x.Created).SingleAsync(ct);
        var product = await db.Set<ToolRow>().AsNoTracking().SingleAsync(x => x.Id == licence.Tool && x.Revision == licence.Edition, ct);
        return (purchased, product.Read().SupportMonths);
    }

    public async Task<LibraryItem[]> Library(Guid member, CancellationToken ct)
    {
        var licences = await db.Set<LicenceRow>().AsNoTracking().Where(x => x.Member == member).OrderBy(x => x.Id).Take(50).ToListAsync(ct);
        var items = new List<LibraryItem>();
        foreach (var licence in licences)
        {
            var (purchased, months) = await Coverage(licence, ct);
            var product = await db.Set<ToolRow>().AsNoTracking().SingleAsync(x => x.Id == licence.Tool && x.Revision == licence.Edition, ct);
            var usable = LicencePolicy.Usable(licence.Paid, licence.Hold);
            var builds = await Views(db.Set<BuildRow>().Where(x => x.Tool == licence.Tool && x.Released != null)
                .OrderByDescending(x => x.Released)).Take(20).ToListAsync(ct);
            var devices = await db.Set<ActivationRow>().CountAsync(x => x.Licence == licence.Id && x.Released == null, ct);
            items.Add(new(licence.Id, licence.Tool, product.Title, product.Slug, usable,
                licence.Hold != LicencePolicy.Open ? licence.Hold : licence.Paid ? "active" : "payment-withdrawn",
                purchased, purchased.AddMonths(months), licence.Seats, devices, builds.Select(b => new LibraryBuild(b.Id, b.Version,
                    b.Changes, b.Guide, b.FileName, b.Size, b.Sha256, b.Released!.Value,
                    usable && b.State == BuildPolicy.Released && BuildPolicy.Covers(purchased, months, b.Released!.Value),
                    b.State == BuildPolicy.Withdrawn)).ToArray()));
        }
        return items.ToArray();
    }

    // Checked again when the file is fetched, so a link stops working as soon as the licence or build does.
    async Task<LicenceRow> Entitled(Guid member, Guid build, Guid? only, CancellationToken ct)
    {
        var target = await db.Set<BuildRow>().Where(x => x.Id == build && x.State == BuildPolicy.Released)
            .Select(x => new { x.Tool, x.Released }).SingleOrDefaultAsync(ct) ?? throw new DownloadDenied();
        var licences = await db.Set<LicenceRow>().AsNoTracking()
            .Where(x => x.Member == member && x.Tool == target.Tool && (only == null || x.Id == only)).ToListAsync(ct);
        foreach (var licence in licences.Where(x => LicencePolicy.Usable(x.Paid, x.Hold)))
        {
            var (purchased, months) = await Coverage(licence, ct);
            if (BuildPolicy.Covers(purchased, months, target.Released!.Value)) return licence;
        }
        throw new DownloadDenied();
    }

    public async Task Authorize(Guid member, Guid licence, Guid build, CancellationToken ct) => await Entitled(member, build, licence, ct);

    public async Task<DownloadFile> Open(Guid member, Guid build, CancellationToken ct)
    {
        var licence = await Entitled(member, build, null, ct);
        var file = await db.Set<BuildRow>().Where(x => x.Id == build)
            .Select(x => new DownloadFile(x.FileName, x.Sha256, x.Content)).SingleAsync(ct);
        if (Convert.ToHexStringLower(SHA256.HashData(file.Content)) != file.Sha256)
            throw new InvalidDataException("A stored package does not match its checksum.");
        db.Add(new DownloadRow(Guid.NewGuid(), build, licence.Id, member, clock.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return file;
    }

    /// <summary>Members who can download this release now. Notifying them installs nothing.</summary>
    public async Task<UpdateTargets> Targets(Guid actor, Guid build, CancellationToken ct)
    {
        var release = await Views(db.Set<BuildRow>().Where(x => x.Id == build && x.State == BuildPolicy.Released)).SingleOrDefaultAsync(ct)
            ?? throw new ArgumentException("Only a released build can be announced.");
        var licences = await db.Set<LicenceRow>().AsNoTracking()
            .Where(x => x.Tool == release.Tool && x.Paid && x.Hold == LicencePolicy.Open).OrderBy(x => x.Id).Take(5000).ToListAsync(ct);
        var targets = new Dictionary<Guid, Guid>();
        foreach (var licence in licences)
        {
            var (purchased, months) = await Coverage(licence, ct);
            if (BuildPolicy.Covers(purchased, months, release.Released!.Value)) targets.TryAdd(licence.Member, licence.Id);
        }
        var title = await db.Set<ToolRow>().Where(x => x.Id == release.Tool && x.Release == release.Version).Select(x => x.Title).FirstAsync(ct);
        Audit(build, actor, "notify", targets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await db.SaveChangesAsync(ct);
        return new(build, $"{title} {release.Version}", targets.Select(x => new UpdateTarget(x.Key, x.Value)).ToArray());
    }
}

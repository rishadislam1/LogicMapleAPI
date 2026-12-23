using System.Net.Sockets;
using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class AssetLibrary(MediaDb db, IScopedAccess scopes, IMalwareScanner scanner, ISignedAccess links, TimeProvider clock, ICourseRights purchases)
{
    private static readonly SemaphoreSlim ScanSlots = new(2);
    private DateTimeOffset Now => clock.GetUtcNow();
    public async Task<(Guid Id, string Name)[]> AvailableDocuments(Guid owner, CancellationToken ct)
    {
        var now = Now;
        var files = await db.Assets.AsNoTracking().Where(x => x.Owner == owner && x.Kind == Library.Document &&
            x.State == "ready" && (x.Metadata.Expires == null || x.Metadata.Expires > now))
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        return files.Select(x => (x.Id, x.Name)).ToArray();
    }
    private static Guid? Member(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    public async Task<bool> Allows(ClaimsPrincipal user, string kind, Guid? scope, Guid? owner, bool manage, CancellationToken ct)
    {
        if (Library.Scoped(kind) != scope.HasValue || scope == Guid.Empty) return false;
        var member = Member(user);
        if (kind == Library.Public) return !manage || new[] { "editor", "administrator", "owner" }.Any(r => Access.HasRole(user, r));
        if (member == null) return false;
        if (kind == Library.Document) return member == owner;
        if (kind == Library.Client)
        {
            var project = new Scope(ScopeKind.Project, scope!.Value);
            if (await scopes.AllowsAsync(user, project, "project-manager", ct)) return true;
            return (!manage || member == owner) && (await scopes.AllowsAsync(user, project, "client", ct)
                || await scopes.AllowsAsync(user, project, "developer", ct));
        }
        if (kind is not (Library.Paid or Library.Release)) return false;
        if (await scopes.AllowsAsync(user, new(ScopeKind.Product, scope!.Value), "product-manager", ct)) return true;
        if (!manage && kind == Library.Paid && await purchases.Allows(member.Value, scope!.Value, ct)) return true;
        return !manage && await db.Entitlements.AnyAsync(e => e.Member == member && e.Product == scope &&
            e.Kind == kind && e.Until > Now, ct);
    }

    private static Item View(Asset a, bool manage) =>
        new(a.Id, a.Name, a.Kind, a.Type, a.State, a.Metadata, a.Uses.Count > 0, manage, a.Created);

    public async Task<AssetPage?> Search(ClaimsPrincipal user, string kind, Guid? scope, string? query, int page, CancellationToken ct)
    {
        var member = Member(user);
        if (kind == Library.Public && !Access.Staff.Any(role => Access.HasRole(user, role))) return null;
        var upload = await Allows(user, kind, scope, member, true, ct);
        if (page is < 0 or > 100000 || query?.Length > 120 ||
            !upload && !await Allows(user, kind, scope, member, false, ct)) return null;
        var list = db.Assets.AsNoTracking().Where(a => a.Kind == kind && a.Scope == scope);
        if (kind == Library.Document) list = list.Where(a => a.Owner == member);
        if (!upload) list = list.Where(a => a.State == "ready" && (a.Metadata.Expires == null || a.Metadata.Expires > Now));
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLowerInvariant();
            list = list.Where(a => a.Name.ToLower().Contains(term) ||
                a.Metadata.Folder.ToLower().Contains(term) || a.Metadata.Tags.ToLower().Contains(term));
        }
        var assets = await list.Include(a => a.Uses).OrderByDescending(a => a.Created).ThenBy(a => a.Id)
            .Skip(20 * page).Take(21).ToListAsync(ct);
        var items = new List<Item>();
        var projectManager = kind == Library.Client && await scopes.AllowsAsync(user,
            new(ScopeKind.Project, scope!.Value), "project-manager", ct);
        foreach (var asset in assets.Take(20))
        {
            var manage = upload && (kind != Library.Client || projectManager || asset.Owner == member);
            if (manage || asset.State == "ready" && !(asset.Metadata.Expires <= Now)) items.Add(View(asset, manage));
        }
        return new(items.ToArray(), assets.Count > 20, upload);
    }

    private bool Valid(Details details, string kind, string type) => Library.Valid(details, Now) &&
        (kind != Library.Public || !string.IsNullOrWhiteSpace(details.Credit) &&
            (!type.StartsWith("image/") || !string.IsNullOrWhiteSpace(details.Alt)));

    public async Task<int> Upload(ClaimsPrincipal user, string kind, Guid? scope, string name, string type,
        Details metadata, byte[] content, CancellationToken ct)
    {
        var member = Member(user);
        if (member == null || !await Allows(user, kind, scope, member, true, ct)) return 403;
        if (!Valid(metadata, kind, type) || !Library.Matches(name, type, content, kind)) return 400;
        var asset = new Asset
        {
            Id = Guid.NewGuid(),
            Owner = member.Value,
            Scope = scope,
            Kind = kind,
            Name = name,
            Type = type,
            Metadata = metadata,
            Created = Now
        };
        asset.Objects.Add(new(asset.Id, "original", content));
        db.Assets.Add(asset);
        await db.SaveChangesAsync(ct);
        return await Scan(asset, content, ct);
    }

    private async Task<int> Scan(Asset asset, byte[] bytes, CancellationToken ct)
    {
        if (!await ScanSlots.WaitAsync(0, ct)) return 202;
        try
        {
            try
            {
                if (!await scanner.CleanAsync(bytes, ct)) asset.State = "rejected";
                else
                {
                    if (asset.Kind == Library.Release)
                    {
                        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
                        if (archive.Entries.Count is 0 or > 2048 ||
                            archive.Entries.Any(e => e.IsEncrypted || e.Length > 64 * 1024 * 1024 ||
                                e.FullName.StartsWith('/') || e.FullName.Contains('\\') || e.FullName.Contains(':') ||
                                e.FullName.Split('/').Contains("..")) ||
                            archive.Entries.Sum(e => e.Length) > 64 * 1024 * 1024)
                            throw new InvalidDataException();
                    }
                    if (asset.Type.StartsWith("image/")) asset.Objects.AddRange(Pictures.Render(asset, bytes));
                    asset.State = "ready";
                }
            }
            catch (InvalidDataException) { asset.State = "rejected"; }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or SocketException or OperationCanceledException)
            {
                return 202;
            }
            await db.SaveChangesAsync(ct);
            return asset.State == "ready" ? 201 : 422;
        }
        finally { ScanSlots.Release(); }
    }

    public async Task<int> Modify(ClaimsPrincipal user, Guid id, string action, Details? details, CancellationToken ct)
    {
        var asset = await db.Assets.Include(a => a.Uses).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (asset == null || !await Allows(user, asset.Kind, asset.Scope, asset.Owner, true, ct)) return 404;
        if (action == "scan" && asset.State == "quarantine")
            return await Scan(asset, await db.Objects.Where(o => o.AssetId == id && o.Variant == "original").Select(o => o.Content).SingleAsync(ct), ct);
        if (action == "edit" && details != null && Valid(details, asset.Kind, asset.Type)) asset.Metadata = details;
        else if (action == "delete")
        {
            if (asset.Uses.Count != 0) return 409;
            db.Assets.Remove(asset);
        }
        else return 400;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23503" }) { return 409; }
        return 204;
    }

    private async Task<Asset?> Read(ClaimsPrincipal user, Guid id, string variant, CancellationToken ct)
    {
        if (variant is not ("original" or "thumb" or "preview")) return null;
        var a = await db.Assets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (a == null || a.State != "ready" || a.Metadata.Expires <= Now ||
            variant != "original" && !a.Type.StartsWith("image/")) return null;
        return await Allows(user, a.Kind, a.Scope, a.Owner, false, ct) ? a : null;
    }

    public async Task<SignedLink?> Link(ClaimsPrincipal user, Guid id, string variant, CancellationToken ct)
    {
        var asset = await Read(user, id, variant, ct);
        if (asset == null) return null;
        return links.Issue(new(id, asset.Kind == Library.Public ? null : Member(user), variant, Now.AddMinutes(2)));
    }

    public async Task<(byte[] Bytes, string? Name)?> Download(ClaimsPrincipal user, string token, CancellationToken ct)
    {
        var ticket = links.Read(token);
        if (ticket == null || ticket.Subject != null && ticket.Subject != Member(user)) return null;
        var asset = await Read(user, ticket.Asset, ticket.Variant, ct);
        if (asset == null) return null;
        var data = await db.Objects.Where(b => b.AssetId == asset.Id && b.Variant == ticket.Variant)
            .Select(b => b.Content).SingleOrDefaultAsync(ct);
        if (data == null) return null;
        return (data, ticket.Variant == "original" ? asset.Name : null);
    }

    public Task<int> Cleanup(CancellationToken ct)
    {
        var cutoff = Now.AddDays(-7);
        return db.Assets.Where(a => (a.State != "ready" && a.Created < cutoff || a.DetachedAt < cutoff) && !a.Uses.Any())
            .ExecuteDeleteAsync(ct);
    }
}

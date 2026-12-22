using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Media.Infrastructure;

public sealed class Asset
{
    public Guid Id { get; init; }
    public Guid Owner { get; init; }
    public Guid? Scope { get; init; }
    public required string Kind { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public required Details Metadata { get; set; }
    public string State { get; set; } = "quarantine";
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset? DetachedAt { get; set; }
    public uint Version { get; set; }
    public List<Usage> Uses { get; } = [];
    public List<Blob> Objects { get; } = [];
}

public sealed record Blob(Guid AssetId, string Variant, byte[] Content);
public sealed record Usage(Guid AssetId, Guid Resource);
public sealed record Entitlement(Guid Member, Guid Product, string Kind, DateTimeOffset Until);

public sealed class MediaDb(DbContextOptions<MediaDb> options) : DbContext(options), IAssetReferences
{
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<Blob> Objects => Set<Blob>();
    public DbSet<Usage> Uses => Set<Usage>();
    public DbSet<Entitlement> Entitlements => Set<Entitlement>();

    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "media"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("media");
        var video = model.Entity<VideoRow>();
        video.ToTable("videos", t => t.HasCheckConstraint("ck_video_bytes", "\"Offset\" BETWEEN 0 AND \"Size\" AND \"Size\" BETWEEN 12 AND 67108864"));
        video.HasKey(x => x.Id);
        video.Property(x => x.Version).IsRowVersion();
        video.HasIndex(x => new { x.State, x.Changed });
        model.Entity<VideoPart>().HasKey(x => new { x.Video, x.Name });
        model.Entity<VideoPart>().HasOne<VideoRow>().WithMany().HasForeignKey(x => x.Video);
        model.Entity<WatchRow>().HasKey(x => new { x.Member, x.Video });
        model.Entity<WatchRow>().HasOne<VideoRow>().WithMany().HasForeignKey(x => x.Video);
        model.Entity<WatchRow>().Property(x => x.Revision).IsConcurrencyToken();
        var asset = model.Entity<Asset>();
        asset.Property(a => a.Version).IsRowVersion();
        asset.OwnsOne(a => a.Metadata, d => d.HasIndex(m => m.Folder));
        asset.HasIndex(a => new { a.Kind, a.Scope, a.Owner, a.Created });
        asset.HasIndex(a => new { a.State, a.Created });
        model.Entity<Blob>().HasKey(b => new { b.AssetId, b.Variant });
        model.Entity<Usage>().HasKey(u => new { u.AssetId, u.Resource });
        model.Entity<Entitlement>().HasKey(e => new { e.Member, e.Product, e.Kind });
        asset.HasMany(a => a.Uses).WithOne().HasForeignKey(u => u.AssetId).OnDelete(DeleteBehavior.Restrict);
        asset.HasMany(a => a.Objects).WithOne().HasForeignKey(b => b.AssetId).OnDelete(DeleteBehavior.Cascade);
    }

    public async Task AttachAsync(Guid asset, Guid resource, CancellationToken ct)
    {
        var item = await Assets.SingleAsync(a => a.Id == asset && a.State == "ready", ct);
        item.DetachedAt = null;
        Uses.Add(new(asset, resource));
        await SaveChangesAsync(ct);
    }

    public async Task DetachAsync(Guid asset, Guid resource, CancellationToken ct)
    {
        await using var tx = await Database.BeginTransactionAsync(ct);
        if (await Uses.Where(u => u.AssetId == asset && u.Resource == resource).ExecuteDeleteAsync(ct) > 0)
            await Assets.Where(a => a.Id == asset && !a.Uses.Any())
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.DetachedAt, DateTimeOffset.UtcNow), ct);
        await tx.CommitAsync(ct);
    }
}

public sealed class MediaFactory : IDesignTimeDbContextFactory<MediaDb>
{
    public MediaDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MediaDb>();
        MediaDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new MediaDb(options.Options);
    }
}

internal sealed class VideoRow
{
    public Guid Id { get; init; }
    public Guid Owner { get; init; }
    public Guid? Product { get; init; }
    public required string Metadata { get; init; }
    public int Size { get; init; }
    public int Offset { get; set; }
    public string State { get; set; } = "uploading";
    public int Attempts { get; set; }
    public DateTimeOffset Changed { get; set; }
    public uint Version { get; set; }
}
internal sealed record VideoPart(Guid Video, string Name, byte[] Bytes);
internal sealed record WatchRow(Guid Member, Guid Video, int Revision, string Payload);

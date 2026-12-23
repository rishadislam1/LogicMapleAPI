using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LogicMaple.Modules.Commerce.Infrastructure;

internal sealed record QuoteRow(Guid Id, Guid Buyer, DateTimeOffset Expires, string Payload);
internal sealed record OrderRow(Guid Id, Guid Buyer, string Invoice, DateTimeOffset Created, string Currency,
    decimal Total, string? Coupon, string Payload);
internal sealed record CouponRow(string Code, int Percent, int Cap, int Used, DateTimeOffset Start,
    DateTimeOffset End, bool Active, int Revision, Guid Editor);
internal sealed record Redemption(string Code, Guid Buyer, Guid Order);

public sealed class CommerceDb(DbContextOptions<CommerceDb> options) : DbContext(options)
{
    public static void Configure(DbContextOptionsBuilder options, string connection) =>
        options.UseNpgsql(connection, pg => pg.MigrationsHistoryTable("__EFMigrationsHistory", "commerce"));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("commerce");
        var quotes = model.Entity<QuoteRow>();
        quotes.ToTable("quotes").HasKey(x => x.Id);
        quotes.HasIndex(x => x.Expires);
        quotes.Property(x => x.Payload).HasColumnType("jsonb");
        var orders = model.Entity<OrderRow>();
        orders.ToTable("orders", t => t.HasCheckConstraint("order_total", "\"Total\" >= 0")).HasKey(x => x.Id);
        orders.HasIndex(x => x.Invoice).IsUnique();
        orders.HasIndex(x => new { x.Buyer, x.Created });
        orders.HasIndex(x => x.Created);
        orders.Property(x => x.Total).HasPrecision(18, 2);
        orders.Property(x => x.Payload).HasColumnType("jsonb");
        var coupons = model.Entity<CouponRow>();
        coupons.ToTable("coupons", t => t.HasCheckConstraint("coupon_bounds",
            "\"Used\" >= 0 AND \"Cap\" >= \"Used\" AND \"Percent\" BETWEEN 1 AND 100 AND \"Start\" < \"End\""));
        coupons.HasKey(x => x.Code);
        coupons.Property(x => x.Revision).IsConcurrencyToken();
        coupons.Property(x => x.Used).IsConcurrencyToken();
        var uses = model.Entity<Redemption>();
        uses.ToTable("redemptions").HasKey(x => new { x.Code, x.Buyer });
        uses.HasOne<OrderRow>().WithMany().HasForeignKey(x => x.Order).OnDelete(DeleteBehavior.Restrict);
        uses.HasOne<CouponRow>().WithMany().HasForeignKey(x => x.Code).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class CommerceFactory : IDesignTimeDbContextFactory<CommerceDb>
{
    public CommerceDb CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CommerceDb>();
        CommerceDb.Configure(options, Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=logicmaple_design;Username=design");
        return new(options.Options);
    }
}

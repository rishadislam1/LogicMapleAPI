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
        var tools = model.Entity<ToolRow>();
        tools.ToTable("tool_revisions", t => t.HasCheckConstraint("tool_revision_bounds",
            "\"Revision\" > 0 AND \"PriceBdt\" >= 0 AND \"State\" IN ('draft','review','published','archived')"));
        tools.HasKey(x => new { x.Id, x.Revision });
        tools.HasIndex(x => new { x.Slug, x.Revision }).IsUnique();
        tools.HasIndex(x => new { x.Id, x.Release }).IsUnique();
        tools.HasIndex(x => new { x.State, x.Title });
        tools.Property(x => x.Payload).HasColumnType("jsonb");
        tools.Property(x => x.PriceBdt).HasPrecision(10, 2);
        var offers = model.Entity<OfferRow>();
        offers.ToTable("licence_offers", t => t.HasCheckConstraint("licence_offer_bounds", "\"Seats\" BETWEEN 1 AND 100 AND \"PriceBdt\" > 0"))
            .HasKey(x => x.Id);
        offers.HasIndex(x => x.Tool);
        offers.Property(x => x.PriceBdt).HasPrecision(10, 2);
        offers.Property(x => x.Revision).IsConcurrencyToken();
        var licences = model.Entity<LicenceRow>();
        licences.ToTable("licences").HasKey(x => x.Id);
        licences.HasIndex(x => new { x.Order, x.Line, x.Tool }).IsUnique();
        licences.HasIndex(x => new { x.Member, x.Tool });
        licences.HasOne<PaymentRow>().WithMany().HasForeignKey(x => x.Order).OnDelete(DeleteBehavior.Restrict);
        var activations = model.Entity<ActivationRow>();
        activations.ToTable("activations").HasKey(x => x.Id);
        activations.HasIndex(x => new { x.Licence, x.Device }).IsUnique().HasFilter("\"Released\" IS NULL");
        activations.HasIndex(x => x.TokenHash).IsUnique();
        activations.HasOne<LicenceRow>().WithMany().HasForeignKey(x => x.Licence).OnDelete(DeleteBehavior.Restrict);
        var codes = model.Entity<CodeRow>();
        codes.ToTable("activation_codes").HasKey(x => x.Hash);
        codes.HasOne<LicenceRow>().WithMany().HasForeignKey(x => x.Licence).OnDelete(DeleteBehavior.Restrict);
        var audit = model.Entity<LicenceAudit>();
        audit.ToTable("licence_audit").HasKey(x => x.Id);
        audit.HasIndex(x => new { x.Licence, x.Created });
        audit.HasOne<LicenceRow>().WithMany().HasForeignKey(x => x.Licence).OnDelete(DeleteBehavior.Restrict);
        var builds = model.Entity<BuildRow>();
        builds.ToTable("tool_builds", t => t.HasCheckConstraint("tool_build_state",
            "\"State\" IN ('quarantined','clean','released','withdrawn','rejected')")).HasKey(x => x.Id);
        builds.HasIndex(x => new { x.Tool, x.Version }).IsUnique().HasFilter("\"State\" <> 'rejected'");
        var buildAudit = model.Entity<BuildAudit>();
        buildAudit.ToTable("build_audit").HasKey(x => x.Id);
        buildAudit.HasIndex(x => new { x.Build, x.Created });
        buildAudit.HasOne<BuildRow>().WithMany().HasForeignKey(x => x.Build).OnDelete(DeleteBehavior.Restrict);
        var downloads = model.Entity<DownloadRow>();
        downloads.ToTable("downloads").HasKey(x => x.Id);
        downloads.HasIndex(x => new { x.Licence, x.At });
        downloads.HasOne<BuildRow>().WithMany().HasForeignKey(x => x.Build).OnDelete(DeleteBehavior.Restrict);
        var payments = model.Entity<PaymentRow>();
        payments.ToTable("payments").HasKey(p => p.Order);
        payments.HasIndex(p => p.Transaction).IsUnique();
        payments.HasIndex(p => p.Bank).IsUnique();
        payments.Property(p => p.Revision).IsConcurrencyToken();
        payments.HasOne<OrderRow>().WithOne().HasForeignKey<PaymentRow>(p => p.Order).OnDelete(DeleteBehavior.Restrict);
        var rights = model.Entity<RightRow>();
        rights.ToTable("rights").HasKey(r => new { r.Order, r.Line, r.Product });
        rights.HasIndex(r => new { r.Member, r.Product, r.Active });
        rights.HasOne<PaymentRow>().WithMany().HasForeignKey(r => r.Order).OnDelete(DeleteBehavior.Restrict);
        var events = model.Entity<PaymentEvent>();
        events.ToTable("payment_events").HasKey(e => e.Id);
        events.HasIndex(e => new { e.Order, e.Created });
        events.HasIndex(e => e.External).IsUnique();
        events.Property(e => e.Amount).HasPrecision(18, 2);
        var messages = model.Entity<ReceiptMessage>();
        messages.ToTable("receipt_outbox").HasKey(m => m.Id);
        messages.HasIndex(m => new { m.Sent, m.Due });
        var refunds = model.Entity<RefundRow>();
        refunds.ToTable("refunds", t => t.HasCheckConstraint("refund_positive", "\"Amount\" > 0")).HasKey(r => r.Id);
        refunds.Property(r => r.Amount).HasPrecision(18, 2);
        refunds.HasIndex(r => r.Reference).IsUnique();
        refunds.HasIndex(r => new { r.Order, r.State });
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

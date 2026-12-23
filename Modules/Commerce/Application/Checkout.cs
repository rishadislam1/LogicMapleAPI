using LogicMaple.Modules.Commerce.Domain;

namespace LogicMaple.Modules.Commerce.Application;

public sealed record RetailQuote(Guid Id, DateTimeOffset Expires, RetailTotals Totals);
public sealed record ConfirmOrder(Guid Quote, decimal Total, string Currency, InvoiceDetails Billing);
public sealed record OrderReceipt(Guid Id, string Invoice, DateTimeOffset Created, string Status, InvoiceDetails Billing, RetailTotals Totals);
public sealed record OrderSummary(Guid Id, string Invoice, DateTimeOffset Created, string Currency, decimal Total, string? Coupon, string Status, bool RefundRequested);
public sealed record CouponPlan(string Code, int Percent, int Cap, DateTimeOffset Start, DateTimeOffset End, bool Active, int Revision);
public sealed record CouponUsage(CouponPlan Plan, int Used);
public sealed record PriceEntry(Guid Id, string Title, int Edition, DateTimeOffset Release, RetailPrice[] Prices);
public sealed record RetailPolicy(decimal? TaxPercent);
public sealed class CheckoutConflict : Exception;
public interface IRetailSource
{
    Task<RetailProduct[]> Offers(CancellationToken ct);
    Task<HashSet<ProductRef>> Owned(Guid member, CancellationToken ct);
    Task<PriceEntry[]> History(Guid id, CancellationToken ct);
}

namespace LogicMaple.Modules.Commerce.Domain;

public enum RetailKind { Course = 1, Bundle = 2, ToolLicence = 3 }
public sealed record ProductRef(RetailKind Kind, Guid Id);
public sealed record ItemGrant(ProductRef Product, int Edition, string Right, int Seats = 0);
public sealed record RetailPrice(string Currency, decimal Amount);
public sealed record RetailProduct(ProductRef Product, string Title, int Edition, RetailPrice[] Prices, ItemGrant[] Grants,
    decimal? ListPrice = null);
public sealed record RetailLine(ProductRef Product, string Title, int Edition, decimal Price, decimal Discount,
    decimal Tax, decimal Total, ItemGrant[] Grants, decimal? ListPrice = null);
public sealed record RetailTotals(string Currency, string? Code, int CouponRevision, int DiscountPercent,
    decimal? TaxPercent, decimal Subtotal, decimal Discount, decimal Tax, decimal Total, RetailLine[] Lines);
public sealed record CartInput(ProductRef[] Products, string Currency, string? Code);
public sealed record InvoiceDetails(string Name, string Address, string Country, string? Company);

public static class Retail
{
    public static string? Code(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var code = value.Trim().ToUpperInvariant();
        if (code.Length > 32 || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            throw new ArgumentException("Invalid discount code.");
        return code;
    }

    public static void Validate(InvoiceDetails invoice)
    {
        if (invoice == null || string.IsNullOrWhiteSpace(invoice.Name) || invoice.Name.Length > 120 ||
            string.IsNullOrWhiteSpace(invoice.Address) || invoice.Address.Length > 350 ||
            invoice.Country is not { Length: 2 } || invoice.Country.Any(c => c is < 'A' or > 'Z') ||
            invoice.Company?.Length > 150)
            throw new ArgumentException("Check billing name, address and two-letter country code.");
    }

    public static RetailTotals Calculate(CartInput cart, RetailProduct[] offers, IReadOnlySet<ProductRef> owned,
        int revision, int percent, decimal? taxPercent)
    {
        if (cart.Products is not { Length: >= 1 and <= 30 } || cart.Currency is not { Length: 3 } ||
            cart.Products.Any(p => p == null || p.Id == Guid.Empty) || cart.Products.Distinct().Count() != cart.Products.Length)
            throw new ArgumentException("Choose one to thirty distinct products.");
        if (percent is < 0 or > 100 || taxPercent is < 0 or > 100)
            throw new ArgumentException("Invalid pricing configuration.");
        static decimal Round(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        var rights = new HashSet<ProductRef>();
        var lines = new List<RetailLine>();
        foreach (var key in cart.Products.OrderBy(p => p.Kind).ThenBy(p => p.Id))
        {
            var offer = offers.SingleOrDefault(o => o.Product == key) ?? throw new ArgumentException("Product unavailable.");
            var price = offer.Prices.SingleOrDefault(p => p.Currency == cart.Currency)?.Amount ??
                throw new ArgumentException("Choose a currency available for every product.");
            if (price <= 0 || price != Round(price) || offer.Grants.Length == 0)
                throw new ArgumentException("Invalid product terms.");
            if (owned.Contains(key) || offer.Grants.Any(g => owned.Contains(g.Product)))
                throw new ArgumentException("You already own this item or part of this bundle.");
            if (offer.Grants.Any(g => !rights.Add(g.Product)))
                throw new ArgumentException("Two items grant the same content. Remove one.");
            var discount = Round(price * percent / 100);
            var tax = Round((price - discount) * (taxPercent ?? 0) / 100);
            lines.Add(new(key, offer.Title, offer.Edition, price, discount, tax, price - discount + tax, [.. offer.Grants],
                offer.ListPrice > price ? offer.ListPrice : null));
        }
        return new(cart.Currency, Code(cart.Code), revision, percent, taxPercent, lines.Sum(l => l.Price),
            lines.Sum(l => l.Discount), lines.Sum(l => l.Tax), lines.Sum(l => l.Total), lines.ToArray());
    }
}

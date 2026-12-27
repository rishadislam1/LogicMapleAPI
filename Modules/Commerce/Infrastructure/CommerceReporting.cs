using System.Text.Json;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

/// <summary>Read-only figures from the order ledger. No buyer identity leaves this class.</summary>
public sealed class CommerceReporting(CommerceDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = new List<(string, string, string, decimal)>();
        // Money is dated by the verified event, not by when the order was placed.
        var events = await (from e in db.Set<PaymentEvent>().AsNoTracking()
                            join o in db.Set<OrderRow>().AsNoTracking() on e.Order equals o.Id
                            where e.Created >= @from && e.Created < to && (e.Kind == "paid" || e.Kind == "refund-refunded" || e.Kind == "lost")
                            select new { e.Kind, e.Amount, e.Order, o.Currency, o.Total, o.Payload }).ToArrayAsync(ct);
        var paid = events.Where(x => x.Kind == "paid").ToArray();
        foreach (var g in paid.GroupBy(x => x.Currency))
        {
            rows.Add(("sales", "paid-orders", g.Key, g.Count()));
            rows.Add(("sales", "gross-sales", g.Key, g.Sum(x => x.Total)));
        }
        var returned = events.Where(x => x.Kind != "paid").ToArray();
        foreach (var g in returned.GroupBy(x => x.Currency))
        {
            rows.Add(("sales", "refunded", g.Key, g.Where(x => x.Kind == "refund-refunded").Sum(x => x.Amount)));
            rows.Add(("sales", "lost-disputes", g.Key, g.Where(x => x.Kind == "lost").Sum(x => x.Amount)));
        }
        foreach (var currency in events.Select(x => x.Currency).Distinct())
            rows.Add(("sales", "net-sales", currency, paid.Where(x => x.Currency == currency).Sum(x => x.Total)
                - returned.Where(x => x.Currency == currency).Sum(x => x.Amount)));
        var lines = paid.SelectMany(x => JsonSerializer.Deserialize<OrderReceipt>(x.Payload)!.Totals.Lines
            .Select(line => (x.Currency, Line: line)));
        foreach (var g in lines.GroupBy(x => (x.Line.Product.Kind, x.Line.Title, x.Currency)))
        {
            var area = g.Key.Kind switch { RetailKind.Course => "course-sales", RetailKind.Bundle => "bundle-sales", _ => "tool-sales" };
            rows.Add((area, "units", $"{g.Key.Title} ({g.Key.Currency})", g.Count()));
            rows.Add((area, "line-total", $"{g.Key.Title} ({g.Key.Currency})", g.Sum(x => x.Line.Total)));
        }

        var quoted = await db.Set<QuoteRow>().AsNoTracking().CountAsync(x => x.Expires >= @from && x.Expires < to, ct);
        var orders = db.Set<OrderRow>().AsNoTracking().Where(x => x.Created >= @from && x.Created < to);
        var placed = await orders.CountAsync(ct);
        var completed = await orders.CountAsync(o => db.Set<PaymentEvent>().Any(e => e.Order == o.Id && e.Kind == "paid"), ct);
        rows.Add(("conversion", "checkout-quotes", "priced carts", quoted));
        rows.Add(("conversion", "orders-placed", "orders", placed));
        rows.Add(("conversion", "orders-paid", "orders", completed));

        rows.Add(("downloads", "tool-downloads", "files delivered",
            await db.Set<DownloadRow>().CountAsync(x => x.At >= @from && x.At < to, ct)));
        rows.Add(("downloads", "active-licences", "now",
            await db.Set<LicenceRow>().CountAsync(x => x.Paid && x.Hold == LicencePolicy.Open, ct)));
        return [.. rows];
    }
}

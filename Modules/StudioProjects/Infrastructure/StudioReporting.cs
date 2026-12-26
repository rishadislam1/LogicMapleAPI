using System.Text.Json;
using LogicMaple.Modules.StudioProjects.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

/// <summary>Studio pipeline and money. Accepted quote value is a commitment; only verified charges are cash.</summary>
public sealed class StudioReporting(StudioDb db)
{
    public async Task<(string Area, string Metric, string Detail, decimal Value)[]> Report(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var rows = new List<(string, string, string, decimal)>();
        foreach (var g in await db.Briefs.AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("studio-pipeline", "briefs", g.Key, g.Count));
        foreach (var g in await db.Quotes.AsNoTracking().GroupBy(x => x.State).Select(g => new { g.Key, Count = g.Count() }).ToArrayAsync(ct))
            rows.Add(("studio-pipeline", "quotes", g.Key, g.Count));
        var accepted = (await db.Quotes.AsNoTracking().Where(x => x.State == "accepted" && x.Decided >= @from && x.Decided < to)
            .Select(x => x.Content).ToArrayAsync(ct)).Select(x => JsonSerializer.Deserialize<QuoteTerms>(x)!);
        foreach (var g in accepted.GroupBy(x => x.Currency))
            rows.Add(("studio-money", "accepted-quote-value", g.Key, g.Sum(x => x.Total)));

        var projects = await (from p in db.Projects.AsNoTracking()
                              join q in db.Quotes.AsNoTracking() on p.Quote equals q.Id
                              select new { p.Id, q.Content }).ToArrayAsync(ct);
        var currency = projects.ToDictionary(x => x.Id, x => JsonSerializer.Deserialize<QuoteTerms>(x.Content)!.Currency);
        var invoices = await db.Invoices.AsNoTracking().Where(x => x.Issued >= @from && x.Issued < to).ToArrayAsync(ct);
        foreach (var g in invoices.GroupBy(x => currency[x.Project]))
            rows.Add(("studio-money", "invoiced", g.Key, g.Sum(x => x.Total)));
        // The money history is append-only and records each verified receipt and completed refund.
        var money = await db.MoneyHistory.AsNoTracking().Where(x => x.At >= @from && x.At < to &&
            (x.Kind == "received" || x.Kind == "refunded")).Select(x => new { x.Project, x.Kind, x.Amount }).ToArrayAsync(ct);
        foreach (var g in money.GroupBy(x => (x.Kind, Currency: currency[x.Project])))
            rows.Add(("studio-money", g.Key.Kind == "received" ? "collected" : "studio-refunded", g.Key.Currency, g.Sum(x => x.Amount)));
        return [.. rows];
    }
}

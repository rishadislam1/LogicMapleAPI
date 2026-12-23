using System.Text.Json;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

public sealed class CheckoutStore(CommerceDb db, IRetailSource source, RetailPolicy policy, TimeProvider clock)
{
    async Task<RetailTotals> Price(Guid buyer, CartInput cart, CancellationToken ct)
    {
        var code = Retail.Code(cart.Code);
        CouponRow? coupon = null;
        if (code != null)
        {
            coupon = await db.Set<CouponRow>().AsNoTracking().SingleOrDefaultAsync(c => c.Code == code, ct);
            var now = clock.GetUtcNow();
            if (coupon == null || !coupon.Active || coupon.Start > now || coupon.End <= now || coupon.Used >= coupon.Cap ||
                await db.Set<Redemption>().AnyAsync(r => r.Buyer == buyer && r.Code == code, ct))
                throw new ArgumentException("Discount unavailable or already used.");
        }
        return Retail.Calculate(cart, await source.Offers(ct), await source.Owned(buyer, ct),
            coupon?.Revision ?? 0, coupon?.Percent ?? 0, policy.TaxPercent);
    }

    public async Task<RetailQuote> Quote(Guid buyer, CartInput cart, CancellationToken ct)
    {
        var totals = await Price(buyer, cart, ct);
        var quote = new QuoteRow(Guid.NewGuid(), buyer, clock.GetUtcNow().AddMinutes(10), JsonSerializer.Serialize(totals));
        db.Add(quote);
        await db.SaveChangesAsync(ct);
        return new(quote.Id, quote.Expires, totals);
    }

    public async Task<OrderReceipt> Place(Guid buyer, ConfirmOrder input, CancellationToken ct)
    {
        Retail.Validate(input.Billing);
        var quote = await db.Set<QuoteRow>().AsNoTracking().SingleOrDefaultAsync(q => q.Id == input.Quote && q.Buyer == buyer, ct)
            ?? throw new KeyNotFoundException();
        var totals = JsonSerializer.Deserialize<RetailTotals>(quote.Payload)!;
        if (input.Total != totals.Total || input.Currency != totals.Currency)
            throw new ArgumentException("Total or currency differs from the quote.");
        var existing = await db.Set<OrderRow>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == quote.Id && o.Buyer == buyer, ct);
        if (existing != null) return JsonSerializer.Deserialize<OrderReceipt>(existing.Payload)!;
        if (quote.Expires <= clock.GetUtcNow()) throw new CheckoutConflict();
        var cart = new CartInput(totals.Lines.Select(l => l.Product).ToArray(), totals.Currency, totals.Code);
        var fresh = await Price(buyer, cart, ct);
        if (JsonSerializer.Serialize(fresh) != JsonSerializer.Serialize(totals)) throw new CheckoutConflict();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        if (totals.Code != null)
        {
            var count = await db.Set<CouponRow>().Where(c => c.Code == totals.Code && c.Active && c.Start <= now &&
                c.End > now && c.Used < c.Cap && c.Revision == totals.CouponRevision)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Used, c => c.Used + 1), ct);
            if (count != 1) throw new CheckoutConflict();
            db.Add(new Redemption(totals.Code, buyer, quote.Id));
        }
        if (quote.Expires <= clock.GetUtcNow()) throw new CheckoutConflict();
        var receipt = new OrderReceipt(quote.Id, $"LM-{quote.Id:N}", now, "unpaid", input.Billing, totals);
        db.Add(new OrderRow(receipt.Id, buyer, receipt.Invoice, now, totals.Currency, totals.Total, totals.Code, JsonSerializer.Serialize(receipt)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return receipt;
    }

    public async Task<OrderSummary[]> Orders(Guid? owner, string? query, int page, CancellationToken ct)
    {
        if (page is < 0 or > 10000 || query?.Length > 64) throw new ArgumentException("Invalid order search.");
        var rows = db.Set<OrderRow>().AsNoTracking();
        if (owner.HasValue) rows = rows.Where(o => o.Buyer == owner.Value);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToUpperInvariant();
            rows = Guid.TryParse(term, out var id) ? rows.Where(o => o.Id == id) :
                rows.Where(o => o.Invoice.ToUpper().Contains(term) || o.Coupon == term);
        }
        return await rows.OrderByDescending(o => o.Created).ThenBy(o => o.Id).Skip(page * 25).Take(25)
            .Select(o => new OrderSummary(o.Id, o.Invoice, o.Created, o.Currency, o.Total, o.Coupon,
                db.Set<PaymentRow>().Where(p => p.Order == o.Id).Select(p => p.State).FirstOrDefault() ?? "unpaid",
                db.Set<PaymentEvent>().Where(e => e.Order == o.Id && (e.Kind == "request" || e.Kind == "refund" || e.Kind == "decline"))
                    .OrderByDescending(e => e.Created).Select(e => e.Kind).FirstOrDefault() == "request")).ToArrayAsync(ct);
    }

    public async Task<OrderReceipt> Receipt(Guid? owner, Guid id, CancellationToken ct)
    {
        var row = await db.Set<OrderRow>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == id &&
            (owner == null || o.Buyer == owner), ct) ?? throw new KeyNotFoundException();
        var state = await db.Set<PaymentRow>().Where(p => p.Order == id).Select(p => p.State).SingleOrDefaultAsync(ct);
        return JsonSerializer.Deserialize<OrderReceipt>(row.Payload)! with { Status = state ?? "unpaid" };
    }

    public Task<CouponUsage[]> Coupons(CancellationToken ct) =>
        db.Set<CouponRow>().OrderByDescending(c => c.Start).Select(c => new CouponUsage(
            new CouponPlan(c.Code, c.Percent, c.Cap, c.Start, c.End, c.Active, c.Revision), c.Used)).ToArrayAsync(ct);

    public async Task<CouponUsage> Campaign(Guid editor, CouponPlan plan, CancellationToken ct)
    {
        var code = Retail.Code(plan.Code) ?? throw new ArgumentException("Enter a code.");
        var current = await db.Set<CouponRow>().FindAsync([code], ct);
        if ((current?.Revision ?? 0) != plan.Revision) throw new CheckoutConflict();
        if (plan.Percent is < 1 or > 100 || plan.Cap < 1 || plan.End <= plan.Start || plan.Cap < (current?.Used ?? 0))
            throw new ArgumentException("Check percentage, cap and campaign window.");
        var next = new CouponRow(code, plan.Percent, plan.Cap, current?.Used ?? 0, plan.Start.ToUniversalTime(),
            plan.End.ToUniversalTime(), plan.Active, plan.Revision + 1, editor);
        if (current == null) db.Add(next);
        else db.Entry(current).CurrentValues.SetValues(next);
        await db.SaveChangesAsync(ct);
        return new(plan with { Code = code, Revision = next.Revision }, next.Used);
    }
}

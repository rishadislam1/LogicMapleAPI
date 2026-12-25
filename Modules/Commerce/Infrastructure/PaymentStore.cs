using System.Text.Json;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

public sealed class PaymentStore(CommerceDb db, IPaymentGateway gateway, TimeProvider clock)
{
    static string Token(Guid id) => id.ToString("N")[..30];
    static OrderReceipt Receipt(OrderRow order) => JsonSerializer.Deserialize<OrderReceipt>(order.Payload)!;

    async Task<OrderRow> Order(Guid id, Guid? owner, bool locked, CancellationToken ct)
    {
        var query = locked ? db.Set<OrderRow>().FromSqlInterpolated($"SELECT * FROM commerce.orders WHERE \"Id\" = {id} FOR UPDATE") :
            db.Set<OrderRow>().Where(o => o.Id == id);
        var order = (await query.AsNoTracking().ToListAsync(ct)).SingleOrDefault();
        if (order == null || owner != null && order.Buyer != owner) throw new KeyNotFoundException();
        return order;
    }

    public async Task<PaymentView> View(Guid order, Guid? owner, CancellationToken ct)
    {
        await Order(order, owner, false, ct);
        var p = await db.Set<PaymentRow>().AsNoTracking().SingleOrDefaultAsync(x => x.Order == order, ct);
        var log = await db.Set<PaymentEvent>().Where(x => x.Order == order).OrderByDescending(x => x.Created)
            .Select(x => new PaymentLog(x.Kind, x.Amount, x.Created)).ToArrayAsync(ct);
        var refunds = await db.Set<RefundRow>().Where(x => x.Order == order).ToListAsync(ct);
        var enabled = p == null || p.Gateway == gateway.Name;
        return new(enabled ? gateway.Name : "disabled", p?.State ?? "unpaid",
            enabled && p?.State == "pending" && owner.HasValue ? p.Redirect : null, owner == null ? p?.Transaction : null,
            refunds.Where(r => r.State == "refunded").Sum(r => r.Amount),
            refunds.FirstOrDefault(r => r.State is "requested" or "processing")?.Id, log);
    }

    public async Task<PaymentView> Apply(Guid id, Guid? actor, bool admin, PaymentCommand input, CancellationToken ct,
        string? validation = null)
    {
        if (input.Key == Guid.Empty) throw new ArgumentException("Missing operation ID.");
        var webhook = validation != null;
        if (webhook && gateway is not SslSandbox) throw new VerificationFailed();
        if (!admin && !webhook && actor == null) throw new UnauthorizedAccessException();
        var owner = admin || webhook ? null : actor;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var order = await Order(id, owner, true, ct);
        if (await db.Set<PaymentEvent>().AnyAsync(e => e.Id == input.Key && e.Order == id, ct))
            return await View(id, owner, ct);
        var p = await db.Set<PaymentRow>().SingleOrDefaultAsync(x => x.Order == id, ct);
        if (gateway.Name == "disabled" || p != null && p.Gateway != gateway.Name) throw new GatewayUnavailable();
        var target = new GatewayOrder(id, p?.Transaction ?? Token(id), order.Total, order.Currency);
        var now = clock.GetUtcNow();
        var action = input.Action;
        var amount = 0m;
        string? external = null;
        var notify = false;
        if (action == "start")
        {
            if (admin) throw new UnauthorizedAccessException();
            if (p != null) return await View(id, owner, ct);
            var session = order.Total == 0 ? new GatewaySession("free", null) : await gateway.Start(target, ct);
            p = new PaymentRow
            {
                Order = id,
                Gateway = gateway.Name,
                Transaction = target.Transaction,
                Session = session.Session,
                Redirect = session.Redirect
            };
            db.Add(p);
            action = order.Total == 0 ? "verify" : "pending";
        }
        else if (p == null) throw new KeyNotFoundException();
        else if (action is "success" or "failure" or "cancel" or "delay")
        {
            if (gateway is not LocalGateway || webhook) throw new UnauthorizedAccessException();
            if (p.Bank != null) return await View(id, owner, ct);
            if (p.Simulated != "paid")
                p.Simulated = action switch { "failure" => "failed", "cancel" => "cancelled", _ => "paid" };
            action = action == "delay" ? "delayed" : "verify";
        }
        else if (action == "reconcile") action = "verify";
        else if (action == "request" && !admin || action == "decline" && admin)
        {
            var last = await db.Set<PaymentEvent>().Where(e => e.Order == id && (e.Kind == "request" || e.Kind == "refund" || e.Kind == "decline"))
                .OrderByDescending(e => e.Created).Select(e => e.Kind).FirstOrDefaultAsync(ct);
            if (p.State is not ("paid" or "partial") || order.Total <= 0 || (last == "request") == (action == "request"))
                throw new CheckoutConflict();
        }
        else if (!admin || action is not ("refund" or "dispute" or "won" or "lost")) throw new UnauthorizedAccessException();

        var refunds = await db.Set<RefundRow>().Where(x => x.Order == id).ToListAsync(ct);
        var pending = refunds.SingleOrDefault(r => r.State is "requested" or "processing");
        var refunded = refunds.Where(r => r.State == "refunded").Sum(r => r.Amount);
        if (pending != null && action is "request" or "decline") throw new CheckoutConflict();
        if (action == "verify")
        {
            if (p.Bank != null)
            {
                if (admin && pending != null && !webhook)
                {
                    await tx.CommitAsync(ct);
                    return await ProcessRefund(id, actor, ct);
                }
                return await View(id, owner, ct);
            }
            var result = order.Total == 0 ? new GatewayResult("paid", target.Transaction, "zero-" + target.Transaction, 0, target.Currency)
                : await gateway.Verify(target, validation, p.Simulated, ct);
            if (result.Transaction != target.Transaction || result.Amount != order.Total || result.Currency != order.Currency ||
                result.State is not ("pending" or "paid" or "failed" or "cancelled")) throw new VerificationFailed();
            if (result.State == "paid")
            {
                if (string.IsNullOrWhiteSpace(result.Bank)) throw new VerificationFailed();
                p.Bank = result.Bank;
                external = "paid-" + result.Bank;
                amount = order.Total;
                foreach (var line in Receipt(order).Totals.Lines)
                    foreach (var grant in line.Grants)
                    {
                        if (grant.Product.Kind == RetailKind.Course && grant.Right == "course-access")
                            db.Add(new RightRow(id, line.Product.Id, grant.Product.Id, grant.Edition, order.Buyer, true));
                        else if (grant.Product.Kind == RetailKind.ToolLicence && grant.Right == "tool-licence" && grant.Seats > 0)
                        {
                            var licence = Guid.NewGuid();
                            db.Add(new LicenceRow(licence, id, line.Product.Id, grant.Product.Id, grant.Edition, order.Buyer,
                                grant.Seats, true, LicencePolicy.Open));
                            db.Add(new LicenceAudit(Guid.NewGuid(), licence, actor, "purchase", order.Invoice, now));
                        }
                        else throw new VerificationFailed();
                    }
                notify = true;
            }
            else if (p.State == result.State || result.State == "pending") return await View(id, owner, ct);
            action = p.State = result.State;
        }
        else if (action == "refund")
        {
            if (p.State is not ("paid" or "partial") || pending != null) throw new CheckoutConflict();
            var line = Receipt(order).Totals.Lines.SingleOrDefault(l => l.Product.Id == input.Line);
            var available = input.Line == null ? order.Total - refunded :
                (line?.Total ?? 0) - refunds.Where(r => r.Line == input.Line && r.State == "refunded").Sum(r => r.Amount);
            amount = input.Amount ?? available;
            if (amount <= 0 || amount > available || decimal.Round(amount, 2) != amount || input.Line == null && amount != available)
                throw new ArgumentException("Refund the remaining balance or select a line and valid amount.");
            db.Add(new RefundRow { Id = input.Key, Actor = actor!.Value, Order = id, Line = input.Line, Amount = amount });
        }
        else if (action is "dispute" or "won" or "lost")
        {
            if (pending != null || (action == "dispute" ? p.State is not ("paid" or "partial") : p.State != "disputed"))
                throw new CheckoutConflict();
            p.State = action == "dispute" ? "disputed" : action == "lost" ? "chargeback" : refunded > 0 ? "partial" : "paid";
            await UpdateAccess(order, p, refunds, ct);
            notify = true;
        }
        p.Revision++;
        db.Add(new PaymentEvent(input.Key, id, actor, action, external, amount, now));
        if (notify) db.Add(new ReceiptMessage(input.Key, id, order.Buyer, now, 0, false));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (action == "refund") return await ProcessRefund(id, actor, ct);
        return await View(id, owner, ct);
    }

    async Task<PaymentView> ProcessRefund(Guid id, Guid? actor, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var order = await Order(id, null, true, ct);
        var p = await db.Set<PaymentRow>().SingleAsync(x => x.Order == id, ct);
        var refunds = await db.Set<RefundRow>().Where(r => r.Order == id).ToListAsync(ct);
        var request = refunds.SingleOrDefault(r => r.State is "requested" or "processing");
        if (request == null) return await View(id, null, ct);
        var result = await gateway.Refund(new(id, p.Transaction, order.Total, order.Currency), p.Bank!,
            Token(request.Id), request.Amount, request.Reference, ct);
        if (result.State == request.State) return await View(id, null, ct);
        if (string.IsNullOrWhiteSpace(result.Reference) || result.State is not ("refunded" or "processing" or "cancelled"))
            throw new VerificationFailed();
        request.Reference = result.Reference;
        request.State = result.State;
        var key = Guid.NewGuid();
        var now = clock.GetUtcNow();
        if (result.State == "refunded")
        {
            p.State = refunds.Where(r => r.State == "refunded").Sum(r => r.Amount) == order.Total ? "refunded" : "partial";
            await UpdateAccess(order, p, refunds, ct);
            db.Add(new ReceiptMessage(key, id, order.Buyer, now, 0, false));
        }
        p.Revision++;
        db.Add(new PaymentEvent(key, id, actor, "refund-" + result.State, result.State + "-" + result.Reference, request.Amount, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await View(id, null, ct);
    }

    async Task UpdateAccess(OrderRow order, PaymentRow p, List<RefundRow> refunds, CancellationToken ct)
    {
        foreach (var line in Receipt(order).Totals.Lines)
        {
            var returned = refunds.Where(r => r.Line == line.Product.Id && r.State == "refunded").Sum(r => r.Amount);
            var active = (p.State is "paid" or "partial") && (returned == 0 || returned < line.Total);
            await db.Set<RightRow>().Where(r => r.Order == order.Id && r.Line == line.Product.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Active, active), ct);
            var licences = await db.Set<LicenceRow>().AsNoTracking()
                .Where(x => x.Order == order.Id && x.Line == line.Product.Id && x.Paid != active).ToListAsync(ct);
            foreach (var licence in licences)
            {
                await db.Set<LicenceRow>().Where(x => x.Id == licence.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Paid, active), ct);
                db.Add(new LicenceAudit(Guid.NewGuid(), licence.Id, null, active ? "payment-restored" : p.State is "disputed" ? "suspended-by-dispute" : "refund",
                    order.Invoice, clock.GetUtcNow()));
            }
        }
    }
}

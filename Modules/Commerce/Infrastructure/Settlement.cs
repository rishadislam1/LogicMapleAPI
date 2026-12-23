using LogicMaple.Modules.Commerce.Application;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

public sealed class PaidCourses(CommerceDb db)
{
    public Task<int?> Purchased(Guid member, Guid product, CancellationToken ct) =>
        db.Set<RightRow>().Where(r => r.Member == member && r.Product == product && r.Active)
            .MinAsync(r => (int?)r.Edition, ct);

    public Task<Guid[]> List(Guid member, CancellationToken ct) => db.Set<RightRow>().Where(r => r.Member == member && r.Active)
        .Select(r => r.Product).Distinct().ToArrayAsync(ct);
    public Task<bool> Allows(Guid member, Guid product, CancellationToken ct) =>
        db.Set<RightRow>().AnyAsync(r => r.Member == member && r.Product == product && r.Active, ct);
}

public sealed class ReceiptRelay(CommerceDb db, IReceiptDelivery sink, TimeProvider clock)
{
    public async Task<bool> Send(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var batch = await db.Set<ReceiptMessage>().FromSqlInterpolated($"""
            SELECT * FROM commerce.receipt_outbox WHERE NOT "Sent" AND "Attempts" < 8 AND "Due" <= {now}
            ORDER BY "Due" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (batch.Count == 0) return false;
        var row = batch[0];
        var next = row with { Attempts = row.Attempts + 1, Due = now.AddSeconds(5 * (1 << row.Attempts)) };
        try
        {
            await sink.Deliver(row.Member, row.Order, row.Id, ct);
            next = next with { Sent = true };
        }
        finally
        {
            db.Entry(row).CurrentValues.SetValues(next);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return true;
    }
}

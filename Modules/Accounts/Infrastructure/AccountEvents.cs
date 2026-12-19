using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Accounts.Infrastructure;

public sealed class AccountEvents(AccountsDb db, TimeProvider clock)
{
    // Rows stay locked until delivery succeeds, so concurrent relays on other instances skip them.
    // Delivery must be idempotent by event ID because a crash before commit redelivers the batch.
    public async Task<IReadOnlyList<AccountEvent>> RelayAsync(Func<AccountEvent, CancellationToken, Task> deliver,
        int batch, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var rows = await db.Events.FromSqlInterpolated($"""
            SELECT * FROM accounts."Events" WHERE "Published" IS NULL
            ORDER BY "At", "Id" LIMIT {Math.Clamp(batch, 1, 100)} FOR UPDATE SKIP LOCKED
            """).ToListAsync(token);
        foreach (var row in rows)
        {
            await deliver(row, token);
            row.Published = clock.GetUtcNow();
        }
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return rows;
    }
}

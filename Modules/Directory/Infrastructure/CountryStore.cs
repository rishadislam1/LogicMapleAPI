using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed class CountryStore(DirectoryDb db) : ICountryStore
{
    public Task<Country?> LoadAsync(string code, CancellationToken token) =>
        db.Countries.SingleOrDefaultAsync(c => c.Code == code, token);

    public async Task<IReadOnlyList<Country>> PublishedAsync(string? after, int take, CancellationToken token)
    {
        var query = db.Countries.AsNoTracking().Where(c => c.State == CountryState.Published);
        if (after is not null)
            query = query.Where(c => string.Compare(c.Code, after) > 0);
        return await query.OrderBy(c => c.Code).Take(take).ToListAsync(token);
    }

    public async Task SaveAsync(Country country, CancellationToken token)
    {
        var entry = db.Entry(country);
        var creating = entry.State == EntityState.Detached;
        var original = creating ? 0 : entry.Property(c => c.Revision).OriginalValue;
        if (creating)
            db.Countries.Add(country);

        // Check the aggregate revision before inserting events for that revision.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.SaveChangesAsync(token);
            db.Changes.AddRange(country.Changes.Where(change => change.Revision > original));
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new CountryFailure(Failure.Stale);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_country_code" })
        {
            throw new CountryFailure(Failure.Duplicate);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }
}

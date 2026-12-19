using LogicMaple.Modules.Directory.Domain;

namespace LogicMaple.Modules.Directory.Application;

public sealed record CreateCountry(string Code, string English, string Bangla);
public sealed record ReviseCountry(string English, string Bangla, string State, int Revision);
public sealed record CountryView(string Code, string English, string Bangla, string State, int Revision, DateTimeOffset UpdatedUtc)
{
    internal static CountryView From(Country c) => new(c.Code, c.English, c.Bangla, c.State.ToString(), c.Revision, c.UpdatedUtc);
}

public sealed record CountryPage(CountryView[] Items, string? Next);
public enum Failure { Invalid, Forbidden, Missing, Duplicate, Stale, Unavailable }
public sealed class CountryFailure(Failure reason) : Exception(reason.ToString())
{
    public Failure Reason { get; } = reason;
}

public interface ICountryAccess
{
    bool CanManage { get; }
}

public interface ICountryStore
{
    Task<Country?> LoadAsync(string code, CancellationToken token);
    Task<IReadOnlyList<Country>> PublishedAsync(string? after, int take, CancellationToken token);
    Task SaveAsync(Country country, CancellationToken token);
}

public interface ICountryPageCache
{
    Task<CountryPage> GetAsync(string? cursor, int limit, Func<CancellationToken, Task<CountryPage>> load,
        CancellationToken token);
}

public sealed class Countries(ICountryStore store, ICountryAccess access, TimeProvider clock, ICountryPageCache cache)
{
    public async Task<CountryPage> ListAsync(string? after, int limit, CancellationToken token)
    {
        if (limit is < 1 or > 100)
            throw new CountryFailure(Failure.Invalid);
        var cursor = after is null ? null : Country.NormalizeCode(after);
        return await cache.GetAsync(cursor, limit, async cancellation =>
        {
            var rows = await store.PublishedAsync(cursor, limit + 1, cancellation);
            var page = rows.Take(limit).Select(CountryView.From).ToArray();
            return new CountryPage(page, rows.Count > limit ? page[^1].Code : null);
        }, token);
    }

    public async Task<CountryView> CreateAsync(CreateCountry input, CancellationToken token)
    {
        if (!access.CanManage)
            throw new CountryFailure(Failure.Forbidden);
        var country = Country.Create(input.Code, input.English, input.Bangla, clock.GetUtcNow());
        await store.SaveAsync(country, token);
        return CountryView.From(country);
    }

    public async Task<CountryView> ReviseAsync(string code, ReviseCountry input, CancellationToken token)
    {
        if (!access.CanManage)
            throw new CountryFailure(Failure.Forbidden);
        if (input.Revision < 1 || !Enum.TryParse<CountryState>(input.State, out var state) || state.ToString() != input.State)
            throw new CountryFailure(Failure.Invalid);
        var country = await store.LoadAsync(Country.NormalizeCode(code), token) ?? throw new CountryFailure(Failure.Missing);
        if (input.Revision != country.Revision)
            throw new CountryFailure(Failure.Stale);
        country.Revise(input.English, input.Bangla, state, clock.GetUtcNow());
        await store.SaveAsync(country, token);
        return CountryView.From(country);
    }
}

using System.Text.Json;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Admissions.Infrastructure;

internal sealed record GuideRow(string Country, string Language, int Revision, bool Archived,
    string Payload, Guid Editor, DateTimeOffset Written);
internal sealed record RateRow(string Pair, DateTimeOffset Observed, string Payload, Guid Editor, DateTimeOffset Imported);

public sealed class StudyCostStore(AdmissionsDb db)
{
    static string Pair(string a, string b) => string.CompareOrdinal(a, b) < 0 ? a + b : b + a;
    static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public async Task<StudyBudget> Calculate(BudgetInput input, CancellationToken ct)
    {
        var pair = Pair(input.Currency, input.Target);
        var quote = input.Currency == input.Target ? null : await db.Set<RateRow>().Where(x => x.Pair == pair)
            .OrderByDescending(x => x.Observed).Select(x => x.Payload).FirstOrDefaultAsync(ct);
        return StudyCosts.Calculate(input, quote == null ? null : JsonSerializer.Deserialize<FxQuote>(quote), DateTimeOffset.UtcNow);
    }

    public async Task<int> Import(RateImport input, Guid actor, CancellationToken ct)
    {
        if (!input.Permitted || input.Quotes is not { Length: > 0 and <= 100 })
            throw new ArgumentException("Permission and one to 100 rates required.");
        var now = DateTimeOffset.UtcNow;
        var keys = new HashSet<(string, DateTimeOffset)>();
        foreach (var quote in input.Quotes)
        {
            ArgumentNullException.ThrowIfNull(quote);
            quote.Validate(now);
            var pair = Pair(quote.Base, quote.Counter);
            if (!keys.Add((pair, quote.Observed))) throw new ArgumentException("Duplicate FX observation.");
            db.Add(new RateRow(pair, quote.Observed.ToUniversalTime(), JsonSerializer.Serialize(quote), actor, now));
        }
        return await db.SaveChangesAsync(ct);
    }

    public async Task<GuidePage[]> List(string? country, bool admin, CancellationToken ct)
    {
        var rows = await db.Set<GuideRow>().AsNoTracking()
            .Where(g => (country == null || g.Country == country) && (admin || !g.Archived) &&
                !db.Set<GuideRow>().Any(n => n.Country == g.Country && n.Language == g.Language && n.Revision > g.Revision))
            .OrderBy(g => g.Country).ThenBy(g => g.Language).ToListAsync(ct);
        return rows.Select(row =>
        {
            var guide = JsonSerializer.Deserialize<StudyGuide>(row.Payload)!;
            return new GuidePage(new(guide, row.Revision, row.Archived), guide.Outdated(Today));
        }).ToArray();
    }

    public async Task<int> Write(GuideRevision input, Guid actor, CancellationToken ct)
    {
        var guide = input.Guide;
        ArgumentNullException.ThrowIfNull(guide);
        guide.Validate(Today);
        var revision = await db.Set<GuideRow>().Where(g => g.Country == guide.Country && g.Language == guide.Language)
            .MaxAsync(g => (int?)g.Revision, ct) ?? 0;
        if (input.Revision != revision) throw new DbUpdateConcurrencyException();
        if (revision == 0 && input.Archived) throw new ArgumentException("Publish before archiving.");
        db.Add(new GuideRow(guide.Country, guide.Language, revision + 1, input.Archived,
            JsonSerializer.Serialize(guide), actor, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct);
        return revision + 1;
    }
}

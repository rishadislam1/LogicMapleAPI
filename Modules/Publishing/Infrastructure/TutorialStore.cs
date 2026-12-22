using System.Text.Json;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

public sealed class TutorialStore(PublishingDb db)
{
    private IQueryable<TutorialRow> Rows(bool cms) =>
        db.Set<TutorialRow>().AsNoTracking().Where(x => cms || x.Live != null);

    public async Task<BookList> List(bool cms, bool publisher, string? q, int page, CancellationToken ct)
    {
        if (page is < 0 or > 10000 || q?.Length > 100) throw new ArgumentException("Invalid filter");
        var query = db.Database.SqlQuery<BookLink>($"""
            SELECT "Id", b->>'Title' AS "Title", b->>'Path' AS "Path", (b->>'Stage')::int AS "Stage",
                   b->>'Difficulty' AS "Difficulty", (b->>'Minutes')::int AS "Minutes", b->>'Language' AS "Language"
            FROM (SELECT "Id", (CASE WHEN {cms} THEN "Draft" ELSE "Live" END)::jsonb AS b
                  FROM publishing.tutorials WHERE {cms} OR "Live" IS NOT NULL) books
            """);
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => (x.Title + " " + x.Path).ToLower().Contains(q.ToLower()));
        var items = await query.OrderBy(x => x.Path).ThenBy(x => x.Stage).ThenBy(x => x.Title).ThenBy(x => x.Id).Skip(page * 20).Take(21)
            .ToArrayAsync(ct);
        return new(items.Take(20).ToArray(), items.Length > 20, publisher);
    }

    public async Task<BookEdition> Read(Guid id, bool cms, CancellationToken ct)
    {
        var row = await Rows(cms).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        return new(id, cms ? row.Revision : 0, JsonSerializer.Deserialize<Tutorial>(cms ? row.Draft : row.Live!)!);
    }

    public async Task<BookEdition> Save(SaveBook input, Guid actor, bool publisher, CancellationToken ct)
    {
        var release = input.Prepare(publisher);
        var old = input.Id is null ? null : await db.Set<TutorialRow>().SingleOrDefaultAsync(x => x.Id == input.Id, ct)
            ?? throw new KeyNotFoundException();
        if (input.Expected != (old?.Revision ?? 0)) throw new RevisionConflict();
        var row = new TutorialRow(old?.Id ?? Guid.NewGuid(), input.Expected + 1, input.Book.Title,
            JsonSerializer.Serialize(input.Book), release?.Title ?? (input.Action == "save" ? old?.LiveTitle : null),
            release != null ? JsonSerializer.Serialize(release) : input.Action == "save" ? old?.Live : null,
            actor, DateTimeOffset.UtcNow);
        if (old is null) db.Add(row);
        else db.Entry(old).CurrentValues.SetValues(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new RevisionConflict(); }
        return new(row.Id, row.Revision, input.Book);
    }
}

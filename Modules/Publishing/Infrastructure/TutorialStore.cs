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
        var book = JsonSerializer.Deserialize<Tutorial>(cms ? row.Draft : row.Live!)!;
        if (!cms) book = book with
        {
            Parts = book.Parts.Select(p => p with
            {
                Chapters = p.Chapters.Select(c =>
            c with { Pages = c.Pages.Select(l => l with { Answer = "" }).ToArray() }).ToArray()
            }).ToArray()
        };
        return new(id, cms ? row.Revision : 0, book);
    }

    public async Task<bool> Check(Guid id, Guid lesson, string answer, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(answer) || answer.Length > 2000) throw new ArgumentException();
        var row = await Rows(false).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        var page = JsonSerializer.Deserialize<Tutorial>(row.Live!)!.Parts.Where(p => p.Visible)
            .SelectMany(p => p.Chapters).Where(c => c.Visible).SelectMany(c => c.Pages)
            .SingleOrDefault(l => l.Visible && l.Id == lesson) ?? throw new KeyNotFoundException();
        return string.Equals(page.Answer.Trim(), answer.Trim(), StringComparison.OrdinalIgnoreCase);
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
        if (release != null && old?.Live is { } live) await Announce(row.Id, release, live, row.Updated, ct);
        if (old is null) db.Add(row);
        else db.Entry(old).CurrentValues.SetValues(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new RevisionConflict(); }
        return new(row.Id, row.Revision, input.Book);
    }

    // Saved in the same transaction as the release. A new book has no readers to tell.
    private async Task Announce(Guid book, Tutorial release, string live, DateTimeOffset now, CancellationToken ct)
    {
        var known = ContentAlerts.Chapters(live).Select(c => c.Id).ToHashSet();
        var added = release.Parts.SelectMany(p => p.Chapters).Where(c => !known.Contains(c.Id)).ToArray();
        if (added.Length == 0) return;
        var ids = added.Select(c => c.Id).ToArray();
        var announced = await db.Set<ContentEvent>().Where(e => e.Kind == "chapter" && ids.Contains(e.Subject)).Select(e => e.Subject).ToListAsync(ct);
        foreach (var chapter in added.Where(c => !announced.Contains(c.Id)))
            db.Add(new ContentEvent { Kind = "chapter", Subject = chapter.Id, Topic = book, Title = $"{release.Title} · {chapter.Title}", Created = now });
    }
}

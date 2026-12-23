using System.Text.Json;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Publishing.Infrastructure;

public sealed class ArticleStore(PublishingDb db, TimeProvider clock)
{
    IQueryable<ArticleRow> Rows => db.Set<ArticleRow>().AsNoTracking();
    IQueryable<ArticleRow> Editable(Guid? author) => Rows.Where(r => author == null ||
        Rows.Any(first => first.Id == r.Id && first.Revision == 1 && first.Actor == author));

    public Task<bool> Published(Guid id, CancellationToken ct) => Public().AnyAsync(x => x.Id == id, ct);

    IQueryable<ArticleRow> Public()
    {
        var now = clock.GetUtcNow();
        return Rows.Where(r => r.Release <= now && r.Action != "unpublish" &&
            !Rows.Any(n => n.Id == r.Id && n.Revision > r.Revision && n.Release <= now));
    }

    static IQueryable<ArticleSummary> Summaries(IQueryable<ArticleRow> query) =>
        query.Select(x => new ArticleSummary(x.Id, x.Revision, x.Language, x.Slug, x.Title, x.Summary, x.Author,
            x.Topic, x.Tags, x.Series, x.Minutes, x.Release, x.Action));
    static Edition View(ArticleRow r) => new(r.Id, r.Revision, r.Action, r.Written, r.Release,
        JsonSerializer.Deserialize<ArticleContent>(r.Payload)!, r.Family);

    public async Task<ArticlePage> Browse(bool admin, Guid? author, string? q, string? language,
        int page, CancellationToken ct)
    {
        if (page is < 0 or > 10000 || q?.Length > 150) throw new ArgumentException("Invalid search.");
        var query = admin ? Editable(author).Where(r => !Rows.Any(n => n.Id == r.Id && n.Revision > r.Revision)) : Public();
        if (!string.IsNullOrWhiteSpace(q)) query = query.Where(r => r.Search.Contains(q.Trim().ToLowerInvariant()));
        if (!string.IsNullOrEmpty(language)) query = query.Where(r => r.Language == language);
        var sorted = admin ? query.OrderByDescending(r => r.Written) : query.OrderByDescending(r => r.Release);
        var items = await Summaries(sorted.ThenBy(r => r.Id).Skip(page * 20).Take(21)).ToArrayAsync(ct);
        return new(items.Take(20).ToArray(), items.Length > 20);
    }

    public async Task<ArticleReader> Read(string language, string slug, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var live = Public();
        var row = await live.SingleOrDefaultAsync(x => x.Language == language &&
            Rows.Any(old => old.Id == x.Id && old.Slug == slug && old.Release <= now && old.Action != "unpublish" &&
                !Rows.Any(cancel => cancel.Id == old.Id && cancel.Revision > old.Revision && cancel.Release <= old.Release)), ct)
            ?? throw new KeyNotFoundException();
        SeriesPosition? position = null;
        if (!string.IsNullOrWhiteSpace(row.Series))
        {
            var series = live.Where(x => x.Language == row.Language && x.Series == row.Series);
            var before = series.Where(x => x.Release < row.Release ||
                (x.Release == row.Release && string.Compare(x.Slug, row.Slug) < 0));
            var after = series.Where(x => x.Release > row.Release ||
                (x.Release == row.Release && string.Compare(x.Slug, row.Slug) > 0));
            var previous = await before.OrderByDescending(x => x.Release).ThenByDescending(x => x.Slug)
                .Select(x => x.Slug).FirstOrDefaultAsync(ct);
            var next = await after.OrderBy(x => x.Release).ThenBy(x => x.Slug)
                .Select(x => x.Slug).FirstOrDefaultAsync(ct);
            position = new(previous, next, 1 + await before.CountAsync(ct), await series.CountAsync(ct));
        }
        return new(View(row), await Summaries(live.Where(x => x.Family == row.Family && x.Id != row.Id)).ToArrayAsync(ct), position);
    }

    public async Task<Edition> Draft(Guid id, int? revision, Guid? author, CancellationToken ct) =>
        View(await Editable(author).Where(x => x.Id == id && (revision == null || x.Revision == revision))
            .OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct) ?? throw new KeyNotFoundException());

    public async Task<Edition> Write(ArticleCommand input, Guid actor, Guid? author, bool publisher, CancellationToken ct)
    {
        var action = input.Action;
        if (action is not ("draft" or "review" or "publish" or "schedule" or "unpublish" or "rollback"))
            throw new ArgumentException("Unknown editorial action.");
        if (!publisher && action is "publish" or "schedule" or "unpublish") throw new UnauthorizedAccessException();
        var last = input.Id is Guid existing ? await Draft(existing, null, author, ct) : null;
        if ((last?.Revision ?? 0) != input.Expected) throw new RevisionConflict();
        var now = clock.GetUtcNow();
        var id = last?.Id ?? Guid.NewGuid();
        var family = last?.Family ?? id;
        if (input.TranslationOf is Guid original && last == null)
            family = (await Draft(original, null, author, ct)).Family;
        var content = action switch
        {
            "draft" => input.Content,
            "rollback" when last != null && input.Restore.HasValue => (await Draft(id, input.Restore, author, ct)).Content,
            "review" or "unpublish" => last?.Content,
            "publish" or "schedule" when last?.Action == "review" => last.Content,
            _ => null
        } ?? throw new ArgumentException("Save a draft and submit the current revision for review.");
        if (last != null && content.Language != last.Content.Language) throw new ArgumentException("Create a separate translation.");
        content.Validate(action is "review" or "publish" or "schedule");
        DateTimeOffset? release = action switch
        {
            "publish" or "unpublish" => now,
            "schedule" => input.Release > now ? input.Release.Value.ToUniversalTime() : throw new ArgumentException("Choose a future release."),
            _ => null
        };
        if (action is "schedule" or "publish")
        {
            var paths = db.Set<ArticlePath>();
            var path = await paths.FindAsync([content.Language, content.Slug], ct);
            if (path == null) paths.Add(new(content.Language, content.Slug, id));
            else if (path.Id != id) throw new RevisionConflict();
        }
        var search = string.Join(" ", content.Title, content.Summary, content.Author.Name, content.Topic, content.Tags,
            content.Series, string.Join(" ", content.Blocks.Select(x => x.Text))).ToLowerInvariant();
        var row = new ArticleRow(id, input.Expected + 1, family, content.Language, content.Slug, content.Title,
            content.Summary, content.Author.Name, content.Topic, content.Tags, content.Series, content.ReadMinutes,
            search, JsonSerializer.Serialize(content), actor, action, now, release);
        db.Add(row);
        await db.SaveChangesAsync(ct);
        return View(row);
    }
}

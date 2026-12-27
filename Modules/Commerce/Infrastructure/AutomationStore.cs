using System.Text.Json;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Commerce.Infrastructure;

internal sealed record ToolRow(Guid Id, int Revision, string Slug, string State, Guid Actor, Guid Author,
    DateTimeOffset Created, string Title, string Summary, decimal PriceBdt, string Category, string UseCase,
    string[] Systems, string[] Formats, string Payload, string? Release, string Changes)
{
    public Automation Read() => JsonSerializer.Deserialize<Automation>(Payload)!;
}

public sealed class AutomationStore(CommerceDb db, TimeProvider clock, IToolTutorials tutorials)
{
    IQueryable<ToolRow> Rows => db.Set<ToolRow>().AsNoTracking();
    IQueryable<ToolRow> Latest(bool admin)
    {
        var visible = admin ? Rows : Rows.Where(x => x.State == "published" || x.State == "archived");
        return visible.Where(x => !visible.Any(y => y.Id == x.Id && y.Revision > x.Revision));
    }

    public async Task<ToolPage> List(bool admin, string? q, string? category, string? useCase,
        string? os, string? format, decimal? min, decimal? max, int page, CancellationToken ct)
    {
        if (min < 0 || max < 0 || min > max || page is < 0 or > 10000 ||
            os is not (null or "Windows" or "macOS" or "Linux") ||
            new[] { q, category, useCase, format }.Any(x => x?.Length > 160))
            throw new ArgumentException("Check the filters and price range.");
        var query = Latest(admin);
        if (!admin) query = query.Where(x => x.State == "published");
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            query = query.Where(x => x.Title.ToLower().Contains(term) || x.Summary.ToLower().Contains(term)
                || x.UseCase.ToLower().Contains(term) || x.Category.ToLower().Contains(term));
        }
        if (category != null) query = query.Where(x => x.Category.ToLower() == category.ToLower());
        if (useCase != null) query = query.Where(x => x.UseCase.ToLower().Contains(useCase.ToLower()));
        if (os != null) query = query.Where(x => x.Systems.Contains(os));
        if (format != null) query = query.Where(x => x.Formats.Contains(format.ToLower()));
        if (min != null) query = query.Where(x => x.PriceBdt >= min);
        if (max != null) query = query.Where(x => x.PriceBdt <= max);
        var items = await query.OrderBy(x => x.Title).ThenBy(x => x.Id).Skip(page * 20).Take(21)
            .Select(x => new ToolCard(x.Id, x.Slug, x.Title, x.Summary, x.PriceBdt, x.Category, x.UseCase,
                x.Systems, x.Formats, x.Revision, x.State)).ToArrayAsync(ct);
        return new(items.Take(20).ToArray(), items.Length > 20);
    }

    public async Task<ToolDetail> Read(string slug, Guid? member, bool admin, CancellationToken ct)
    {
        var row = await Latest(admin).SingleOrDefaultAsync(x => x.Slug == slug, ct) ?? throw new KeyNotFoundException();
        if (!admin && row.State == "archived" && (member == null ||
            !await db.Set<LicenceRow>().AnyAsync(r => r.Tool == row.Id && r.Member == member && r.Paid && r.Hold == "none", ct)))
            throw new KeyNotFoundException();
        var history = await Rows.Where(x => x.Id == row.Id && x.State == "published")
            .OrderByDescending(x => x.Revision).Select(x => new ToolRelease(x.Release!, x.Changes, x.Created)).ToArrayAsync(ct);
        return new(new(row.Id, row.Slug, row.Title, row.Summary, row.PriceBdt, row.Category, row.UseCase,
            row.Systems, row.Formats, row.Revision, row.State), row.Read(), history);
    }

    public async Task<ToolDetail> Change(ToolCommand input, ToolActor actor, CancellationToken ct)
    {
        if (actor.Member == Guid.Empty || (input.Action is "publish" or "return" ? !actor.Review : !actor.Manage))
            throw new UnauthorizedAccessException();
        if (input.Slug == null || input.Slug.Length > 80 || !Regex.IsMatch(input.Slug, @"\A[a-z0-9]+(-[a-z0-9]+)*\z"))
            throw new ArgumentException("Use lowercase letters, digits and hyphens in the slug.");
        var id = input.Id ?? Guid.NewGuid();
        var previous = await Rows.Where(x => x.Id == id).OrderByDescending(x => x.Revision).FirstOrDefaultAsync(ct);
        if (input.Id != null && previous == null) throw new KeyNotFoundException();
        if (input.Revision != (previous?.Revision ?? 0) || previous != null && previous.Slug != input.Slug)
            throw new ToolConflict();
        var state = ToolWorkflow.Next(previous?.State, input.Action, previous?.Author != actor.Member);
        var product = (input.Action == "save" ? input.Product : previous?.Read()) ?? throw new ArgumentException("Draft required.");
        product.Validate(state is "review" or "published");
        if (state is "review" or "published")
        {
            if (await Rows.AnyAsync(x => x.Id == id && x.Release == product.Version, ct))
                throw new ArgumentException("Choose a new release version.");
            foreach (var tutorial in product.Tutorials.Distinct()) await tutorials.Check(tutorial, ct);
        }
        db.Add(new ToolRow(id, input.Revision + 1, input.Slug, state, actor.Member,
            input.Action == "save" ? actor.Member : previous!.Author, clock.GetUtcNow(), product.Title, product.Summary,
            product.PriceBdt, product.Category, product.UseCase, product.Systems, product.Formats,
            JsonSerializer.Serialize(product), state == "published" ? product.Version : null, product.Changes));
        await db.SaveChangesAsync(ct);
        return await Read(input.Slug, actor.Member, true, ct);
    }
}

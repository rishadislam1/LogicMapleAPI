using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

public sealed class QuoteStore(StudioDb db, TimeProvider clock)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private static string Reference(Guid brief) => "LM-" + brief.ToString("N")[..10].ToUpperInvariant();
    private static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static QuoteTerms Terms(QuoteRow row) => JsonSerializer.Deserialize<QuoteTerms>(row.Content)!;

    private QuoteView View(QuoteRow x, Guid? project) => new(x.Id, x.Brief, Reference(x.Brief), x.Number, x.Revision,
        // Expiry is a fact of time: it is reported even before anything writes it down.
        x.State == "sent" && Now >= x.ExpiresAt ? "expired" : x.State,
        Terms(x), x.Hash, x.Sent, x.ExpiresAt, x.Decided, x.ClientNote, project);

    private async Task<QuoteView[]> Views(IQueryable<QuoteRow> query, CancellationToken ct)
    {
        var rows = await query.AsNoTracking().OrderByDescending(x => x.Number).Take(100).ToListAsync(ct);
        var ids = rows.Select(x => x.Id).ToArray();
        var projects = await db.Projects.AsNoTracking().Where(x => ids.Contains(x.Quote)).ToDictionaryAsync(x => x.Quote, x => x.Id, ct);
        return rows.Select(x => View(x, projects.TryGetValue(x.Id, out var id) ? id : null)).ToArray();
    }

    /// <summary>One change at a time per enquiry, so two decisions or a replacement cannot interleave.</summary>
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> Lock(Guid brief, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"quote:" + brief}))", ct);
        return transaction;
    }

    private void Log(Guid brief, Guid actor, string action) =>
        db.Add(new BriefEvent { Id = Guid.NewGuid(), Brief = brief, Actor = actor, Action = action, At = Now });

    public async Task<QuoteView[]> Mine(Guid client, CancellationToken ct) => await Views(db.Quotes.Where(q => q.State != "draft" &&
        db.Briefs.Any(b => b.Id == q.Brief && b.Owner == client)), ct);

    private async Task<BriefRow> Handled(Desk desk, Guid brief, CancellationToken ct) =>
        await db.Briefs.SingleOrDefaultAsync(x => x.Id == brief && x.State != "draft" && (desk.Lead || x.Assignee == desk.Member), ct)
        ?? throw new KeyNotFoundException();

    public async Task<QuoteView[]> ForBrief(Desk desk, Guid brief, CancellationToken ct)
    {
        await Handled(desk, brief, ct);
        return await Views(db.Quotes.Where(x => x.Brief == brief), ct);
    }

    public async Task<QuoteView> Save(Desk desk, Guid id, SaveQuote input, CancellationToken ct)
    {
        if (id == Guid.Empty || input.Terms is null) throw new ArgumentException("Check the quote.");
        if (QuotePolicy.Problem(input.Terms) is { } problem) throw new ArgumentException(problem);
        await using var transaction = await Lock(input.Brief, ct);
        var brief = await Handled(desk, input.Brief, ct);
        if (brief.State is "withdrawn" or "declined" or "accepted") throw new BriefConflict();
        var content = JsonSerializer.Serialize(input.Terms);
        var row = await db.Quotes.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row != null && row.Brief != input.Brief) throw new KeyNotFoundException();
        if (row != null && row.Revision != input.Revision && row.Content == content && row.State == "draft")
            return View(row, null);
        if (row == null)
        {
            if (input.Revision != 0) throw new BriefConflict();
            var number = await db.Quotes.Where(x => x.Brief == input.Brief).MaxAsync(x => (int?)x.Number, ct) ?? 0;
            db.Add(row = new QuoteRow { Id = id, Brief = input.Brief, Number = number + 1, State = "draft", Content = "", Hash = "" });
        }
        else if (row.State != "draft" || row.Revision != input.Revision) throw new BriefConflict();
        (row.Content, row.Hash, row.Author) = (content, Hash(content), desk.Member);
        row.Revision++;
        Log(input.Brief, desk.Member, "quote-save " + row.Number);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(row, null);
    }

    public async Task<QuoteView?> Step(Desk desk, Guid id, QuoteStep input, CancellationToken ct)
    {
        var briefId = await db.Quotes.Where(x => x.Id == id).Select(x => (Guid?)x.Brief).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException();
        await using var transaction = await Lock(briefId, ct);
        var brief = await Handled(desk, briefId, ct);
        var row = await db.Quotes.SingleAsync(x => x.Id == id, ct);
        if (row.Revision != input.Revision || row.State != "draft") throw new BriefConflict();
        if (input.Action == "discard")
        {
            db.Remove(row);
        }
        else if (input.Action == "send")
        {
            // Staff review: a lead other than the last author approves what the client will see.
            if (!desk.Lead || row.Author == desk.Member) throw new UnauthorizedAccessException();
            if (brief.State is not ("submitted" or "in-review" or "needs-info")) throw new BriefConflict();
            var terms = Terms(row);
            var expires = QuotePolicy.ExpiresAt(terms.ValidUntil, terms.Zone);
            if (expires <= Now) throw new ArgumentException("The validity date has already passed.");
            foreach (var old in await db.Quotes.Where(x => x.Brief == briefId && x.State == "sent").ToListAsync(ct))
            {
                old.State = Now >= old.ExpiresAt ? "expired" : "superseded";
                old.Revision++;
            }
            (row.State, row.Sent, row.ExpiresAt, row.Approver) = ("sent", Now, expires, desk.Member);
            row.Revision++;
        }
        else throw new ArgumentException("Choose send or discard.");
        Log(briefId, desk.Member, $"quote-{input.Action} {row.Number}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return input.Action == "discard" ? null : View(row, null);
    }

    public async Task<QuoteView> Decide(Guid client, Guid id, QuoteDecision input, CancellationToken ct)
    {
        var briefId = await db.Quotes.Where(q => q.Id == id && q.State != "draft" && db.Briefs.Any(b => b.Id == q.Brief && b.Owner == client))
            .Select(x => (Guid?)x.Brief).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
        if (input.Action is not ("accept" or "decline" or "change")) throw new ArgumentException("Choose accept, decline or request a change.");
        if (!input.Confirm) throw new ArgumentException("Confirm your decision.");
        var note = input.Note?.Trim();
        if (note?.Length > 1000 || input.Action == "change" && string.IsNullOrEmpty(note))
            throw new ArgumentException("Describe the change you need, in up to 1000 characters.");
        await using var transaction = await Lock(briefId, ct);
        var row = await db.Quotes.SingleAsync(x => x.Id == id, ct);
        var brief = await db.Briefs.SingleAsync(x => x.Id == briefId, ct);
        // A retried decision that already landed gets the same answer.
        if (input.Hash == row.Hash && (row.State, input.Action) is ("accepted", "accept") or ("declined", "decline"))
            return View(row, await db.Projects.Where(x => x.Quote == id).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct));
        if (row.Revision != input.Revision || row.Hash != input.Hash || row.State != "sent") throw new BriefConflict();
        if (Now >= row.ExpiresAt) throw new QuoteExpired();
        Guid? project = null;
        row.Revision++;
        row.ClientNote = string.IsNullOrEmpty(note) ? null : note;
        if (input.Action == "accept")
        {
            (row.State, row.Decided) = ("accepted", Now);
            project = Guid.NewGuid();
            db.Add(new ProjectRow { Id = project.Value, Brief = briefId, Quote = id, Client = client, Manager = brief.Assignee, Created = Now });
            brief.State = "accepted";
            brief.Message = null;
            brief.Revision++;
            brief.Updated = Now;
        }
        else if (input.Action == "decline") (row.State, row.Decided) = ("declined", Now);
        Log(briefId, client, $"quote-{input.Action} {row.Number} {row.Hash}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(row, project);
    }
}

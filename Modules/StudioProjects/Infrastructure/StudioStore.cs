using System.Text.Json;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

public sealed class StudioStore(StudioDb db, TimeProvider clock, IStudioScanner scanner)
{
    private sealed record Text(ServiceText En, ServiceText Bn);
    private DateTimeOffset Now => clock.GetUtcNow();

    private async Task<ServiceView[]> Services(bool drafts, CancellationToken ct)
    {
        var rows = await db.Services.AsNoTracking().ToDictionaryAsync(x => x.Kind, ct);
        return EnquiryPolicy.Types.Select(kind =>
        {
            if (!rows.TryGetValue(kind, out var row)) return DefaultServices.Of(kind);
            var text = JsonSerializer.Deserialize<Text>(row.Content)!;
            return new ServiceView(kind, row.Revision, text.En, text.Bn, row.Published);
        }).Where(x => drafts || x.Published).ToArray();
    }

    public async Task<StudioPage> Page(CancellationToken ct)
    {
        var services = await Services(false, ct);
        var shown = services.Select(x => x.Kind).ToArray();
        var samples = await db.Samples.AsNoTracking().Where(x => x.Published && shown.Contains(x.Service)).OrderBy(x => x.Title)
            .Take(30).Select(x => new PublicSample(x.Id, x.Service, x.Title, x.Summary, x.Link)).ToArrayAsync(ct);
        return new(services, samples);
    }

    public async Task<StudioContent> Content(CancellationToken ct) => new(await Services(true, ct),
        (await db.Samples.AsNoTracking().OrderBy(x => x.Title).Take(200).ToListAsync(ct))
        .Select(x => new SampleView(x.Id, new(x.Revision, x.Service, x.Title, x.Summary, x.Link, x.ApprovedBy, x.ApprovedOn,
            x.ApprovalReference, x.Published))).ToArray());

    private static bool Valid(ServiceText? text) => text is { Title.Length: > 0 and <= 80, Summary.Length: > 0 and <= 400 } &&
        !string.IsNullOrWhiteSpace(text.Title) && Lines(text.Examples) && Lines(text.Exclusions);
    private static bool Lines(string[]? lines) => lines is { Length: > 0 and <= 12 } &&
        lines.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 160);

    public async Task<ServiceView> SaveService(Guid actor, ServiceView input, CancellationToken ct)
    {
        if (!EnquiryPolicy.Types.Contains(input.Kind) || !Valid(input.En) || !Valid(input.Bn))
            throw new ArgumentException("Each language needs a title, summary, scope examples and exclusions.");
        var row = await db.Services.SingleOrDefaultAsync(x => x.Kind == input.Kind, ct);
        if ((row?.Revision ?? 0) != input.Revision) throw new BriefConflict();
        if (row == null) db.Add(row = new ServiceRow { Kind = input.Kind, Content = "" });
        row.Revision++;
        row.Content = JsonSerializer.Serialize(new Text(input.En, input.Bn));
        row.Published = input.Published;
        row.Actor = actor;
        await db.SaveChangesAsync(ct);
        return input with { Revision = row.Revision };
    }

    public async Task<SampleView> SaveSample(Guid actor, Guid id, SampleInput input, CancellationToken ct)
    {
        if (id == Guid.Empty || !EnquiryPolicy.Types.Contains(input.Service) ||
            string.IsNullOrWhiteSpace(input.Title) || input.Title.Length > 100 ||
            string.IsNullOrWhiteSpace(input.Summary) || input.Summary.Length > 600 ||
            input.ApprovedBy?.Length > 120 || input.ApprovalReference?.Length > 200 ||
            input.Link is { Length: > 0 } && !(input.Link.Length <= 300 &&
                Uri.TryCreate(input.Link, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps))
            throw new ArgumentException("Check the sample title, summary and HTTPS link.");
        var approved = !string.IsNullOrWhiteSpace(input.ApprovedBy) && !string.IsNullOrWhiteSpace(input.ApprovalReference) &&
            input.ApprovedOn <= DateOnly.FromDateTime(Now.UtcDateTime);
        if (input.Published && !approved)
            throw new ArgumentException("Record who approved this sample, when and where before publishing.");
        var row = await db.Samples.SingleOrDefaultAsync(x => x.Id == id, ct);
        if ((row?.Revision ?? 0) != input.Revision) throw new BriefConflict();
        if (row == null) db.Add(row = new SampleRow { Id = id, Service = "", Title = "", Summary = "" });
        row.Revision++;
        (row.Service, row.Title, row.Summary) = (input.Service, input.Title.Trim(), input.Summary.Trim());
        row.Link = string.IsNullOrWhiteSpace(input.Link) ? null : input.Link;
        (row.ApprovedBy, row.ApprovedOn, row.ApprovalReference) =
            (approved ? input.ApprovedBy : null, approved ? input.ApprovedOn : null, approved ? input.ApprovalReference : null);
        row.Published = input.Published;
        row.Actor = actor;
        await db.SaveChangesAsync(ct);
        return new(id, input with { Revision = row.Revision });
    }

    private static string Reference(Guid id) => "LM-" + id.ToString("N")[..10].ToUpperInvariant();
    private static Enquiry Read(BriefRow x) => new(x.ProjectType, x.Goal, x.Features, x.Currency, x.BudgetFrom, x.BudgetTo,
        x.TargetDate, x.ContactMethod, x.Contact);

    /// <summary>Contact details and files are shown only to the owner, a lead or the assigned project manager.</summary>
    private async Task<BriefView> View(BriefRow x, Guid member, bool full, CancellationToken ct)
    {
        var visible = full && x.State != "withdrawn";
        var files = visible ? await db.Files.Where(f => f.Brief == x.Id).OrderBy(f => f.Name)
            .Select(f => new BriefFile(f.Id, f.Name, f.Size, f.State)).ToArrayAsync(ct) : [];
        var enquiry = visible ? Read(x) : x.State == "withdrawn" ? null : Read(x) with { Contact = "", Features = "" };
        return new(x.Id, x.Revision, x.State, Reference(x.Id), enquiry, x.Message, x.Assignee != null, x.Assignee == member,
            x.Updated, x.Submitted, files);
    }

    private async Task<BriefRow> Owned(Guid owner, Guid id, CancellationToken ct) =>
        await db.Briefs.SingleOrDefaultAsync(x => x.Id == id && x.Owner == owner, ct) ?? throw new KeyNotFoundException();

    public async Task<BriefView[]> Mine(Guid owner, CancellationToken ct)
    {
        var rows = await db.Briefs.AsNoTracking().Where(x => x.Owner == owner).OrderByDescending(x => x.Updated).Take(50).ToListAsync(ct);
        var views = new List<BriefView>();
        foreach (var row in rows) views.Add(await View(row, owner, true, ct));
        return views.ToArray();
    }

    private void Log(BriefRow row, Guid actor, string action)
    {
        row.Revision++;
        row.Updated = Now;
        db.Add(new BriefEvent { Id = Guid.NewGuid(), Brief = row.Id, Actor = actor, Action = action, At = Now });
    }

    public async Task<BriefView> Save(Guid owner, Guid id, SaveBrief input, CancellationToken ct)
    {
        var e = input.Enquiry;
        if (id == Guid.Empty || e is null || !EnquiryPolicy.ValidDraft(e)) throw new ArgumentException("Check the lengths, choices and budget.");
        var row = await db.Briefs.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (row != null && row.Owner != owner) throw new KeyNotFoundException();
        // A retried save that already landed is answered with the stored draft.
        if (row != null && row.Revision != input.Revision && Read(row) == e) return await View(row, owner, true, ct);
        if (row == null)
        {
            if (input.Revision != 0) throw new BriefConflict();
            if (await db.Briefs.CountAsync(x => x.Owner == owner && x.State == "draft", ct) >= EnquiryPolicy.OpenDrafts)
                throw new BriefLimit("Send or withdraw a draft before starting another.");
            db.Add(row = new BriefRow
            {
                Id = id, Owner = owner, State = "draft", ProjectType = "", Goal = "", Features = "",
                Currency = "BDT", ContactMethod = "email", Contact = ""
            });
        }
        else if (row.Revision != input.Revision || !EnquiryPolicy.Editable(row.State)) throw new BriefConflict();
        (row.ProjectType, row.Goal, row.Features, row.Currency) = (e.ProjectType, e.Goal, e.Features, e.Currency);
        (row.BudgetFrom, row.BudgetTo, row.TargetDate, row.ContactMethod, row.Contact) =
            (e.BudgetFrom, e.BudgetTo, e.TargetDate, e.ContactMethod, e.Contact);
        Log(row, owner, "save");
        await db.SaveChangesAsync(ct);
        return await View(row, owner, true, ct);
    }

    public async Task<BriefView> Submit(Guid owner, Guid id, SubmitBrief input, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One sender at a time, so parallel retries cannot pass the daily limit.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"studio:" + owner}))", ct);
        var row = await Owned(owner, id, ct);
        if (row.State is "submitted" or "in-review") return await View(row, owner, true, ct);
        if (row.Revision != input.Revision || EnquiryPolicy.Next(row.State, "submit") is not { } next) throw new BriefConflict();
        if (!input.Consent) throw new ArgumentException("Agree to the use of these details before sending.");
        if (EnquiryPolicy.Missing(Read(row), DateOnly.FromDateTime(Now.UtcDateTime)) is { } missing) throw new ArgumentException(missing);
        var since = Now.AddDays(-1);
        if (row.Submitted == null && await db.Briefs.CountAsync(x => x.Owner == owner && x.Submitted > since, ct) >= EnquiryPolicy.SubmissionsPerDay)
            throw new BriefLimit("You have sent the most briefs allowed today. Try again tomorrow.");
        row.State = next;
        row.Submitted ??= Now;
        row.Consented = Now;
        row.Message = null;
        Log(row, owner, "submit");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await View(row, owner, true, ct);
    }

    public async Task<BriefView> Withdraw(Guid owner, Guid id, ReviseBrief input, CancellationToken ct)
    {
        var row = await Owned(owner, id, ct);
        if (row.State == "withdrawn") return await View(row, owner, true, ct);
        if (row.Revision != input.Revision || EnquiryPolicy.Next(row.State, "withdraw") is not { } next) throw new BriefConflict();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        row.State = next;
        // Withdrawal removes what the client gave us; only the reference and history remain.
        (row.Goal, row.Features, row.Contact, row.BudgetFrom, row.BudgetTo, row.TargetDate, row.Assignee, row.Message) =
            ("", "", "", null, null, null, null, null);
        Log(row, owner, "withdraw");
        await db.SaveChangesAsync(ct);
        await CloseQuotes(id, ct);
        await db.Files.Where(x => x.Brief == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return await View(row, owner, true, ct);
    }

    private async Task CloseQuotes(Guid brief, CancellationToken ct)
    {
        await db.Quotes.Where(x => x.Brief == brief && x.State == "sent")
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.State, "superseded").SetProperty(y => y.Revision, y => y.Revision + 1), ct);
        await db.Quotes.Where(x => x.Brief == brief && x.State == "draft").ExecuteDeleteAsync(ct);
    }

    public async Task<BriefView> Attach(Guid owner, Guid id, string name, string type, byte[] content, CancellationToken ct)
    {
        var row = await Owned(owner, id, ct);
        if (!EnquiryPolicy.Editable(row.State)) throw new BriefConflict();
        if (!EnquiryPolicy.FileAllowed(name, type, content)) throw new ArgumentException("Send a PDF, PNG or JPEG up to 5 MB.");
        var existing = await db.Files.Where(x => x.Brief == id).Select(x => new { x.Name, x.Size }).ToListAsync(ct);
        if (existing.Any(x => x.Name == name && x.Size == content.Length)) return await View(row, owner, true, ct);
        if (existing.Count >= EnquiryPolicy.FilesPerBrief) throw new BriefLimit("A brief can have five files.");
        var state = "quarantined";
        try
        {
            if (!await scanner.Clean(content, ct)) throw new ArgumentException("This file failed the safety check.");
            state = "clean";
        }
        catch (IOException) { }
        db.Add(new FileRow { Id = Guid.NewGuid(), Brief = id, Name = name, Type = type, Size = content.Length, State = state, Content = content });
        Log(row, owner, "attach");
        await db.SaveChangesAsync(ct);
        return await View(row, owner, true, ct);
    }

    public async Task<BriefView> Detach(Guid owner, Guid id, Guid file, CancellationToken ct)
    {
        var row = await Owned(owner, id, ct);
        if (!EnquiryPolicy.Editable(row.State)) throw new BriefConflict();
        if (await db.Files.Where(x => x.Brief == id && x.Id == file).ExecuteDeleteAsync(ct) > 0)
        {
            Log(row, owner, "detach");
            await db.SaveChangesAsync(ct);
        }
        return await View(row, owner, true, ct);
    }

    /// <summary>Drafts are private to their owner. A held file is never handed out.</summary>
    public async Task<StoredFile> Download(Guid member, Desk? desk, Guid id, Guid file, CancellationToken ct)
    {
        var row = await db.Briefs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        var staff = desk != null && row.State is not ("draft" or "withdrawn") && (desk.Lead || row.Assignee == desk.Member);
        if (row.Owner != member && !staff) throw new KeyNotFoundException();
        return await db.Files.Where(x => x.Brief == id && x.Id == file && x.State == "clean")
            .Select(x => new StoredFile(x.Name, x.Type, x.Content)).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
    }

    public async Task<BriefView[]> Queue(Desk desk, string? state, CancellationToken ct)
    {
        var query = db.Briefs.AsNoTracking().Where(x => x.State != "draft" && x.Submitted != null);
        if (!desk.Lead) query = query.Where(x => x.Assignee == desk.Member || x.Assignee == null && x.State != "withdrawn");
        if (!string.IsNullOrEmpty(state)) query = query.Where(x => x.State == state);
        var rows = await query.OrderBy(x => x.Assignee != null).ThenBy(x => x.Submitted).Take(100).ToListAsync(ct);
        var views = new List<BriefView>();
        foreach (var row in rows) views.Add(await View(row, desk.Member, desk.Lead || row.Assignee == desk.Member, ct));
        return views.ToArray();
    }

    /// <param name="assignee">The verified project manager a lead chose.</param>
    public async Task<BriefView> Triage(Desk desk, Guid id, TriageBrief input, Guid? assignee, CancellationToken ct)
    {
        var row = await db.Briefs.SingleOrDefaultAsync(x => x.Id == id && x.State != "draft", ct) ?? throw new KeyNotFoundException();
        if (!desk.Lead && row.Assignee != desk.Member && row.Assignee != null) throw new KeyNotFoundException();
        if (row.Revision != input.Revision || row.State is "withdrawn" or "declined" or "accepted") throw new BriefConflict();
        if (input.Action == "claim")
        {
            if (row.Assignee != null) throw new BriefConflict();
            row.Assignee = desk.Member;
        }
        else if (input.Action == "assign")
        {
            if (!desk.Lead) throw new UnauthorizedAccessException();
            row.Assignee = assignee ?? throw new ArgumentException("Choose a confirmed project manager.");
        }
        else
        {
            if (!desk.Lead && row.Assignee != desk.Member) throw new UnauthorizedAccessException();
            var message = input.Message?.Trim();
            if (input.Action is "ask" or "decline" && message is not { Length: > 0 and <= 1000 })
                throw new ArgumentException("Write a short message for the client.");
            row.State = EnquiryPolicy.Next(row.State, input.Action is "submit" or "withdraw" ? "" : input.Action) ?? throw new BriefConflict();
            row.Message = input.Action == "review" ? row.Message : message;
        }
        Log(row, desk.Member, input.Action);
        await db.SaveChangesAsync(ct);
        if (row.State == "declined") await CloseQuotes(id, ct);
        return await View(row, desk.Member, desk.Lead || row.Assignee == desk.Member, ct);
    }
}

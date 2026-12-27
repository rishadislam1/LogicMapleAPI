using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

public sealed class WorkspaceStore(StudioDb db, TimeProvider clock, IStudioScanner scanner)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    /// <summary>Filled once a change has committed.</summary>
    public ProjectEventOut? Published { get; private set; }
    private EventRow? pending;

    private static bool Staff(string role) => role is "lead" or "manager" or "developer";
    private static bool Runs(string role) => role is "lead" or "manager";

    internal static string? RoleOf(Person who, ProjectRow project, IEnumerable<MemberRow> members)
    {
        if (who.Lead) return "lead";
        if (who.Manager && project.Manager == who.Id) return "manager";
        var member = members.FirstOrDefault(x => x.Project == project.Id && x.Member == who.Id);
        if (who.Developer && member?.Role == "developer" && project.Closed == null) return "developer";
        if (project.Client == who.Id) return "client";
        return member?.Role == "collaborator" ? "collaborator" : null;
    }

    private async Task<(ProjectRow Project, string Role, List<MemberRow> Members)> Open(Person who, Guid id, CancellationToken ct)
    {
        var project = await db.Projects.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        var members = await db.Members.Where(x => x.Project == id).ToListAsync(ct);
        // Someone outside the project learns nothing, not even that it exists.
        return (project, RoleOf(who, project, members) ?? throw new KeyNotFoundException(), members);
    }

    /// <summary>One writer per project. Membership is read after the lock, so a removal takes effect at once.</summary>
    private async Task<(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction Transaction, ProjectRow Project, string Role, List<MemberRow> Members)>
        Write(Person who, Guid id, CancellationToken ct, bool evenClosed = false)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"project:" + id}))", ct);
        var (project, role, members) = await Open(who, id, ct);
        await Seed(project, ct);
        if (project.Closed != null && !evenClosed) throw new ArgumentException("This project is closed.");
        return (transaction, project, role, members);
    }

    private async Task<QuoteTerms> Terms(ProjectRow project, CancellationToken ct) =>
        JsonSerializer.Deserialize<QuoteTerms>(await db.Quotes.Where(x => x.Id == project.Quote).Select(x => x.Content).SingleAsync(ct))!;

    /// <summary>The accepted terms become the first milestones, each waiting for the one before it.</summary>
    private async Task Seed(ProjectRow project, CancellationToken ct)
    {
        if (await db.Milestones.AnyAsync(x => x.Project == project.Id, ct)) return;
        var terms = await Terms(project, ct);
        var position = 0;
        foreach (var item in terms.Milestones)
        {
            position++;
            db.Add(new MilestoneRow
            {
                Id = Guid.NewGuid(), Project = project.Id, Position = position, Title = item.Title, Amount = item.Amount,
                PaymentDue = item.PaymentDue, Target = item.PaymentDue < terms.Starts ? terms.Starts : item.PaymentDue,
                State = DeliveryPolicy.Planned, DependsOn = position == 1 ? [] : [position - 1], ReviewFiles = []
            });
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A project gets its milestones the first time anyone lists or opens it.</summary>
    private async Task Ensure(IReadOnlyCollection<ProjectRow> projects, CancellationToken ct)
    {
        var ids = projects.Select(x => x.Id).ToArray();
        var seeded = await db.Milestones.Where(x => ids.Contains(x.Project)).Select(x => x.Project).Distinct().ToListAsync(ct);
        foreach (var project in projects.Where(x => !seeded.Contains(x.Id)))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"project:" + project.Id}))", ct);
            await Seed(project, ct);
            await transaction.CommitAsync(ct);
        }
    }

    internal async Task Ensure(Guid id, CancellationToken ct) =>
        await Ensure([await db.Projects.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException()], ct);

    internal string Text(string? value, int most, bool required, string what) => Clean(value, most, required, what);

    internal async Task Record(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, ProjectRow project, Guid actor,
        string kind, string text, CancellationToken ct)
    {
        Log(project.Id, actor, kind, text);
        await Commit(transaction, project, await db.Members.Where(x => x.Project == project.Id).ToListAsync(ct), ct);
    }

    /// <summary>What was accepted, in words, with the issues still open at that moment.</summary>
    internal async Task<AcceptanceRow> Acceptance(Guid project, Guid? milestone, int version, string subject, string[] items, Guid actor,
        string? note, CancellationToken ct) => new()
        {
            Id = Guid.NewGuid(), Project = project, Milestone = milestone, Version = version, Actor = actor, Note = note, At = Now,
            Content = JsonSerializer.Serialize(new AcceptedContent(subject, items,
                await db.Issues.Where(x => x.Project == project && x.State == "open").Select(x => x.Title).ToArrayAsync(ct)))
        };

    private void Log(Guid project, Guid actor, string kind, string text, bool hidden = false) =>
        db.Add(pending = new EventRow
        {
            Id = Guid.NewGuid(), Project = project, Actor = actor, Kind = kind, Text = text, Internal = hidden, At = Now
        });

    private async Task Commit(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, ProjectRow project,
        List<MemberRow> members, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (pending == null) return;
        var staff = members.Where(x => x.Role == "developer").Select(x => x.Member);
        if (project.Manager is Guid manager) staff = staff.Append(manager);
        var watchers = staff.ToList();
        if (!pending.Internal) watchers.AddRange(members.Where(x => x.Role == "collaborator").Select(x => x.Member).Append(project.Client));
        var all = watchers.Distinct().ToArray();
        Published = new(project.Id, pending.Id, pending.Seq, pending.Internal, all, all.Where(x => x != pending.Actor).ToArray());
    }

    public async Task<ProjectSummary[]> Mine(Person who, CancellationToken ct)
    {
        var mine = db.Members.Where(x => x.Member == who.Id).Select(x => x.Project);
        var projects = await db.Projects.AsNoTracking()
            .Where(x => who.Lead || x.Client == who.Id || who.Manager && x.Manager == who.Id || mine.Contains(x.Id))
            .OrderByDescending(x => x.Created).Take(100).ToListAsync(ct);
        await Ensure(projects, ct);
        var ids = projects.Select(x => x.Id).ToArray();
        var members = await db.Members.AsNoTracking().Where(x => ids.Contains(x.Project)).ToListAsync(ct);
        var milestones = await db.Milestones.AsNoTracking().Where(x => ids.Contains(x.Project)).ToListAsync(ct);
        var result = new List<ProjectSummary>();
        foreach (var project in projects)
        {
            if (RoleOf(who, project, members) is not { } role) continue;
            var own = milestones.Where(x => x.Project == project.Id).ToArray();
            var open = own.Where(x => x.State != DeliveryPolicy.Done).ToArray();
            result.Add(new(project.Id, (await Terms(project, ct)).Title, "LM-" + project.Brief.ToString("N")[..10].ToUpperInvariant(),
                role, own.Length - open.Length, own.Length, open.Length == 0 ? null : open.Min(x => x.Target), open.Any(x => x.Target < Today)));
        }
        return result.ToArray();
    }

    public async Task<ProjectWorkspace> View(Person who, Guid id, CancellationToken ct)
    {
        var (project, role, members) = await Open(who, id, ct);
        await Ensure([project], ct);
        var staff = Staff(role);
        var terms = await Terms(project, ct);
        var milestones = await db.Milestones.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.Position).ToListAsync(ct);
        var done = milestones.Where(x => x.State == DeliveryPolicy.Done).Select(x => x.Position).ToHashSet();
        var files = await db.Deliverables.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.Name).ThenByDescending(x => x.Version)
            .Select(x => new DeliverableView(x.Id, x.Milestone, x.Name, x.Version, x.Size, x.State, x.Sha256, x.Note, x.Uploaded)).ToArrayAsync(ct);
        var messages = await db.Messages.AsNoTracking().Where(x => x.Project == id && (staff || !x.Internal))
            .OrderByDescending(x => x.At).Take(200).ToListAsync(ct);
        var changes = await db.Changes.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.Proposed).ToListAsync(ct);
        var timeline = await db.ProjectEvents.AsNoTracking().Where(x => x.Project == id && (staff || !x.Internal))
            .OrderByDescending(x => x.Seq).Take(100).ToListAsync(ct);
        var people = new List<MemberView> { new(project.Client, "client", null) };
        if (project.Manager is Guid manager) people.Add(new(manager, "manager", null));
        // Email labels are for the staff who run the project.
        people.AddRange(members.Select(x => new MemberView(x.Member, x.Role, staff ? x.Label : null)));
        string Author(MessageRow m) => m.Author == project.Client ? "client" : m.Author == project.Manager ? "manager" : m.AuthorRole;
        return new(id, terms.Title, "LM-" + project.Brief.ToString("N")[..10].ToUpperInvariant(), role, terms.Currency, terms.TaxPercent,
            terms.Revisions + changes.Where(x => x.State == "accepted").Sum(x => x.ExtraRevisions), project.RevisionsUsed,
            milestones.Select(x => new MilestoneView(x.Id, x.Position, x.Title, x.Amount, x.PaymentDue, x.Target, x.State, x.Revision,
                x.DependsOn, x.DependsOn.Any(d => !done.Contains(d)), x.ReviewNote, x.ReviewFiles)).ToArray(),
            files,
            messages.OrderBy(x => x.At).Select(x => new MessageView(x.Id, x.Milestone, Author(x), x.Author == who.Id, x.Internal, x.Text, x.At)).ToArray(),
            changes.Select(x => new ChangeView(x.Id, x.Title, x.Description, x.Amount, x.Tax, x.ExtraRevisions, x.Due, x.State, x.Hash,
                x.Proposed, x.Decided)).ToArray(),
            people.ToArray(),
            timeline.OrderBy(x => x.Seq).Select(x => new TimelineEntry(x.Seq, x.Kind, x.Text, x.Internal, x.At)).ToArray(),
            timeline.Count == 0 ? 0 : timeline.Max(x => x.Seq), project.Closed != null);
    }

    private static string Clean(string? text, int most, bool required, string what)
    {
        var value = text?.Trim() ?? "";
        if (value.Length > most || required && value.Length == 0 || value.Contains('\0')) throw new ArgumentException(what);
        if (DeliveryPolicy.LooksSecret(value))
            throw new ArgumentException("This looks like a password or key. Do not send secrets here; ask for a secure handover.");
        return value;
    }

    public async Task Say(Person who, Guid id, PostMessage input, CancellationToken ct)
    {
        var text = Clean(input.Text, 2000, true, "Write a message of up to 2000 characters.");
        var (transaction, project, role, members) = await Write(who, id, ct);
        await using var _ = transaction;
        if (input.Internal && !Staff(role)) throw new UnauthorizedAccessException();
        if (input.Id == Guid.Empty || input.Milestone is Guid m && !await db.Milestones.AnyAsync(x => x.Id == m && x.Project == id, ct))
            throw new ArgumentException("Choose a discussion in this project.");
        if (await db.Messages.SingleOrDefaultAsync(x => x.Id == input.Id, ct) is { } sent)
        {
            if (sent.Project != id || sent.Author != who.Id) throw new BriefConflict();
            return;
        }
        var since = Now.AddMinutes(-10);
        if (await db.Messages.CountAsync(x => x.Project == id && x.Author == who.Id && x.At > since, ct) >= 60)
            throw new BriefLimit("Too many messages. Wait a few minutes.");
        db.Add(new MessageRow
        {
            Id = input.Id, Project = id, Milestone = input.Milestone, Author = who.Id, AuthorRole = role, Internal = input.Internal,
            Text = text, At = Now
        });
        Log(id, who.Id, "message", input.Internal ? "Internal note added" : "New message", input.Internal);
        await Commit(transaction, project, members, ct);
    }

    public async Task Step(Person who, Guid id, Guid milestoneId, MilestoneStep input, CancellationToken ct)
    {
        var note = Clean(input.Note, 1000, input.Action is "review" or "changes", "Add a short note of up to 1000 characters.");
        var (transaction, project, role, members) = await Write(who, id, ct);
        await using var _ = transaction;
        var row = await db.Milestones.SingleOrDefaultAsync(x => x.Id == milestoneId && x.Project == id, ct) ?? throw new KeyNotFoundException();
        if (row.Revision != input.Revision) throw new BriefConflict();
        if (input.Action == "plan")
        {
            if (!Runs(role)) throw new UnauthorizedAccessException();
            var depends = input.DependsOn ?? row.DependsOn;
            if (row.State == DeliveryPolicy.Done || input.Target is not { } target || !DeliveryPolicy.ValidDependencies(row.Position, depends))
                throw new ArgumentException("Set a date and depend only on earlier milestones.");
            (row.Target, row.DependsOn) = (target, depends);
            Log(id, who.Id, "planned", $"Plan updated for {row.Position}. {row.Title}");
        }
        else
        {
            // Only the client answers a review; only the team starts work or asks for one.
            var client = input.Action is "approve" or "changes";
            if (client ? role != "client" : !Staff(role)) throw new UnauthorizedAccessException();
            var next = DeliveryPolicy.Next(row.State, input.Action) ?? throw new BriefConflict();
            var waiting = await db.Milestones.AnyAsync(x => x.Project == id && row.DependsOn.Contains(x.Position) && x.State != DeliveryPolicy.Done, ct);
            if (!client && waiting) throw new ArgumentException("Finish the milestones this one depends on first.");
            if (client && !input.Confirm) throw new ArgumentException("Confirm your decision.");
            if (input.Action == "changes")
            {
                var extra = await db.Changes.Where(x => x.Project == id && x.State == "accepted").SumAsync(x => (int?)x.ExtraRevisions, ct) ?? 0;
                if (project.RevisionsUsed >= (await Terms(project, ct)).Revisions + extra)
                    throw new ArgumentException("The included revision rounds are used. More work needs a priced change you accept.");
                project.RevisionsUsed++;
            }
            if (input.Action == "review")
            {
                // The review names exact versions. A later upload is a new version outside it.
                var latest = await db.Deliverables.Where(x => x.Milestone == milestoneId)
                    .Select(x => new { x.Id, x.Name, x.Version, x.State }).ToListAsync(ct);
                var chosen = latest.GroupBy(x => x.Name).Select(g => g.MaxBy(x => x.Version)!).ToArray();
                if (chosen.Any(x => x.State != "clean")) throw new ArgumentException("A newest file is still held by the scanner.");
                (row.ReviewNote, row.ReviewFiles) = (note, chosen.Select(x => x.Id).ToArray());
            }
            row.State = next;
            if (input.Action == "approve")
            {
                var files = await db.Deliverables.Where(x => row.ReviewFiles.Contains(x.Id)).OrderBy(x => x.Name)
                    .Select(x => x.Name + " v" + x.Version + " " + x.Sha256).ToArrayAsync(ct);
                db.Add(await Acceptance(id, row.Id, await db.Acceptances.CountAsync(x => x.Milestone == row.Id, ct) + 1,
                    $"{row.Position}. {row.Title}", files, who.Id, note.Length == 0 ? null : note, ct));
            }
            var what = input.Action switch
            {
                "start" => "Work started", "review" => "Review requested", "approve" => "Approved by the client", _ => "Changes requested"
            };
            Log(id, who.Id, input.Action, $"{what}: {row.Position}. {row.Title}" + (input.Action == "changes" ? " — " + note : ""));
        }
        row.Revision++;
        await Commit(transaction, project, members, ct);
    }

    public async Task Upload(Person who, Guid id, Guid milestoneId, string name, string type, byte[] content, string? note, CancellationToken ct)
    {
        if (!DeliveryPolicy.FileAllowed(name, type, content)) throw new ArgumentException("Send a PDF, PNG, JPEG or ZIP up to 10 MB.");
        var label = Clean(note, 300, false, "Keep the note under 300 characters.");
        Clean(name, 128, true, "Check the file name.");
        // Scan before taking the project lock.
        var state = "quarantined";
        try
        {
            if (!await scanner.Clean(content, ct)) throw new ArgumentException("This file failed the safety check.");
            state = "clean";
        }
        catch (IOException) { }
        var (transaction, project, role, members) = await Write(who, id, ct);
        await using var _ = transaction;
        if (!Staff(role)) throw new UnauthorizedAccessException();
        var row = await db.Milestones.SingleOrDefaultAsync(x => x.Id == milestoneId && x.Project == id, ct) ?? throw new KeyNotFoundException();
        var sha = Convert.ToHexStringLower(SHA256.HashData(content));
        var newest = await db.Deliverables.Where(x => x.Milestone == milestoneId && x.Name == name)
            .OrderByDescending(x => x.Version).Select(x => new { x.Version, x.Sha256, x.State }).FirstOrDefaultAsync(ct);
        // A retried upload of the same bytes is the same version.
        if (newest?.Sha256 == sha && newest.State == state) return;
        if (newest?.Version >= DeliveryPolicy.VersionsPerName ||
            await db.Deliverables.CountAsync(x => x.Milestone == milestoneId, ct) >= DeliveryPolicy.FilesPerMilestone)
            throw new BriefLimit("This milestone has reached its file limit.");
        var version = (newest?.Version ?? 0) + 1;
        db.Add(new DeliverableRow
        {
            Id = Guid.NewGuid(), Project = id, Milestone = milestoneId, Name = name, Type = type, Version = version, Size = content.Length,
            Sha256 = sha, State = state, Note = label.Length == 0 ? null : label, Content = content, Uploader = who.Id, Uploaded = Now
        });
        Log(id, who.Id, "file", $"{name} version {version} added to {row.Position}. {row.Title}");
        await Commit(transaction, project, members, ct);
    }

    public async Task<StoredFile> Download(Person who, Guid id, Guid file, CancellationToken ct)
    {
        await Open(who, id, ct);
        return await db.Deliverables.Where(x => x.Project == id && x.Id == file && x.State == "clean")
            .Select(x => new StoredFile(x.Name, x.Type, x.Content)).SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException();
    }

    public async Task Propose(Person who, Guid id, ProposeChange input, CancellationToken ct)
    {
        var title = Clean(input.Title, 120, true, "Give the change a title.");
        var description = Clean(input.Description, 2000, true, "Describe the change.");
        if (input.Id == Guid.Empty || input.Amount is < 0 or > 1_000_000_000m || decimal.Round(input.Amount, 2) != input.Amount ||
            input.ExtraRevisions is < 0 or > 20 || input.Due < Today)
            throw new ArgumentException("Check the price, revision rounds and date.");
        var (transaction, project, role, members) = await Write(who, id, ct);
        await using var _ = transaction;
        if (!Runs(role)) throw new UnauthorizedAccessException();
        if (await db.Changes.AnyAsync(x => x.Id == input.Id, ct)) return;
        var tax = QuotePolicy.TaxOn(input.Amount, (await Terms(project, ct)).TaxPercent);
        var content = JsonSerializer.Serialize(new { title, description, input.Amount, tax, input.ExtraRevisions, input.Due });
        db.Add(new ChangeRow
        {
            Id = input.Id, Project = id, Title = title, Description = description, Amount = input.Amount, Tax = tax,
            ExtraRevisions = input.ExtraRevisions, Due = input.Due, State = "proposed", Proposed = Now,
            Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))
        });
        Log(id, who.Id, "change-proposed", "Change proposed: " + title);
        await Commit(transaction, project, members, ct);
    }

    public async Task Decide(Person who, Guid id, Guid changeId, DecideChange input, CancellationToken ct)
    {
        if (!input.Confirm) throw new ArgumentException("Confirm your decision.");
        var (transaction, project, role, members) = await Write(who, id, ct);
        await using var _ = transaction;
        if (role != "client") throw new UnauthorizedAccessException();
        var row = await db.Changes.SingleOrDefaultAsync(x => x.Id == changeId && x.Project == id, ct) ?? throw new KeyNotFoundException();
        var state = input.Accept ? "accepted" : "declined";
        if (row.State == state && row.Hash == input.Hash) return;
        if (row.State != "proposed" || row.Hash != input.Hash) throw new BriefConflict();
        (row.State, row.Decided) = (state, Now);
        // Accepted extra price or scope becomes its own milestone; agreed ones are never edited.
        if (input.Accept)
        {
            var position = await db.Milestones.Where(x => x.Project == id).MaxAsync(x => x.Position, ct) + 1;
            db.Add(new MilestoneRow
            {
                Id = Guid.NewGuid(), Project = id, Position = position, Title = row.Title, Amount = row.Amount, PaymentDue = row.Due,
                Target = row.Due, State = DeliveryPolicy.Planned, DependsOn = [], ReviewFiles = []
            });
        }
        Log(id, who.Id, "change-" + state, $"Change {state}: {row.Title}");
        await Commit(transaction, project, members, ct);
    }

    /// <summary>The manager or a lead adds people. Only a lead changes who manages.</summary>
    public async Task SetMember(Person who, Guid id, Guid member, string role, string? label, bool remove, CancellationToken ct)
    {
        var (transaction, project, mine, members) = await Write(who, id, ct, remove);
        await using var _ = transaction;
        if (!Runs(mine) || role == "manager" && mine != "lead") throw new UnauthorizedAccessException();
        if (role == "manager")
        {
            project.Manager = remove ? null : member;
        }
        else
        {
            if (role is not ("developer" or "collaborator") || member == project.Client) throw new ArgumentException("Choose a developer or a client colleague.");
            var row = members.SingleOrDefault(x => x.Member == member);
            if (remove)
            {
                if (row == null) return;
                db.Remove(row);
                members.Remove(row);
            }
            else if (row != null) (row.Role, row.Label) = (role, label);
            else
            {
                if (members.Count >= DeliveryPolicy.Collaborators) throw new BriefLimit("This project has its most collaborators.");
                members.Add(row = new MemberRow { Project = id, Member = member, Role = role, Label = label });
                db.Add(row);
            }
        }
        Log(id, who.Id, "members", (remove ? "Removed a " : "Added a ") + role, true);
        await Commit(transaction, project, members, ct);
    }

    /// <summary>Open milestones the person works on, soonest first. Clients have no work list.</summary>
    public async Task<WorkItem[]> Work(Person who, bool late, CancellationToken ct)
    {
        if (!who.Lead && !who.Manager && !who.Developer) throw new UnauthorizedAccessException();
        var developing = db.Members.Where(x => x.Member == who.Id && x.Role == "developer").Select(x => x.Project);
        var projects = await db.Projects.AsNoTracking()
            .Where(x => who.Lead || who.Manager && x.Manager == who.Id || who.Developer && developing.Contains(x.Id)).Take(200).ToListAsync(ct);
        await Ensure(projects, ct);
        var ids = projects.Select(x => x.Id).ToArray();
        var members = await db.Members.AsNoTracking().Where(x => ids.Contains(x.Project) && x.Role == "developer").ToListAsync(ct);
        var all = await db.Milestones.AsNoTracking().Where(x => ids.Contains(x.Project)).ToListAsync(ct);
        var titles = new Dictionary<Guid, string>();
        foreach (var project in projects) titles[project.Id] = (await Terms(project, ct)).Title;
        var today = Today;
        return all.Where(x => x.State != DeliveryPolicy.Done && (!late || x.Target < today)).OrderBy(x => x.Target).ThenBy(x => x.Position)
            .Select(x => new WorkItem(x.Project, titles[x.Project], x.Id, x.Title, x.Target, x.State, x.Target < today,
                x.DependsOn.Any(d => all.Any(y => y.Project == x.Project && y.Position == d && y.State != DeliveryPolicy.Done)),
                members.Where(m => m.Project == x.Project).Select(m => m.Label ?? "developer").ToArray()))
            .ToArray();
    }

    /// <summary>Whether this person may watch the project live.</summary>
    public async Task<bool> Watches(Person who, Guid id, CancellationToken ct)
    {
        try { await Open(who, id, ct); return true; }
        catch (KeyNotFoundException) { return false; }
    }
}

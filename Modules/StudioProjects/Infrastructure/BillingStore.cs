using System.Text.Json;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

/// <summary>Studio invoices, payments, handover and closure. Separate from retail orders; only the gateway is shared.</summary>
public sealed class BillingStore(StudioDb db, TimeProvider clock, IStudioPayments gateway, WorkspaceStore workspace)
{
    private DateTimeOffset Now => clock.GetUtcNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
    private static string Token(Guid id) => id.ToString("N")[..30];
    private static bool Money(string role) => role is "client" or "manager" or "lead" or "finance";
    private static bool Settles(string role) => role is "lead" or "finance";
    private static bool Team(string role) => role is "lead" or "manager" or "developer";
    private static bool Counts(ChargeRow x) => x.Bank != null && x.State is "paid" or "disputed";

    public ProjectEventOut? Published => workspace.Published;

    private async Task<(ProjectRow Project, string Role)> Open(Person who, Guid id, CancellationToken ct)
    {
        var project = await db.Projects.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
        var members = await db.Members.Where(x => x.Project == id).ToListAsync(ct);
        // Finance reaches the money of any project, and nothing else in it.
        var role = WorkspaceStore.RoleOf(who, project, members) ?? (who.Finance ? "finance" : throw new KeyNotFoundException());
        return (project, who.Finance && role != "client" && role != "lead" ? "finance" : role);
    }

    private async Task<QuoteTerms> Terms(ProjectRow project, CancellationToken ct) =>
        JsonSerializer.Deserialize<QuoteTerms>(await db.Quotes.Where(x => x.Id == project.Quote).Select(x => x.Content).SingleAsync(ct))!;

    /// <summary>Runs one change under the project lock and records it in the project history.</summary>
    private async Task Change(Person who, Guid id, Func<ProjectRow, string, Task<(string Kind, string Text)?>> work, CancellationToken ct)
    {
        await workspace.Ensure(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"project:" + id}))", ct);
        var (project, role) = await Open(who, id, ct);
        if (await work(project, role) is not { } done) return;
        await workspace.Record(transaction, project, who.Id, done.Kind, done.Text, ct);
    }

    private decimal TaxFor(QuoteTerms terms, MilestoneRow milestone) =>
        milestone.Position <= terms.Milestones.Length
            ? BillingPolicy.Tax(terms.Milestones.Select(x => x.Amount).ToArray(), milestone.Position, terms.Tax, terms.TaxPercent)
            : QuotePolicy.TaxOn(milestone.Amount, terms.TaxPercent);

    private void Note(Guid project, Guid invoice, Guid? charge, string kind, decimal amount, Guid? actor, string? note = null, Guid? key = null) =>
        db.Add(new MoneyRow
        {
            Id = key ?? Guid.NewGuid(), Project = project, Invoice = invoice, Charge = charge, Kind = kind, Amount = amount,
            Actor = actor, Note = note, At = Now
        });

    private async Task<InvoiceView[]> Invoices(Guid project, bool client, CancellationToken ct)
    {
        var invoices = await db.Invoices.AsNoTracking().Where(x => x.Project == project).OrderBy(x => x.Number).ToListAsync(ct);
        var charges = await db.Charges.AsNoTracking().Where(x => x.Project == project).OrderBy(x => x.Created).ToListAsync(ct);
        var refunds = await db.Refunds.AsNoTracking().Where(x => x.Project == project).OrderBy(x => x.Created).ToListAsync(ct);
        var titles = await db.Milestones.AsNoTracking().Where(x => x.Project == project).ToDictionaryAsync(x => x.Id, x => x.Title, ct);
        return invoices.Select(invoice =>
        {
            var own = charges.Where(x => x.Invoice == invoice.Id).ToArray();
            var ids = own.Select(x => x.Id).ToHashSet();
            var paid = own.Where(Counts).Sum(x => x.Amount);
            var refunded = refunds.Where(x => ids.Contains(x.Charge) && x.State == "refunded").Sum(x => x.Amount);
            var (outstanding, credit, state) = BillingPolicy.Balance(invoice.Total, paid, refunded);
            if (own.Any(x => x.State == "disputed")) state = "disputed";
            return new InvoiceView(invoice.Id, "LM-INV-" + invoice.Number.ToString("D5"), invoice.Milestone, titles[invoice.Milestone],
                invoice.Amount, invoice.Tax, invoice.Total, invoice.Due, invoice.Issued, paid, refunded, outstanding, credit, state,
                outstanding > 0 && invoice.Due < Today,
                own.Select(c => new PaymentLine(c.Id, c.Amount, c.State,
                    client && c.State == "pending" && c.Gateway == gateway.Name ? c.Redirect : null, c.Created, c.Paid,
                    refunds.Where(r => r.Charge == c.Id).Select(r => new RefundView(r.Id, r.Amount, r.State, r.Reason, r.Created)).ToArray()))
                    .ToArray());
        }).ToArray();
    }

    public async Task<ProjectAccount> View(Person who, Guid id, CancellationToken ct)
    {
        var (project, role) = await Open(who, id, ct);
        await workspace.Ensure(id, ct);
        var terms = await Terms(project, ct);
        var money = Money(role);
        var invoices = money ? await Invoices(id, role == "client", ct) : [];
        var milestones = await db.Milestones.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.Position).ToListAsync(ct);
        var ready = money && role != "client"
            ? milestones.Where(m => invoices.All(i => i.Milestone != m.Id))
                .Select(m => new Invoiceable(m.Id, m.Title, m.Amount + TaxFor(terms, m), m.PaymentDue)).ToArray()
            : [];
        var history = money
            ? await db.MoneyHistory.AsNoTracking().Where(x => x.Project == id).OrderByDescending(x => x.At).Take(200)
                .Select(x => new MoneyEvent(x.Invoice, x.Charge, x.Kind, x.Amount, x.Note, x.At)).ToArrayAsync(ct)
            : [];
        var work = role != "finance";
        var items = work ? await db.Handover.AsNoTracking().Where(x => x.Project == id).ToListAsync(ct) : [];
        var issues = work ? await db.Issues.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.Opened).ToListAsync(ct) : [];
        var accepted = work ? await db.Acceptances.AsNoTracking().Where(x => x.Project == id).OrderBy(x => x.At).ToListAsync(ct) : [];
        var handover = work
            ? BillingPolicy.Handover.Select(key => items.SingleOrDefault(x => x.Key == key) is { } row
                ? new HandoverItem(key, row.State, row.Note) : new HandoverItem(key, "pending", null)).ToArray()
            : [];
        return new(id, terms.Title, "LM-" + project.Brief.ToString("N")[..10].ToUpperInvariant(), role, terms.Currency, gateway.Name,
            terms.HandoverAfterPayment, invoices, ready, history, project.HandoverVersion, handover, project.SupportStarts,
            project.SupportEnds,
            issues.Select(x => new IssueView(x.Id, x.Title, x.State, x.Resolution, x.Opened, x.Resolved)).ToArray(),
            accepted.Select(x =>
            {
                var content = JsonSerializer.Deserialize<AcceptedContent>(x.Content)!;
                return new AcceptedVersion(content.Subject, x.Version, content.Items, content.OpenIssues, x.Note, x.At);
            }).ToArray(),
            work && handover.All(x => x.State != "pending") && milestones.All(x => x.State == DeliveryPolicy.Done) &&
                accepted.All(x => x.Milestone != null || x.Version != project.HandoverVersion),
            project.Closed, project.CloseNote, project.Purged);
    }

    /// <summary>An invoice copies an agreed milestone: its amount, tax and payment date.</summary>
    public Task Raise(Person who, Guid id, RaiseInvoice input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (role is not ("manager" or "lead" or "finance")) throw new UnauthorizedAccessException();
        if (await db.Invoices.AnyAsync(x => x.Project == id && x.Milestone == input.Milestone, ct)) return null;
        var milestone = await db.Milestones.SingleOrDefaultAsync(x => x.Id == input.Milestone && x.Project == id, ct)
            ?? throw new KeyNotFoundException();
        var terms = await Terms(project, ct);
        var tax = TaxFor(terms, milestone);
        var invoice = new InvoiceRow
        {
            Id = Guid.NewGuid(), Project = id, Milestone = milestone.Id, Amount = milestone.Amount, Tax = tax,
            Total = milestone.Amount + tax, Due = milestone.PaymentDue, IssuedBy = who.Id, Issued = Now
        };
        db.Add(invoice);
        Note(id, invoice.Id, null, "issued", invoice.Total, who.Id);
        return ("invoice", "Invoice issued for " + milestone.Title);
    }, ct);

    /// <summary>The client pays all or part of what is outstanding. One attempt is open at a time.</summary>
    public Task Pay(Person who, Guid id, Guid invoiceId, StartPayment input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (role != "client") throw new UnauthorizedAccessException();
        if (input.Key == Guid.Empty) throw new ArgumentException("Missing operation ID.");
        if (await db.Charges.SingleOrDefaultAsync(x => x.Id == input.Key, ct) is { } same)
        {
            if (same.Invoice != invoiceId || same.Amount != input.Amount) throw new BriefConflict();
            return null;
        }
        var invoice = (await Invoices(id, false, ct)).SingleOrDefault(x => x.Id == invoiceId) ?? throw new KeyNotFoundException();
        if (invoice.Payments.Any(x => x.State == "pending")) throw new BriefConflict();
        if (input.Amount <= 0 || input.Amount > invoice.Outstanding || decimal.Round(input.Amount, 2) != input.Amount)
            throw new ArgumentException("Pay an amount up to what is outstanding.");
        var charge = new StudioCharge(input.Key, Token(input.Key), input.Amount, (await Terms(project, ct)).Currency);
        var session = await gateway.Start(charge, ct);
        db.Add(new ChargeRow
        {
            Id = input.Key, Project = id, Invoice = invoiceId, Amount = input.Amount, Currency = charge.Currency, Gateway = gateway.Name,
            Transaction = charge.Transaction, Session = session.Session, Redirect = session.Redirect, State = "pending", Created = Now
        });
        Note(id, invoiceId, input.Key, "started", input.Amount, who.Id);
        return ("payment", "Payment started for " + invoice.Number);
    }, ct);

    public async Task Act(Person who, Guid id, Guid chargeId, PaymentAction input, CancellationToken ct)
    {
        await Decide(who, id, chargeId, input, ct);
        // The request is stored before the provider is asked, so a lost answer can be checked again.
        if (input.Action != "refund") return;
        await Change(who, id, async (_, _) =>
            await FinishRefund(await db.Charges.SingleAsync(x => x.Id == chargeId && x.Project == id, ct), who.Id, ct), ct);
    }

    private Task Decide(Person who, Guid id, Guid chargeId, PaymentAction input, CancellationToken ct) => Change(who, id, async (_, role) =>
    {
        if (input.Key == Guid.Empty) throw new ArgumentException("Missing operation ID.");
        if (!Money(role) || role == "manager") throw new UnauthorizedAccessException();
        var charge = await db.Charges.SingleOrDefaultAsync(x => x.Id == chargeId && x.Project == id, ct) ?? throw new KeyNotFoundException();
        if (await db.MoneyHistory.AnyAsync(x => x.Id == input.Key, ct)) return null;
        var reason = workspace.Text(input.Note, 500, input.Action is "refund" or "dispute" or "won" or "lost", "Give a short reason.");
        switch (input.Action)
        {
            case "success" or "failure" or "cancel":
                if (gateway.Name != "simulator" || role != "client") throw new UnauthorizedAccessException();
                if (charge.Bank != null) return null;
                if (charge.Simulated != "paid")
                    charge.Simulated = input.Action switch { "failure" => "failed", "cancel" => "cancelled", _ => "paid" };
                return await Settle(charge, null, who.Id, input.Key, ct);
            case "check":
                if (charge.Bank == null) return await Settle(charge, null, who.Id, input.Key, ct);
                return await FinishRefund(charge, who.Id, ct);
            case "abandon":
                // Money that still arrives for an abandoned attempt is recorded when the provider confirms it.
                if (role != "client" || charge.State != "pending") throw new BriefConflict();
                charge.State = "cancelled";
                Note(id, charge.Invoice, charge.Id, "abandoned", charge.Amount, who.Id, key: input.Key);
                return ("payment", "A payment attempt was abandoned");
            case "refund":
                if (!Settles(role)) throw new UnauthorizedAccessException();
                if (charge.State != "paid") throw new BriefConflict();
                var refunds = await db.Refunds.Where(x => x.Charge == chargeId).ToListAsync(ct);
                if (refunds.Any(x => x.State is "requested" or "processing")) throw new BriefConflict();
                var available = charge.Amount - refunds.Where(x => x.State == "refunded").Sum(x => x.Amount);
                var amount = input.Amount ?? available;
                if (amount <= 0 || amount > available || decimal.Round(amount, 2) != amount)
                    throw new ArgumentException("Refund up to what is left of this payment.");
                var refund = new RefundRecord
                {
                    Id = input.Key, Project = id, Charge = chargeId, Amount = amount, Reason = reason, State = "requested",
                    Actor = who.Id, Created = Now
                };
                db.Add(refund);
                Note(id, charge.Invoice, charge.Id, "refund-requested", amount, who.Id, reason, input.Key);
                return ("refund", "A refund was requested");
            case "dispute" or "won" or "lost":
                if (!Settles(role)) throw new UnauthorizedAccessException();
                if (input.Action == "dispute" ? charge.State != "paid" : charge.State != "disputed") throw new BriefConflict();
                charge.State = input.Action switch { "dispute" => "disputed", "won" => "paid", _ => "chargeback" };
                Note(id, charge.Invoice, charge.Id, input.Action == "dispute" ? "disputed" : "dispute-" + input.Action, charge.Amount,
                    who.Id, reason, input.Key);
                return ("dispute", input.Action == "dispute" ? "A payment is disputed" : "A payment dispute was closed");
            default:
                throw new ArgumentException("Unknown action.");
        }
    }, ct);

    /// <summary>Only the provider's answer marks money received. Repeated events change nothing.</summary>
    private async Task<(string, string)?> Settle(ChargeRow charge, string? validation, Guid? actor, Guid key, CancellationToken ct)
    {
        if (charge.Bank != null) return null;
        if (charge.Gateway != gateway.Name) throw new BriefConflict();
        var result = await gateway.Verify(new(charge.Id, charge.Transaction, charge.Amount, charge.Currency), validation, charge.Simulated, ct);
        if (result.Transaction != charge.Transaction || result.Amount != charge.Amount || result.Currency != charge.Currency ||
            result.State is not ("pending" or "paid" or "failed" or "cancelled") ||
            result.State == "paid" && string.IsNullOrWhiteSpace(result.Bank))
            throw new ArgumentException("The provider's answer did not match this payment.");
        if (result.State == "pending" || result.State == charge.State) return null;
        charge.State = result.State;
        if (result.State == "paid") (charge.Bank, charge.Paid) = (result.Bank, Now);
        Note(charge.Project, charge.Invoice, charge.Id, result.State == "paid" ? "received" : result.State, charge.Amount, actor, key: key);
        return ("payment", result.State == "paid" ? "Payment received" : "A payment did not complete");
    }

    private async Task<(string, string)?> FinishRefund(ChargeRow charge, Guid actor, CancellationToken ct)
    {
        var refund = await db.Refunds.SingleOrDefaultAsync(x => x.Charge == charge.Id && (x.State == "requested" || x.State == "processing"), ct);
        if (refund == null) return null;
        var result = await gateway.Refund(new(charge.Id, charge.Transaction, charge.Amount, charge.Currency), charge.Bank!,
            Token(refund.Id), refund.Amount, refund.Reference, ct);
        if (result.State == refund.State) return null;
        if (string.IsNullOrWhiteSpace(result.Reference) || result.State is not ("refunded" or "processing" or "cancelled"))
            throw new ArgumentException("The provider's answer did not match this refund.");
        (refund.Reference, refund.State) = (result.Reference, result.State);
        Note(charge.Project, charge.Invoice, charge.Id, "refund-" + result.State, refund.Amount, actor);
        return ("refund", "Refund " + result.State);
    }

    /// <summary>The provider's own notification. Unknown identifiers are not Studio payments.</summary>
    public async Task<bool> Notify(Guid chargeId, string validation, CancellationToken ct)
    {
        if (await db.Charges.AsNoTracking().Where(x => x.Id == chargeId).Select(x => (Guid?)x.Project).SingleOrDefaultAsync(ct) is not Guid id)
            return false;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"project:" + id}))", ct);
        var charge = await db.Charges.SingleAsync(x => x.Id == chargeId, ct);
        if (await Settle(charge, validation, null, Guid.NewGuid(), ct) is { } done)
            await workspace.Record(transaction, await db.Projects.SingleAsync(x => x.Id == id, ct), Guid.Empty, done.Item1, done.Item2, ct);
        return true;
    }

    public Task<Guid?> ProjectOf(Guid chargeId, CancellationToken ct) =>
        db.Charges.AsNoTracking().Where(x => x.Id == chargeId).Select(x => (Guid?)x.Project).SingleOrDefaultAsync(ct);

    public Task Hand(Person who, Guid id, string key, HandoverStep input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (!BillingPolicy.Handover.Contains(key)) throw new KeyNotFoundException();
        var client = input.State is "confirmed" or "not-received";
        if (client ? role != "client" : !Team(role)) throw new UnauthorizedAccessException();
        if (input.Version != project.HandoverVersion) throw new BriefConflict();
        if (project.Closed != null) throw new ArgumentException("This project is closed.");
        var note = workspace.Text(input.Note, 1000, input.State is "not-applicable" or "not-received", "Add a short note.");
        var row = await db.Handover.SingleOrDefaultAsync(x => x.Project == id && x.Key == key, ct);
        if (client)
        {
            if (row?.State is not ("delivered" or "confirmed")) throw new BriefConflict();
            row.State = input.State == "confirmed" ? "confirmed" : "pending";
        }
        else
        {
            if (input.State is not ("pending" or "delivered" or "not-applicable")) throw new ArgumentException("Unknown state.");
            // Only a release condition the client accepted can hold anything back.
            if (input.State == "delivered" && BillingPolicy.Access.Contains(key) && (await Terms(project, ct)).HandoverAfterPayment)
            {
                var milestones = await db.Milestones.CountAsync(x => x.Project == id, ct);
                var invoices = await Invoices(id, false, ct);
                if (invoices.Length < milestones || invoices.Any(x => x.Outstanding > 0 || x.State == "disputed"))
                    throw new ArgumentException("The accepted quote releases this only after full payment.");
            }
            if (row == null) db.Add(row = new HandoverRow { Project = id, Key = key, State = input.State });
            row.State = input.State;
            if (key == "support" && input.State == "delivered")
            {
                if (input.SupportStarts is not { } starts || input.SupportEnds is not { } ends || ends < starts)
                    throw new ArgumentException("Give the support period's start and end dates.");
                (project.SupportStarts, project.SupportEnds) = (starts, ends);
            }
        }
        if (note.Length > 0) row.Note = note;
        // A decision is always about one numbered version of the checklist.
        project.HandoverVersion++;
        return ("handover", $"Handover {key}: {row.State}");
    }, ct);

    public Task Accept(Person who, Guid id, AcceptHandover input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (role != "client") throw new UnauthorizedAccessException();
        if (!input.Confirm) throw new ArgumentException("Confirm your decision.");
        if (input.Version != project.HandoverVersion) throw new BriefConflict();
        if (await db.Acceptances.AnyAsync(x => x.Project == id && x.Milestone == null && x.Version == input.Version, ct)) return null;
        var items = await db.Handover.Where(x => x.Project == id).ToListAsync(ct);
        if (BillingPolicy.Handover.Any(key => items.All(x => x.Key != key || x.State == "pending")) ||
            await db.Milestones.AnyAsync(x => x.Project == id && x.State != DeliveryPolicy.Done, ct))
            throw new ArgumentException("Every milestone must be approved and every handover item answered first.");
        var note = workspace.Text(input.Note, 1000, false, "Keep the note under 1000 characters.");
        db.Add(await workspace.Acceptance(id, null, input.Version, "Handover",
            BillingPolicy.Handover.Select(key => key + ": " + items.Single(x => x.Key == key).State).ToArray(), who.Id,
            note.Length == 0 ? null : note, ct));
        return ("accepted", $"Handover version {input.Version} accepted by the client");
    }, ct);

    public Task Raise(Person who, Guid id, OpenIssue input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (role != "client" && !Team(role)) throw new UnauthorizedAccessException();
        var title = workspace.Text(input.Title, 300, true, "Describe the issue in up to 300 characters.");
        if (input.Id == Guid.Empty) throw new ArgumentException("Missing issue ID.");
        if (await db.Issues.SingleOrDefaultAsync(x => x.Id == input.Id, ct) is { } same)
        {
            if (same.Project != id) throw new BriefConflict();
            return null;
        }
        // After closure, new problems are taken only while support lasts.
        if (project.Closed != null && !(project.SupportEnds >= Today)) throw new ArgumentException("The support period has ended.");
        if (await db.Issues.CountAsync(x => x.Project == id && x.State == "open", ct) >= BillingPolicy.OpenIssues)
            throw new BriefLimit("Too many open issues.");
        db.Add(new IssueRow { Id = input.Id, Project = id, Title = title, State = "open", Author = who.Id, Opened = Now });
        return ("issue", "Issue opened: " + title);
    }, ct);

    public Task Resolve(Person who, Guid id, Guid issueId, IssueStep input, CancellationToken ct) => Change(who, id, async (_, role) =>
    {
        var resolve = input.Action == "resolve";
        if (resolve ? !Team(role) : input.Action != "reopen" || role != "client") throw new UnauthorizedAccessException();
        var row = await db.Issues.SingleOrDefaultAsync(x => x.Id == issueId && x.Project == id, ct) ?? throw new KeyNotFoundException();
        if ((row.State == "open") != resolve) return null;
        var note = workspace.Text(input.Note, 1000, true, "Add a short note.");
        (row.State, row.Resolution, row.Resolved) = (resolve ? "resolved" : "open", note, resolve ? Now : null);
        return ("issue", (resolve ? "Issue resolved: " : "Issue reopened: ") + row.Title);
    }, ct);

    /// <summary>Closing freezes delivery work. Money, issues and the client's read access stay.</summary>
    public Task Close(Person who, Guid id, CloseProject input, CancellationToken ct) => Change(who, id, async (project, role) =>
    {
        if (role is not ("lead" or "manager")) throw new UnauthorizedAccessException();
        if (!input.Confirm) throw new ArgumentException("Confirm the closure.");
        if (project.Closed != null) return null;
        // A change accepted after the handover adds work the acceptance did not cover.
        var accepted = await db.Acceptances.AnyAsync(x => x.Project == id && x.Milestone == null && x.Version == project.HandoverVersion, ct) &&
            !await db.Milestones.AnyAsync(x => x.Project == id && x.State != DeliveryPolicy.Done, ct);
        var note = workspace.Text(input.Note, 1000, !accepted, "Give the reason for closing without an accepted handover.");
        if (!accepted && role != "lead") throw new ArgumentException("The client has not accepted the current handover. An administrator can close it with a reason.");
        (project.Closed, project.CloseNote) = (Now, note.Length == 0 ? null : note);
        return ("closed", accepted ? "Project closed" : "Project closed without accepted handover");
    }, ct);

    public async Task<FinanceRow[]> Reconciliation(Person who, CancellationToken ct)
    {
        if (!who.Lead && !who.Finance) throw new UnauthorizedAccessException();
        var projects = await db.Invoices.AsNoTracking().Select(x => x.Project).Distinct().Take(200).ToListAsync(ct);
        var rows = new List<FinanceRow>();
        foreach (var project in await db.Projects.AsNoTracking().Where(x => projects.Contains(x.Id)).ToListAsync(ct))
        {
            var terms = await Terms(project, ct);
            rows.AddRange((await Invoices(project.Id, false, ct)).Select(x => new FinanceRow(project.Id,
                "LM-" + project.Brief.ToString("N")[..10].ToUpperInvariant(), terms.Title, x.Number, x.Total, x.Paid, x.Refunded,
                x.Outstanding, terms.Currency, x.State, x.Due, x.Overdue,
                x.Payments.Count(p => p.State == "pending" || p.Refunds.Any(r => r.State is "requested" or "processing")),
                x.State == "disputed")));
        }
        return rows.OrderByDescending(x => x.Overdue).ThenBy(x => x.Due).ToArray();
    }

    /// <summary>Deletes stored files and messages of long-closed, settled projects. Records of money and acceptance stay.</summary>
    public async Task<int> Retain(int days, CancellationToken ct)
    {
        if (days < BillingPolicy.MinimumRetentionDays) throw new ArgumentOutOfRangeException(nameof(days));
        var before = Now.AddDays(-days);
        var due = await db.Projects.AsNoTracking().Where(x => x.Closed < before && x.Purged == null).OrderBy(x => x.Closed)
            .Select(x => x.Id).ToListAsync(ct);
        var purged = 0;
        foreach (var id in due)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"project:" + id}))", ct);
            var project = await db.Projects.SingleAsync(x => x.Id == id, ct);
            var invoices = await Invoices(id, false, ct);
            // Anything still open keeps the evidence.
            if (project.Purged != null || project.SupportEnds >= Today ||
                await db.Issues.AnyAsync(x => x.Project == id && x.State == "open", ct) ||
                invoices.Any(x => x.Outstanding > 0 || x.State == "disputed" ||
                    x.Payments.Any(p => p.State == "pending" || p.Refunds.Any(r => r.State is "requested" or "processing"))))
                continue;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE studio.deliverables SET \"Content\" = ''::bytea, \"State\" = 'purged' WHERE \"Project\" = {id}", ct);
            await db.Messages.Where(x => x.Project == id).ExecuteDeleteAsync(ct);
            project.Purged = Now;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            purged++;
        }
        return purged;
    }
}

internal sealed record AcceptedContent(string Subject, string[] Items, string[] OpenIssues);

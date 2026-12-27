using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LogicMaple.Api;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class LaterClock(int days) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(days);
    }

    [Fact]
    public void InvoiceTaxAddsUpAndRefundsDoNotReopenDebt()
    {
        decimal[] quoted = [0.10m, 0.10m, 0.10m];
        var agreed = QuotePolicy.TaxOn(0.30m, 15m);
        Assert.Equal(agreed, Enumerable.Range(1, 3).Sum(x => BillingPolicy.Tax(quoted, x, agreed, 15m)));
        Assert.Equal((0m, 0m, "refunded"), BillingPolicy.Balance(100, 100, 100));
        Assert.Equal((0m, 0m, "paid"), BillingPolicy.Balance(100, 100, 30));
        Assert.Equal((60m, 0m, "part-paid"), BillingPolicy.Balance(100, 40, 0));
        Assert.Equal((0m, 20m, "paid"), BillingPolicy.Balance(100, 120, 0));
    }

    [PostgreSqlFact]
    public Task StudioProjectRunsFromEnquiryToReceiptAcceptanceAndArchive() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IStudioScanner>(new BriefScanner())));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<StudioDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var owner = await Person(app, "bowner", "owner");
        var manager = await Person(app, "bmanager", "project-manager");
        var developer = await Person(app, "bdev", "developer");
        var finance = await Person(app, "bfinance", "finance");
        var client = await Person(app, "bclient");
        var stranger = await Person(app, "bstranger");

        // Enquiry to accepted quote, with the release condition agreed.
        var brief = Guid.NewGuid();
        var saved = await Read<BriefView>(client.Put($"v1/studio/briefs/{brief}", new SaveBrief(0, new("website",
            "A website for our clinic with booking.", "Pages", "USD", null, null, null, "email", "client@example.test"))));
        saved = await Read<BriefView>(client.Post($"v1/studio/briefs/{brief}/submit", new SubmitBrief(saved.Revision, true)));
        await Read<BriefView>(owner.Post($"v1/admin/studio/briefs/{brief}",
            new TriageBrief(saved.Revision, "assign", "bmanager43@example.test", null)));
        var terms = Terms(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30)) with { HandoverAfterPayment = true };
        var quote = await Read<QuoteView>(manager.Put($"v1/admin/studio/quotes/{Guid.NewGuid()}", new SaveQuote(brief, 0, terms)));
        quote = await Read<QuoteView>(owner.Post($"v1/admin/studio/quotes/{quote.Id}", new QuoteStep(quote.Revision, "send")));
        Assert.True(quote.Terms.HandoverAfterPayment);
        quote = await Read<QuoteView>(client.Post($"v1/studio/quotes/{quote.Id}/decision",
            new QuoteDecision(quote.Revision, quote.Hash, "accept", true, null)));
        var root = $"v1/studio/projects/{quote.Project}";
        Task<ProjectAccount> Account(Visitor who) => Read<ProjectAccount>(who.Get(root + "/account"));
        Task<ProjectWorkspace> Work() => Read<ProjectWorkspace>(manager.Get(root));
        (await manager.Post(root + "/members", new { email = "bdev43@example.test", role = "developer", remove = false })).EnsureSuccessStatusCode();

        // Rejected work, then acceptance of exact versions.
        foreach (var position in new[] { 1, 2 })
        {
            async Task Step(Visitor who, string action, string? text = null, bool confirm = false)
            {
                var m = (await Work()).Milestones.Single(x => x.Position == position);
                (await who.Post($"{root}/milestones/{m.Id}", new MilestoneStep(m.Revision, action, text, confirm, null, null))).EnsureSuccessStatusCode();
            }
            var id = (await Work()).Milestones.Single(x => x.Position == position).Id;
            await Step(developer, "start");
            (await developer.Form($"{root}/milestones/{id}/files", Attachment("work.pdf", "application/pdf", "%PDF- round one " + position))).EnsureSuccessStatusCode();
            await Step(developer, "review", "Please check.");
            if (position == 1)
            {
                await Step(client, "changes", "Larger text.", true);
                (await developer.Form($"{root}/milestones/{id}/files", Attachment("work.pdf", "application/pdf", "%PDF- round two"))).EnsureSuccessStatusCode();
                await Step(developer, "review", "Updated.");
            }
            await Step(client, "approve", null, true);
        }

        // Invoices copy the agreed milestones; outsiders and developers see no money.
        var view = await Account(manager);
        Assert.Equal(terms.Total, view.Ready.Sum(x => x.Total));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.Post(root + "/invoices", new RaiseInvoice(view.Ready[0].Milestone))).StatusCode);
        foreach (var item in view.Ready)
        {
            (await manager.Post(root + "/invoices", new RaiseInvoice(item.Milestone))).EnsureSuccessStatusCode();
            (await manager.Post(root + "/invoices", new RaiseInvoice(item.Milestone))).EnsureSuccessStatusCode();
        }
        view = await Account(client);
        Assert.Equal((2, terms.Total, terms.Tax), (view.Invoices.Length, view.Invoices.Sum(x => x.Total), view.Invoices.Sum(x => x.Tax)));
        Assert.Empty((await Account(developer)).Invoices);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Get(root + "/account")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await finance.Get(root)).StatusCode);
        var (first, second) = (view.Invoices[0], view.Invoices[1]);

        // Handover of access waits for payment, because the client agreed that it should.
        Task<HttpResponseMessage> Hand(Visitor who, string key, int version, string state, string? text = null) =>
            who.Post($"{root}/handover/{key}", new HandoverStep(version, state, text,
                DateOnly.FromDateTime(DateTime.UtcNow), DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30)));
        Assert.Equal(HttpStatusCode.BadRequest, (await Hand(developer, "repository", 0, "delivered")).StatusCode);

        // Part payment, a failed attempt, a repeated event and overpayment.
        Task<HttpResponseMessage> Pay(Visitor who, InvoiceView invoice, Guid key, decimal amount) =>
            who.Post($"{root}/invoices/{invoice.Id}/payments", new StartPayment(key, amount));
        Task<HttpResponseMessage> Act(Visitor who, Guid payment, string action, decimal? amount = null, string? note = null, Guid? key = null) =>
            who.Post($"{root}/payments/{payment}", new PaymentAction(key ?? Guid.NewGuid(), action, amount, note));
        Assert.Equal(HttpStatusCode.Forbidden, (await Pay(manager, first, Guid.NewGuid(), 10m)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Pay(client, first, Guid.NewGuid(), first.Total + 0.01m)).StatusCode);
        app.Configuration["Gates:InvoicePayment"] = "false";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Pay(client, first, Guid.NewGuid(), 10m)).StatusCode);
        Assert.Empty((await Account(client)).Invoices[0].Payments);
        app.Configuration["Gates:InvoicePayment"] = "true";
        var part = Guid.NewGuid();
        (await Pay(client, first, part, 400m)).EnsureSuccessStatusCode();
        (await Pay(client, first, part, 400m)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Pay(client, first, Guid.NewGuid(), 5m)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Act(owner, part, "success")).StatusCode);
        var success = Guid.NewGuid();
        (await Act(client, part, "success", key: success)).EnsureSuccessStatusCode();
        (await Act(client, part, "success", key: success)).EnsureSuccessStatusCode();
        (await Act(client, part, "success")).EnsureSuccessStatusCode();
        (await Act(finance, part, "check")).EnsureSuccessStatusCode();
        view = await Account(client);
        Assert.Equal((400m, first.Total - 400m, "part-paid"), (view.Invoices[0].Paid, view.Invoices[0].Outstanding, view.Invoices[0].State));
        Assert.Single(view.History.Where(x => x.Kind == "received"));
        // A repeated provider notification changes nothing; an unknown one is not a Studio payment.
        var billing = scope.ServiceProvider.GetRequiredService<BillingStore>();
        Assert.True(await billing.Notify(part, "repeat", default));
        Assert.False(await billing.Notify(Guid.NewGuid(), "unknown", default));
        Assert.Single((await Account(client)).History.Where(x => x.Kind == "received"));
        var failed = Guid.NewGuid();
        (await Pay(client, first, failed, 10m)).EnsureSuccessStatusCode();
        (await Act(client, failed, "failure")).EnsureSuccessStatusCode();
        (await Pay(client, first, Guid.NewGuid(), view.Invoices[0].Outstanding)).EnsureSuccessStatusCode();
        var rest = (await Account(client)).Invoices[0].Payments.Single(x => x.State == "pending").Id;
        (await Act(client, rest, "success")).EnsureSuccessStatusCode();
        var all = Guid.NewGuid();
        (await Pay(client, second, all, second.Total)).EnsureSuccessStatusCode();
        (await Act(client, all, "success")).EnsureSuccessStatusCode();
        view = await Account(client);
        Assert.All(view.Invoices, x => Assert.Equal(("paid", 0m), (x.State, x.Outstanding)));

        // Refunds and disputes are finance actions, recorded in history.
        Assert.Equal(HttpStatusCode.Forbidden, (await Act(client, all, "refund", 100m, "Please.")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Act(manager, all, "refund", 100m, "Goodwill.")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(finance, all, "refund", second.Total + 1, "Goodwill.")).StatusCode);
        var refund = Guid.NewGuid();
        (await Act(finance, all, "refund", 100m, "Goodwill.", refund)).EnsureSuccessStatusCode();
        (await Act(finance, all, "refund", 100m, "Goodwill.", refund)).EnsureSuccessStatusCode();
        view = await Account(client);
        Assert.Equal((100m, 0m), (view.Invoices[1].Refunded, view.Invoices[1].Outstanding));
        (await Act(finance, part, "dispute", note: "Bank query.")).EnsureSuccessStatusCode();
        Assert.Equal("disputed", (await Account(client)).Invoices[0].State);
        // Everything is paid, but a disputed payment still holds back access.
        Assert.Equal(HttpStatusCode.BadRequest, (await Hand(developer, "repository", 0, "delivered")).StatusCode);
        (await Act(finance, part, "won", note: "Bank confirmed.")).EnsureSuccessStatusCode();
        Assert.Contains((await Account(client)).History, x => x.Kind == "dispute-won" && x.Note == "Bank confirmed.");
        var rows = await Read<FinanceRow[]>(finance.Get("v1/studio/finance"));
        Assert.Equal(terms.Total, rows.Sum(x => x.Paid));
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Get("v1/studio/finance")).StatusCode);

        // Handover, an outstanding issue, and acceptance of one version of the checklist.
        app.Configuration["Gates:ProjectHandover"] = "false";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Hand(developer, "repository", 0, "delivered")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.Post(root + "/acceptance", new AcceptHandover(0, true, null))).StatusCode);
        app.Configuration["Gates:ProjectHandover"] = "true";
        foreach (var key in BillingPolicy.Handover)
        {
            var version = (await Account(developer)).HandoverVersion;
            (await Hand(developer, key, version, key == "training" ? "not-applicable" : "delivered",
                key == "training" ? "Not part of the scope." : "Sent through the agreed secure channel.")).EnsureSuccessStatusCode();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Hand(developer, "documentation", (await Account(developer)).HandoverVersion, "delivered",
            "password: hunter22")).StatusCode);
        var issue = Guid.NewGuid();
        (await client.Post(root + "/issues", new OpenIssue(issue, "Footer link is broken."))).EnsureSuccessStatusCode();
        var latest = (await Account(client)).HandoverVersion;
        Assert.Equal(HttpStatusCode.Conflict, (await client.Post(root + "/acceptance", new AcceptHandover(latest - 1, true, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Post(root + "/acceptance", new AcceptHandover(latest, true, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.Post(root + "/close", new CloseProject(true, null))).StatusCode);
        (await client.Post(root + "/acceptance", new AcceptHandover(latest, true, "Accepted with one open issue."))).EnsureSuccessStatusCode();
        view = await Account(client);
        Assert.Equal(["Footer link is broken."], view.Accepted.Single(x => x.Subject == "Handover").OpenIssues);
        Assert.Equal(3, view.Accepted.Length);
        Assert.Contains("work.pdf v2", view.Accepted[0].Items.Single());

        // Work added after acceptance has to be approved before a manager can close.
        var change = new ProposeChange(Guid.NewGuid(), "Extra page", "One more page.", 100m, 0, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(60));
        var proposed = (await Read<ProjectWorkspace>(manager.Post(root + "/changes", change))).Changes.Single();
        (await client.Post($"{root}/changes/{change.Id}", new DecideChange(proposed.Hash, true, true))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.Post(root + "/close", new CloseProject(true, null))).StatusCode);
        foreach (var (who, action, confirm) in new[] { (developer, "start", false), (developer, "review", false), (client, "approve", true) })
        {
            var added = (await Work()).Milestones.Single(x => x.Position == 3);
            (await who.Post($"{root}/milestones/{added.Id}", new MilestoneStep(added.Revision, action,
                action == "review" ? "Please check." : null, confirm, null, null))).EnsureSuccessStatusCode();
        }

        // Closure freezes delivery work and removes developers; the client keeps access.
        (await manager.Post(root + "/close", new CloseProject(true, null))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await developer.Get(root)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.Get(root + "/account")).StatusCode);
        var workspace = await Work();
        Assert.True(workspace.Closed);
        var file = workspace.Files[0];
        Assert.Equal(HttpStatusCode.OK, (await client.Get($"{root}/files/{file.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post(root + "/messages", new PostMessage(Guid.NewGuid(), null, "Hello", false))).StatusCode);
        var after = Guid.NewGuid();
        (await client.Post(root + "/issues", new OpenIssue(after, "Found during support."))).EnsureSuccessStatusCode();

        // Retention waits for the period, the support window and open issues.
        var store = scope.ServiceProvider.GetRequiredService<BillingStore>();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.Retain(5, default));
        Assert.Equal(0, await store.Retain(30, default));
        var later = new LaterClock(100);
        var future = new BillingStore(db, later, scope.ServiceProvider.GetRequiredService<IStudioPayments>(),
            scope.ServiceProvider.GetRequiredService<WorkspaceStore>());
        Assert.Equal(0, await future.Retain(30, default));
        foreach (var open in new[] { issue, after })
            (await manager.Post($"{root}/issues/{open}", new IssueStep("resolve", "Fixed."))).EnsureSuccessStatusCode();
        db.ChangeTracker.Clear();
        Assert.Equal(1, await future.Retain(30, default));
        Assert.Equal(0, await future.Retain(30, default));
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get($"{root}/files/{file.Id}")).StatusCode);
        view = await Account(client);
        Assert.NotNull(view.Purged);
        Assert.Equal((2, 4), (view.Invoices.Length, view.Accepted.Length));
        Assert.Empty((await Work()).Messages);
        foreach (var sql in new[] { "UPDATE studio.invoices SET \"Total\"=1", "DELETE FROM studio.money_history", "DELETE FROM studio.acceptances",
            "DELETE FROM studio.deliverables", "UPDATE studio.deliverables SET \"Name\"='x'" })
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(sql));
    });

    [PostgreSqlFact]
    public Task LatePaymentIsFlaggedAndStillAccepted() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer());
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<StudioDb>();
        await db.Database.MigrateAsync();
        var owner = await Person(app, "lowner", "owner");
        var client = await Person(app, "lclient");
        var brief = Guid.NewGuid();
        var saved = await Read<BriefView>(client.Put($"v1/studio/briefs/{brief}", new SaveBrief(0, new("website",
            "A website for our clinic with booking.", "Pages", "USD", null, null, null, "email", "client@example.test"))));
        await Read<BriefView>(client.Post($"v1/studio/briefs/{brief}/submit", new SubmitBrief(saved.Revision, true)));
        var manager = await Person(app, "lmanager", "project-manager");
        var current = await Read<BriefView[]>(client.Get("v1/studio/briefs"));
        await Read<BriefView>(owner.Post($"v1/admin/studio/briefs/{brief}",
            new TriageBrief(current.Single().Revision, "assign", "lmanager43@example.test", null)));
        var quote = await Read<QuoteView>(manager.Put($"v1/admin/studio/quotes/{Guid.NewGuid()}",
            new SaveQuote(brief, 0, Terms(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30)))));
        quote = await Read<QuoteView>(owner.Post($"v1/admin/studio/quotes/{quote.Id}", new QuoteStep(quote.Revision, "send")));
        quote = await Read<QuoteView>(client.Post($"v1/studio/quotes/{quote.Id}/decision",
            new QuoteDecision(quote.Revision, quote.Hash, "accept", true, null)));
        var root = $"v1/studio/projects/{quote.Project}";
        var due = (await Read<ProjectAccount>(manager.Get(root + "/account"))).Ready[0];
        (await manager.Post(root + "/invoices", new RaiseInvoice(due.Milestone))).EnsureSuccessStatusCode();

        var late = new BillingStore(db, new LaterClock(400), scope.ServiceProvider.GetRequiredService<IStudioPayments>(),
            scope.ServiceProvider.GetRequiredService<WorkspaceStore>());
        var who = new Modules.StudioProjects.Application.Person(client.Id, false, false, false);
        var invoice = Assert.Single((await late.View(who, quote.Project!.Value, default)).Invoices);
        Assert.True(invoice.Overdue);
        var key = Guid.NewGuid();
        await late.Pay(who, quote.Project.Value, invoice.Id, new StartPayment(key, invoice.Total), default);
        await late.Act(who, quote.Project.Value, key, new PaymentAction(Guid.NewGuid(), "success", null, null), default);
        invoice = Assert.Single((await late.View(who, quote.Project.Value, default)).Invoices);
        Assert.Equal((false, "paid"), (invoice.Overdue, invoice.State));
    });
}

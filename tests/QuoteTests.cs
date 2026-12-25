using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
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
    private static QuoteTerms Terms(DateOnly until) => new("Clinic booking system", ["Calendar", "Reminders"], ["Hosting fees"], 2,
        until.AddDays(7), until.AddDays(60), [new("Design", 1000.10m, until.AddDays(7)), new("Delivery", 2000.20m, until.AddDays(60))],
        "USD", 3000.30m, 7.5m, 225.02m, 3225.32m, until, "Asia/Dhaka");

    [Fact]
    public void QuoteTotalsAndExpiryAreExact()
    {
        var good = Terms(new DateOnly(2027, 3, 10));
        Assert.Null(QuotePolicy.Problem(good));
        foreach (var wrong in new[] { good with { Subtotal = 3000m }, good with { Tax = 225.03m }, good with { Total = 3225.31m },
            good with { Milestones = [good.Milestones[0]] }, good with { TaxPercent = 7.555m }, good with { Zone = "Mars/Base" },
            good with { Zone = "Bangladesh Standard Time" }, good with { Delivers = good.Starts.AddDays(-1) } })
            Assert.NotNull(QuotePolicy.Problem(wrong));
        // The same last day ends at different moments in different zones, and summer time counts.
        var day = new DateOnly(2027, 3, 10);
        Assert.Equal(new DateTimeOffset(2027, 3, 10, 18, 0, 0, TimeSpan.Zero), QuotePolicy.ExpiresAt(day, "Asia/Dhaka"));
        Assert.Equal(new DateTimeOffset(2027, 3, 11, 5, 0, 0, TimeSpan.Zero), QuotePolicy.ExpiresAt(day, "America/New_York"));
        Assert.Equal(new DateTimeOffset(2027, 7, 11, 4, 0, 0, TimeSpan.Zero),
            QuotePolicy.ExpiresAt(new DateOnly(2027, 7, 10), "America/New_York"));
    }

    [PostgreSqlFact]
    public Task QuotesAreReviewedFrozenAndAcceptedOnce() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IStudioScanner>(new BriefScanner())));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<StudioDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var owner = await Person(app, "quoteowner", "owner");
        var manager = await Person(app, "quotemanager", "project-manager");
        var other = await Person(app, "quoteother", "project-manager");
        var client = await Person(app, "quoteclient");
        var stranger = await Person(app, "quotestranger");

        async Task<Guid> Enquiry()
        {
            var id = Guid.NewGuid();
            var full = new Enquiry("web-app", "A booking system for our clinic reception.", "Calendar", "USD", null, null, null,
                "email", "client@example.test");
            var draft = await Read<BriefView>(client.Put($"v1/studio/briefs/{id}", new SaveBrief(0, full)));
            var sent = await Read<BriefView>(client.Post($"v1/studio/briefs/{id}/submit", new SubmitBrief(draft.Revision, true)));
            await Read<BriefView>(owner.Post($"v1/admin/studio/briefs/{id}",
                new TriageBrief(sent.Revision, "assign", "quotemanager43@example.test", null)));
            return id;
        }
        var brief = await Enquiry();
        var terms = Terms(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30));
        string Quote(Guid id) => $"v1/admin/studio/quotes/{id}";
        Task<HttpResponseMessage> Save(Visitor who, Guid id, int revision, QuoteTerms t) => who.Put(Quote(id), new SaveQuote(brief, revision, t));
        Task<HttpResponseMessage> Step(Visitor who, QuoteView q, string action) => who.Post(Quote(q.Id), new QuoteStep(q.Revision, action));
        Task<HttpResponseMessage> Decide(Visitor who, QuoteView q, string action, string? note = null, bool confirm = true) =>
            who.Post($"v1/studio/quotes/{q.Id}/decision", new QuoteDecision(q.Revision, q.Hash, action, confirm, note));

        var first = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(manager, first, 0, terms with { Total = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Save(other, first, 0, terms)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Save(client, first, 0, terms)).StatusCode);
        var draft = await Read<QuoteView>(Save(manager, first, 0, terms));
        Assert.Equal(draft.Revision, (await Read<QuoteView>(Save(manager, first, 0, terms))).Revision);
        // Nothing is visible or decidable before review.
        Assert.Empty(await Read<QuoteView[]>(client.Get("v1/studio/quotes/")));
        Assert.Equal(HttpStatusCode.NotFound, (await Decide(client, draft, "accept")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(manager, draft, "send")).StatusCode);
        var owned = Guid.NewGuid();
        var self = await Read<QuoteView>(Save(owner, owned, 0, terms));
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(owner, self, "send")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Step(owner, self, "discard")).StatusCode);
        var one = await Read<QuoteView>(Step(owner, draft, "send"));
        Assert.Equal("sent", one.State);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(manager, first, one.Revision, terms with { Revisions = 9 })).StatusCode);

        // Only the client who sent the enquiry can see or answer it.
        Assert.Empty(await Read<QuoteView[]>(stranger.Get("v1/studio/quotes/")));
        foreach (var person in new[] { stranger, manager, owner })
            Assert.Equal(HttpStatusCode.NotFound, (await Decide(person, one, "accept")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(client, one, "accept", confirm: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(client, one, "change")).StatusCode);
        var asked = await Read<QuoteView>(Decide(client, one, "change", "Please add SMS reminders."));
        Assert.Equal(("sent", "Please add SMS reminders."), (asked.State, asked.ClientNote));
        // The answer to a change is a new priced version; the old one can no longer be accepted.
        var second = await Read<QuoteView>(Save(manager, Guid.NewGuid(), 0, terms with { Revisions = 3 }));
        var two = await Read<QuoteView>(Step(owner, second, "send"));
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(client, asked, "accept")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(client, two with { Hash = one.Hash }, "accept")).StatusCode);
        Assert.Equal(["2:sent", "1:superseded"],
            (await Read<QuoteView[]>(client.Get("v1/studio/quotes/"))).Select(x => x.Number + ":" + x.State));

        // Accept and decline at the same moment: exactly one wins.
        var race = await Task.WhenAll(Decide(client, two, "accept"), Decide(client, two, "decline"));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], race.Select(x => x.StatusCode).Order());
        var decided = (await Read<QuoteView[]>(client.Get("v1/studio/quotes/")))[0];
        var projects = () => db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM studio.projects").SingleAsync();
        Assert.Equal(decided.State == "accepted" ? 1 : 0, await projects());
        if (decided.State == "declined")
        {
            var third = await Read<QuoteView>(Save(manager, Guid.NewGuid(), 0, terms));
            two = await Read<QuoteView>(Step(owner, third, "send"));
        }
        // Parallel and repeated acceptance still makes one project.
        var accepts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Decide(client, two, "accept")));
        Assert.All(accepts, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
        Assert.Equal(1, await projects());
        var accepted = (await Read<QuoteView[]>(client.Get("v1/studio/quotes/"))).Single(x => x.State == "accepted");
        Assert.NotNull(accepted.Project);
        Assert.Equal(two.Terms.Total, accepted.Terms.Total);
        Assert.Equal("accepted", (await Read<BriefView[]>(client.Get("v1/studio/briefs/"))).Single().State);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(manager, Guid.NewGuid(), 0, terms)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.Post($"v1/studio/briefs/{brief}/withdraw",
            new ReviseBrief((await Read<BriefView[]>(client.Get("v1/studio/briefs/"))).Single().Revision))).StatusCode);

        // The snapshot and the audit cannot be rewritten, even with database access from the application.
        foreach (var sql in new[] { "UPDATE studio.quotes SET \"Content\"='{}' WHERE \"State\"='superseded'",
            "UPDATE studio.quotes SET \"State\"='sent' WHERE \"State\"='accepted'", "DELETE FROM studio.quotes WHERE \"State\"<>'draft'",
            "DELETE FROM studio.brief_events", "DELETE FROM studio.projects" })
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(sql));

        // Expiry is judged in the quote's own zone.
        brief = await Enquiry();
        var late = await Read<QuoteView>(Save(manager, Guid.NewGuid(), 0, terms));
        var open = await Read<QuoteView>(Step(owner, late, "send"));
        Assert.Equal(QuotePolicy.ExpiresAt(terms.ValidUntil, "Asia/Dhaka"), open.ExpiresAt);
        var stale = await Read<QuoteView>(Save(manager, Guid.NewGuid(), 0, terms with { ValidUntil = terms.ValidUntil.AddDays(-400) }));
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(owner, stale, "send")).StatusCode);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE studio.quotes DISABLE TRIGGER quotes_are_frozen");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE studio.quotes SET \"ExpiresAt\" = now() - interval '1 minute' WHERE \"Id\" = {open.Id}");
        Assert.Equal(HttpStatusCode.Gone, (await Decide(client, open, "accept")).StatusCode);
        Assert.Equal("expired", (await Read<QuoteView[]>(client.Get("v1/studio/quotes/"))).Single(x => x.Id == open.Id).State);
    });
}

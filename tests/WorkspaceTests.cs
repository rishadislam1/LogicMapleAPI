using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Api;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Domain;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [Theory]
    [InlineData("password: hunter22", true)]
    [InlineData("API_KEY=abcd1234", true)]
    [InlineData("postgres://admin:s3cret@db/app", true)]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----", true)]
    [InlineData("sk_" + "live_1234567890abcdef", true)]
    [InlineData("Please reset the password screen colour.", false)]
    [InlineData("See https://example.test/docs at 10:30.", false)]
    public void PastedSecretsAreRecognised(string text, bool secret) => Assert.Equal(secret, DeliveryPolicy.LooksSecret(text));

    [Fact]
    public void MilestonesOnlyMoveInOrder()
    {
        Assert.Equal("active", DeliveryPolicy.Next("planned", "start"));
        Assert.Null(DeliveryPolicy.Next("planned", "approve"));
        Assert.Null(DeliveryPolicy.Next("done", "changes"));
        Assert.True(DeliveryPolicy.ValidDependencies(3, [1, 2]));
        Assert.False(DeliveryPolicy.ValidDependencies(2, [2]));
        Assert.False(DeliveryPolicy.ValidDependencies(2, [3]));
    }

    [PostgreSqlFact]
    public Task ProjectWorkspaceIsMembersOnlyAndKeepsItsHistory() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IStudioScanner>(new BriefScanner())));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<StudioDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var owner = await Person(app, "wsowner", "owner");
        var manager = await Person(app, "wsmanager", "project-manager");
        var developer = await Person(app, "wsdev", "developer");
        var client = await Person(app, "wsclient");
        var colleague = await Person(app, "wscolleague");
        var stranger = await Person(app, "wsstranger");
        var otherClient = await Person(app, "wsother");

        // Enquiry, reviewed quote, acceptance with one revision round.
        var brief = Guid.NewGuid();
        var saved = await Read<BriefView>(client.Put($"v1/studio/briefs/{brief}", new SaveBrief(0, new("web-app",
            "A booking system for our clinic reception.", "Calendar", "USD", null, null, null, "email", "client@example.test"))));
        saved = await Read<BriefView>(client.Post($"v1/studio/briefs/{brief}/submit", new SubmitBrief(saved.Revision, true)));
        await Read<BriefView>(owner.Post($"v1/admin/studio/briefs/{brief}",
            new TriageBrief(saved.Revision, "assign", "wsmanager43@example.test", null)));
        var terms = Terms(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30)) with { Revisions = 1 };
        var quote = await Read<QuoteView>(manager.Put($"v1/admin/studio/quotes/{Guid.NewGuid()}", new SaveQuote(brief, 0, terms)));
        quote = await Read<QuoteView>(owner.Post($"v1/admin/studio/quotes/{quote.Id}", new QuoteStep(quote.Revision, "send")));
        quote = await Read<QuoteView>(client.Post($"v1/studio/quotes/{quote.Id}/decision",
            new QuoteDecision(quote.Revision, quote.Hash, "accept", true, null)));
        var root = $"v1/studio/projects/{quote.Project}";
        Task<ProjectWorkspace> See(Visitor who) => Read<ProjectWorkspace>(who.Get(root));
        // A new project is on the calendar before anyone has opened it.
        Assert.Equal(2, (await Read<WorkItem[]>(manager.Get("v1/studio/projects/work"))).Length);

        var view = await See(client);
        Assert.Equal(["1:planned:False", "2:planned:True"], view.Milestones.Select(x => $"{x.Position}:{x.State}:{x.Blocked}"));
        var (first, second) = (view.Milestones[0], view.Milestones[1]);
        Assert.Equal([1], second.DependsOn);

        // Isolation: outsiders cannot tell the project exists.
        foreach (var outsider in new[] { stranger, otherClient, developer, colleague })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.Get(root)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await outsider.Post(root + "/messages", new PostMessage(Guid.NewGuid(), null, "Hi", false))).StatusCode);
        }
        Assert.Empty(await Read<ProjectSummary[]>(stranger.Get("v1/studio/projects/")));

        Task<HttpResponseMessage> Members(Visitor who, string name, string role, bool remove = false) =>
            who.Post(root + "/members", new { email = name + "43@example.test", role, remove });
        Assert.Equal(HttpStatusCode.Forbidden, (await Members(client, "wsdev", "developer")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Members(manager, "wsstranger", "developer")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Members(manager, "wsmanager", "manager")).StatusCode);
        (await Members(manager, "wsdev", "developer")).EnsureSuccessStatusCode();
        (await Members(manager, "wscolleague", "collaborator")).EnsureSuccessStatusCode();

        // Live watching is authorised per project, and carries identifiers only.
        var heard = new List<ProjectSignal>();
        var arrived = new SemaphoreSlim(0);
        async Task<HubConnection> Watch(Visitor who)
        {
            var hub = who.Hub("/hubs/projects");
            hub.On<ProjectSignal>("Project", signal => { lock (heard) heard.Add(signal); arrived.Release(); });
            await hub.StartAsync();
            return hub;
        }
        await using var live = await Watch(client);
        await using var colleagueLive = await Watch(colleague);
        await using var outsiderLive = await Watch(stranger);
        await using var leadLive = owner.Hub("/hubs/projects");
        var leadHeard = new SemaphoreSlim(0);
        leadLive.On<ProjectSignal>("Project", _ => leadHeard.Release());
        await leadLive.StartAsync();
        Assert.True(await leadLive.InvokeAsync<bool>("Join", quote.Project));
        Assert.True(await live.InvokeAsync<bool>("Join", quote.Project));
        Assert.True(await colleagueLive.InvokeAsync<bool>("Join", quote.Project));
        Assert.False(await outsiderLive.InvokeAsync<bool>("Join", quote.Project));

        // Internal notes stay with the team, in the view, the timeline and the signals.
        var note = new PostMessage(Guid.NewGuid(), null, "Client budget is tight.", true);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.Post(root + "/messages", note)).StatusCode);
        (await developer.Post(root + "/messages", note)).EnsureSuccessStatusCode();
        (await developer.Post(root + "/messages", note)).EnsureSuccessStatusCode();
        var hello = new PostMessage(Guid.NewGuid(), first.Id, "We start on Monday.", false);
        (await manager.Post(root + "/messages", hello)).EnsureSuccessStatusCode();
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10)) && await arrived.WaitAsync(TimeSpan.FromSeconds(10)));
        await Task.Delay(500);
        Assert.Equal(2, heard.Count);
        Assert.True(await leadHeard.WaitAsync(TimeSpan.FromSeconds(10)));
        foreach (var outside in new[] { client, colleague })
        {
            var seen = await See(outside);
            Assert.Equal("We start on Monday.", Assert.Single(seen.Messages).Text);
            Assert.DoesNotContain(seen.Timeline, x => x.Internal);
            Assert.All(seen.Members, x => Assert.Null(x.Label));
        }
        Assert.Equal(2, (await See(developer)).Messages.Length);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post(root + "/messages",
            new PostMessage(Guid.NewGuid(), null, "Our password: hunter22", false))).StatusCode);

        // Ordering, versions, review and the revision limit.
        Task<HttpResponseMessage> Step(Visitor who, MilestoneView m, string action, string? text = null, bool confirm = false) =>
            who.Post($"{root}/milestones/{m.Id}", new MilestoneStep(m.Revision, action, text, confirm, null, null));
        async Task<MilestoneView> Now(Guid id) => (await See(manager)).Milestones.Single(x => x.Id == id);
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(developer, second, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.Post($"{root}/milestones/{first.Id}",
            new MilestoneStep(first.Revision, "plan", null, false, first.Target, [2]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(client, first, "start")).StatusCode);
        (await Step(developer, first, "start")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await Step(developer, first, "start")).StatusCode);

        Task<HttpResponseMessage> Upload(Visitor who, string text) =>
            who.Form($"{root}/milestones/{first.Id}/files", Attachment("design.pdf", "application/pdf", text));
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(client, "%PDF- client file")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(developer, "%PDF- infected file")).StatusCode);
        (await Upload(developer, "%PDF- offline draft")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(developer, await Now(first.Id), "review", "Please look.")).StatusCode);
        (await Upload(developer, "%PDF- first design")).EnsureSuccessStatusCode();
        (await Upload(developer, "%PDF- first design")).EnsureSuccessStatusCode();
        (await Step(developer, await Now(first.Id), "review", "Please look.")).EnsureSuccessStatusCode();
        var reviewed = await Now(first.Id);
        var pinned = Assert.Single(reviewed.ReviewFiles);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(developer, reviewed, "approve", null, true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Step(colleague, reviewed, "approve", null, true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(client, reviewed, "approve")).StatusCode);
        // A new upload is a new version; the review still names the one the client was asked about.
        (await Upload(developer, "%PDF- second design")).EnsureSuccessStatusCode();
        view = await See(client);
        Assert.Equal([3, 2, 1], view.Files.Select(x => x.Version));
        Assert.Equal(pinned, Assert.Single(view.Milestones[0].ReviewFiles));
        Assert.Equal(2, view.Files.Single(x => x.Id == pinned).Version);
        Assert.Equal(HttpStatusCode.OK, (await client.Get($"{root}/files/{pinned}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Get($"{root}/files/{pinned}")).StatusCode);

        (await Step(client, reviewed, "changes", "Larger buttons.", true)).EnsureSuccessStatusCode();
        (await Step(developer, await Now(first.Id), "review", "Updated.")).EnsureSuccessStatusCode();
        var again = await Now(first.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await Step(client, again, "changes", "One more.", true)).StatusCode);
        Assert.Equal((1, 1), ((await See(client)).RevisionsUsed, (await See(client)).RevisionsIncluded));

        // Extra price and scope need the client's explicit decision.
        var change = new ProposeChange(Guid.NewGuid(), "Extra reports", "Monthly booking report.", 500m, 1,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(90));
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.Post(root + "/changes", change)).StatusCode);
        var proposed = (await Read<ProjectWorkspace>(manager.Post(root + "/changes", change))).Changes.Single();
        Assert.Equal((2, 37.50m), ((await See(client)).Milestones.Length, proposed.Tax));
        Task<HttpResponseMessage> Decide(Visitor who, string hash, bool confirm = true) =>
            who.Post($"{root}/changes/{change.Id}", new DecideChange(hash, true, confirm));
        foreach (var person in new[] { manager, owner, colleague })
            Assert.Equal(HttpStatusCode.Forbidden, (await Decide(person, proposed.Hash)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Decide(client, proposed.Hash, false)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Decide(client, new string('0', 64))).StatusCode);
        (await Decide(client, proposed.Hash)).EnsureSuccessStatusCode();
        view = await Read<ProjectWorkspace>(Decide(client, proposed.Hash));
        Assert.Equal((3, 2, 500m), (view.Milestones.Length, view.RevisionsIncluded, view.Milestones[2].Amount));
        (await Step(client, await Now(first.Id), "approve", null, true)).EnsureSuccessStatusCode();
        Assert.False((await Now(second.Id)).Blocked);

        // Reconnect: whatever was missed is in the stored history.
        var before = (await See(client)).Seq;
        await live.StopAsync();
        (await manager.Post(root + "/messages", new PostMessage(Guid.NewGuid(), null, "Second milestone next.", false))).EnsureSuccessStatusCode();
        await live.StartAsync();
        Assert.True(await live.InvokeAsync<bool>("Join", quote.Project));
        view = await See(client);
        Assert.True(view.Seq > before);
        Assert.Contains(view.Messages, x => x.Text == "Second milestone next.");

        // Revoked members lose the page, the files and the live signals at once.
        (await Members(manager, "wscolleague", "collaborator", true)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await colleague.Get(root)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await colleague.Get($"{root}/files/{pinned}")).StatusCode);
        Assert.False(await colleagueLive.InvokeAsync<bool>("Join", quote.Project));
        var colleagueHeard = 0;
        colleagueLive.On<ProjectSignal>("Project", _ => Interlocked.Increment(ref colleagueHeard));
        (await manager.Post(root + "/messages", new PostMessage(Guid.NewGuid(), null, "Team only now.", false))).EnsureSuccessStatusCode();
        await Task.Delay(1000);
        Assert.Equal(0, colleagueHeard);
        (await Members(manager, "wsdev", "developer", true)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await developer.Get(root)).StatusCode);
        Assert.Empty(await Read<WorkItem[]>(developer.Get("v1/studio/projects/work")));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.Get("v1/studio/projects/work")).StatusCode);
        Assert.Equal(2, (await Read<WorkItem[]>(manager.Get("v1/studio/projects/work"))).Length);
        Assert.Empty(await Read<WorkItem[]>(manager.Get("v1/studio/projects/work?late=true")));

        // Notices reach members without carrying content; history cannot be rewritten.
        Assert.Contains((await client.Notices()).Items, x => x.Kind == "project-update" && x.Detail == quote.Project.ToString() && x.Title == "");
        foreach (var sql in new[] { "DELETE FROM studio.deliverables", "UPDATE studio.messages SET \"Text\"='x'", "DELETE FROM studio.project_events",
            "UPDATE studio.milestones SET \"Amount\"=1", "UPDATE studio.change_requests SET \"State\"='proposed'" })
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync(sql));
    });
}

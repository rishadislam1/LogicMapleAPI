using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task StudentSupportIsolation() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection], h => h.UseTestServer());
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PublishingDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var alice = new Visitor(app);
        var bob = new Visitor(app);
        var guest = new Visitor(app);
        var admin = new Visitor(app);
        await alice.SignIn("alice40@example.test", await Member(app, "alice40@example.test"));
        await bob.SignIn("bob40@example.test", await Member(app, "bob40@example.test"));
        await admin.SignIn("admin40@example.test", await Member(app, "admin40@example.test", "administrator"));
        const string path = "v1/me/support", queue = "v1/admin/support", menu = "v1/navigation";
        Assert.False((await guest.Get(path)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Get(queue)).StatusCode);
        var input = new TicketChange(null, 0, "Course", "Need help", false);
        var ticket = (await (await alice.Post(path, input)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SupportTicket>())!;
        Assert.Equal("[]", await (await bob.Get(path)).Content.ReadAsStringAsync());
        var reply = input with { Id = ticket.Id, Version = 1, Message = "Resolved now" };
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Post(path, reply)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.Post(path, reply with { Resolve = true })).StatusCode);
        (await admin.Post(queue, reply with { Resolve = true })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await alice.Post(path, reply)).StatusCode);
        Assert.Contains("Resolved now", await (await alice.Get(path + "?resolved=true")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.Post(menu, SiteMenu.Default)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(menu, SiteMenu.Default with { Header = ["//bad.test"] })).StatusCode);
        (await admin.Post(menu, SiteMenu.Default with { Header = ["me"] })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(menu, SiteMenu.Default)).StatusCode);
        Assert.Equal(1, (await (await guest.Get(menu)).Content.ReadFromJsonAsync<SiteMenu>())!.Version);
        var stories = "v1/community/story/" + Guid.Empty;
        var story = new PostChange("post", null, 0, "I planned my study week", 0, false);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.Post(stories, story)).StatusCode);
        (await alice.Post(stories, story with { Consent = true })).EnsureSuccessStatusCode();
        var row = Assert.Single((await (await alice.Get(stories)).Content.ReadFromJsonAsync<ThreadPage>())!.Entries);
        Assert.DoesNotContain(story.Text, await (await guest.Get(stories)).Content.ReadAsStringAsync());
        (await admin.Post("v1/community/queue", new ModerationChange(row.Id, row.Revision, "approve", "Checked consent", ""))).EnsureSuccessStatusCode();
        Assert.Contains(story.Text, await (await guest.Get(stories)).Content.ReadAsStringAsync());
        (await alice.Post(stories, story with { Action = "withdraw", Post = row.Id, Revision = 2 })).EnsureSuccessStatusCode();
        Assert.DoesNotContain(story.Text, await (await guest.Get(stories)).Content.ReadAsStringAsync());
    });
}

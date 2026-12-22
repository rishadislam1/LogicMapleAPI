using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task VideoHubLifecycle() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PublishingDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var media = scope.ServiceProvider.GetRequiredService<MediaDb>();
        await media.Database.MigrateAsync();
        await app.StartAsync();
        var guest = new Visitor(app);
        var editor = new Visitor(app);
        var member = new Visitor(app);
        await editor.SignIn("hub30@example.test", await Member(app, "hub30@example.test", "editor"));
        await member.SignIn("viewer30@example.test", await Member(app, "viewer30@example.test"));
        const string hub = "v1/videos";
        const string cms = hub + "/cms";
        const string me = hub + "/me";
        var channel = new HubChannel(Guid.NewGuid(), "Design", true);
        var asset = new Asset
        {
            Id = Guid.NewGuid(),
            Owner = editor.Id,
            Kind = "public",
            State = "ready",
            Type = "video/mp4",
            Name = "test.mp4",
            Metadata = new("videos", "", "", "", null),
            Created = DateTimeOffset.UtcNow
        };
        asset.Objects.Add(new(asset.Id, "original", [1, 2, 3]));
        media.Add(asset);
        await media.SaveChangesAsync();
        var first = new HubVideo(Guid.NewGuid(), channel.Id, "Shapes", "Art", "Lines", 90,
            new DateOnly(2020, 1, 1), Guid.NewGuid(), asset.Id, null, true, true, false);
        var second = first with { Id = Guid.NewGuid(), Asset = null, Youtube = "Example_123" };
        var list = new HubPlaylist(Guid.NewGuid(), "Course of study", true, [second.Id, first.Id]);
        var catalogue = new HubCatalogue([channel], [first, second], [list]);
        var edition = new HubEdition(0, catalogue);
        Assert.False((await guest.Post(cms, edition)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Post(cms, edition)).StatusCode);
        Assert.Throws<ArgumentException>(() => (catalogue with { Videos = [second with { Youtube = "https://example.org" }] }).Validate());
        Assert.Throws<ArgumentException>(() => (catalogue with { Playlists = [list with { Videos = [first.Id, first.Id] }] }).Validate());
        var stream = first with { Asset = null, Stream = Guid.NewGuid() };
        var streaming = edition with { Catalogue = catalogue with { Videos = [stream, second] } };
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.Post(cms, streaming)).StatusCode);
        Assert.Throws<ArgumentException>(() => (catalogue with { Videos = [first with { Stream = stream.Stream }] }).Validate());
        (await editor.Post(cms, edition)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await editor.Post(cms, edition)).StatusCode);
        async Task<HubCatalogue> Browse() => (await (await guest.Get(hub)).Content.ReadFromJsonAsync<HubCatalogue>())!;
        Assert.Equal(list.Videos, Assert.Single((await Browse()).Playlists).Videos);
        var play = hub + "/" + first.Id + "/play";
        Assert.Equal(new byte[] { 1, 2, 3 }, await (await guest.Get(play)).Content.ReadAsByteArrayAsync());
        asset.State = "rejected";
        await media.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(play)).StatusCode);
        async Task<HubPersonal> Change(int revision, string action) =>
            (await (await member.Post(me, new HubAction(revision, action, first.Id))).EnsureSuccessStatusCode()
                .Content.ReadFromJsonAsync<HubPersonal>())!;
        Assert.Empty((await Change(0, "watch")).Preferences.History);
        await Change(0, "enable");
        Assert.Equal(first.Id, Assert.Single((await Change(1, "watch")).Preferences.History));
        Assert.Empty((await Change(2, "disable")).Preferences.History);
        Assert.Empty((await Change(3, "watch")).Preferences.History);
        Assert.Single((await Change(3, "later")).Preferences.Later);
        Assert.Single((await Change(4, "like")).Preferences.Reactions);
        Assert.Empty((await (await editor.Get(me)).Content.ReadFromJsonAsync<HubPersonal>())!.Preferences.Later);
        (await member.Post(me + "/reports", new ReportVideo(second.Id, "broken"))).EnsureSuccessStatusCode();
        Assert.Single((await (await editor.Get(cms)).Content.ReadFromJsonAsync<HubWorkspace>())!.Reports);
        var removed = catalogue with { Videos = [first, second with { Broken = true }] };
        (await editor.Post(cms, new HubEdition(1, removed))).EnsureSuccessStatusCode();
        Assert.Equal(first.Id, Assert.Single(Assert.Single((await Browse()).Playlists).Videos));
        Assert.Empty((catalogue with { Videos = [first with { Rights = false }] }).Public(DateOnly.MaxValue).Videos);
    });
}

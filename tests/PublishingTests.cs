using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static readonly ArticleContent Essay = new("en", "first", "Field notes", "A short guide",
        new("Writer", "Researcher"), "Research", "study, reading", "Notes",
        [new("paragraph", "Clear evidence", null, null)]);

    [Fact]
    public void PublishingBoundaries()
    {
        foreach (var type in new[] { typeof(ArticleContent), typeof(ArticleCommand) })
            Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(), a =>
                a.Name!.Contains("Infrastructure") || a.Name.Contains("EntityFramework") || a.Name.Contains("AspNetCore"));
        Assert.Throws<ArgumentException>(() => (Essay with { Blocks = [new("embed", "x", null, null)] }).Validate(false));
        Assert.Throws<ArgumentException>(() => (Essay with { Blocks = [new("related", "x", null, new("javascript:alert(1)"))] }).Validate(true));
        Assert.Throws<ArgumentException>(() => (Essay with { Blocks = [new("table", "A|B\nC", "Test", null)] }).Validate(true));
    }

    private sealed class ReleaseClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [PostgreSqlFact]
    public Task PublishingLifecycle() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PublishingDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var editor = new Visitor(app);
        await editor.SignIn("editor26@example.test", await Member(app, "editor26@example.test", "editor"));
        var reviewer = new Visitor(app);
        await reviewer.SignIn("review26@example.test", await Member(app, "review26@example.test", "reviewer"));
        var guest = new Visitor(app);
        const string path = "v1/articles";
        const string cms = path + "/cms";
        var create = new ArticleCommand(null, 0, "draft", Essay, null, null, null);
        async Task<Edition> Save(ArticleCommand input) =>
            (await (await reviewer.Post(cms, input)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<Edition>())!;
        async Task<ArticleSummary[]> Search() =>
            (await (await guest.Get(path + "?q=evidence")).Content.ReadFromJsonAsync<ArticlePage>())!.Items;
        Assert.False((await guest.Get(cms)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await editor.Post(cms, create with
        {
            Content = Essay with { Title = "<iframe src='x'></iframe>" }
        })).StatusCode);
        var first = await Save(create);
        var save = create with { Id = first.Id, Expected = 1 };
        await Save(save);
        Assert.Equal(HttpStatusCode.Conflict, (await editor.Post(cms, save)).StatusCode);
        Assert.Empty(await Search());
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(path + "/read/en/first")).StatusCode);
        await Save(save with { Expected = 2, Action = "review" });
        var publish = save with { Expected = 3, Action = "publish" };
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.Post(cms, publish)).StatusCode);
        var release = DateTimeOffset.UtcNow.AddDays(1);
        await Save(publish with { Action = "schedule", Release = release });
        Assert.Empty(await Search());
        var future = new ArticleStore(db, new ReleaseClock(release.AddSeconds(1)));
        Assert.Single((await future.Browse(false, null, null, null, 0, default)).Items);
        Assert.Equal("first", (await future.Read("en", "first", default)).Edition.Content.Slug);
        await Save(save with { Expected = 4, Action = "review" });
        await Save(publish with { Expected = 5 });
        Assert.Single(await Search());
        var bn = await Save(create with { TranslationOf = first.Id, Content = Essay with { Language = "bn", Slug = "গবেষণা" } });
        await Save(new(bn.Id, 1, "review", null, null, null, null));
        await Save(new(bn.Id, 2, "publish", null, null, null, null));
        var translated = await (await guest.Get(path + "/read/bn/গবেষণা")).Content.ReadFromJsonAsync<ArticleReader>();
        Assert.Equal("first", Assert.Single(translated!.Translations).Slug);
        await Save(save with { Expected = 6, Content = Essay with { Slug = "second" } });
        await Save(save with { Expected = 7, Action = "review" });
        await Save(publish with { Expected = 8 });
        Assert.Equal("second", (await future.Read("en", "first", default)).Edition.Content.Slug);
        var sibling = await Save(create with { Content = Essay with { Slug = "later" } });
        Assert.Null((await future.Read("en", "second", default)).Position!.Next);
        await Save(create with { Id = sibling.Id, Expected = 1, Action = "review" });
        await Save(publish with { Id = sibling.Id, Expected = 2 });
        var position = (await future.Read("en", "second", default)).Position!;
        Assert.Equal(2, position.Total);
        Assert.Equal("later", position.Previous ?? position.Next);
        Assert.Equal("second", (await future.Read("en", "later", default)).Position!.Next ??
            (await future.Read("en", "later", default)).Position!.Previous);
        await Save(save with { Id = sibling.Id, Expected = 3, Action = "unpublish" });
        Assert.Equal(1, (await future.Read("en", "second", default)).Position!.Total);
        var restored = await Save(save with { Expected = 9, Action = "rollback", Restore = 1 });
        Assert.Equal("first", restored.Content.Slug);
        await Save(save with { Expected = 10, Action = "unpublish" });
        Assert.Equal("bn", Assert.Single(await Search()).Language);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(path + "/read/en/second")).StatusCode);
    });
}

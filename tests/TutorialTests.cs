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
    [PostgreSqlFact]
    public Task TutorialLifecycle() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PublishingDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var guest = new Visitor(app);
        var editor = new Visitor(app);
        var reviewer = new Visitor(app);
        await editor.SignIn("ed27@example.test", await Member(app, "ed27@example.test", "editor"));
        await reviewer.SignIn("rev27@example.test", await Member(app, "rev27@example.test", "reviewer"));
        const string root = "v1/tutorials";
        const string cms = root + "/cms";
        Assert.False((await guest.Get(cms)).IsSuccessStatusCode);
        var link = Assert.Single((await (await guest.Get(root + "?q=literacy")).Content.ReadFromJsonAsync<BookList>())!.Items);
        var path = root + "/" + link.Id;
        async Task<Tutorial> Read() => (await (await guest.Get(path)).Content.ReadFromJsonAsync<BookEdition>())!.Book;
        var book = await Read();
        var part = Assert.Single(book.Parts);
        Assert.Equal(3, part.Chapters.Length);
        var pages = part.Chapters[0].Pages;
        var bookmark = pages[1].Id;
        var save = new SaveBook(link.Id, 1, "publish", book);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.Post(cms, save)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reviewer.Post(cms, save with { Book = book with { Parts = [] } })).StatusCode);
        pages[0] = pages[0] with { Visible = false, Title = "Private notes" };
        part.Chapters[1] = part.Chapters[1] with { Visible = false };
        Array.Reverse(part.Chapters);
        (await editor.Post(cms, save with { Action = "save" })).EnsureSuccessStatusCode();
        Assert.Equal(3, (await Read()).Parts[0].Chapters.Length);
        Assert.Equal(HttpStatusCode.Conflict, (await reviewer.Post(cms, save)).StatusCode);
        (await reviewer.Post(cms, save with { Expected = 2 })).EnsureSuccessStatusCode();
        var live = (await Read()).Parts[0].Chapters;
        Assert.Equal(2, live.Length);
        Assert.Equal(bookmark, Assert.Single(live.Last().Pages).Id);
        Assert.DoesNotContain("Private notes", await (await guest.Get(path)).Content.ReadAsStringAsync());
        Assert.Throws<ArgumentException>(() => (book with { Parts = [part, part] }).Validate(true));
        (await reviewer.Post(cms, save with { Expected = 3, Action = "archive" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(path)).StatusCode);
    });
}

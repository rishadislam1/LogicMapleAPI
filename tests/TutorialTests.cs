using System;
using System.Linq;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Domain;
using LogicMaple.Modules.Learning.Infrastructure;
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
        Assert.All((await Read()).Parts.SelectMany(p => p.Chapters).SelectMany(c => c.Pages), p => Assert.Empty(p.Answer));
        var book = (await (await editor.Get(cms + "/" + link.Id)).Content.ReadFromJsonAsync<BookEdition>())!.Book;
        var part = Assert.Single(book.Parts);
        Assert.Equal(3, part.Chapters.Length);
        var pages = part.Chapters[0].Pages;
        var check = path + "/check/" + pages[0].Id;
        Assert.True(await (await editor.Post(check, pages[0].Answer)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<bool>());
        Assert.False(await (await editor.Post(check, "incorrect")).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<bool>());
        await scope.ServiceProvider.GetRequiredService<LearningDb>().Database.MigrateAsync();
        var admin = new Visitor(app);
        await admin.SignIn("free36@example.test", await Member(app, "free36@example.test", "administrator"));
        var comments = "v1/community/tutorial/" + link.Id;
        var comment = new PostChange("post", null, 0, "Can I use a spreadsheet?", 0, false);
        (await editor.Post(comments, comment)).EnsureSuccessStatusCode();
        Assert.Empty((await (await guest.Get(comments)).Content.ReadFromJsonAsync<ThreadPage>())!.Entries);
        var pending = Assert.Single((await (await editor.Get(comments)).Content.ReadFromJsonAsync<ThreadPage>())!.Entries);
        var decision = new ModerationChange(pending.Id, pending.Revision, "approve", "Useful question", "");
        (await admin.Post("v1/community/queue", decision)).EnsureSuccessStatusCode();
        var published = await (await guest.Get(comments)).Content.ReadAsStringAsync();
        Assert.Contains(comment.Text, published);
        Assert.DoesNotContain(editor.Id.ToString(), published);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post("v1/community/queue", decision)).StatusCode);
        var target = new ExamTarget(link.Id, 0, pages[0].Id);
        var publish = new PublishExam(target, new ExamBank([new("One","single",["a","b"],["a"],"First"),
            new("Two","short",[],["b"],"Second")], 1, 100, 1, 10, ""));
        (await admin.Post("v1/courses/studio/exams", publish)).EnsureSuccessStatusCode();
        var start = new ExamChange(target, "start", 0, 0, [], "");
        const string exams = "v1/courses/exams";
        var attempt = (await (await editor.Post(exams, start)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExamView>())!;
        Assert.Single(attempt.Questions);
        var failed = (await (await editor.Post(exams, start with { Action = "submit", Number = 1, Revision = 1, Answers = [["wrong"]] })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExamView>())!;
        Assert.Equal("failed", failed.State);
        Assert.Equal(HttpStatusCode.Conflict, (await editor.Post(exams, start with { Number = 1, Revision = 2 })).StatusCode);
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
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(comments)).StatusCode);
    });
}

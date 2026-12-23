using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Learning.Domain;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [Fact]
    public void AcademyInnerLayersAreIndependent()
    {
        foreach (var assembly in new[] { typeof(CourseDraft).Assembly, typeof(AcademyActor).Assembly })
            Assert.All(assembly.GetReferencedAssemblies(), dependency =>
                Assert.True(dependency.Name!.StartsWith("System.", StringComparison.Ordinal) ||
                    dependency.Name == "Learning.Domain", dependency.Name));
    }

    sealed class CourseEncoder : IVideoEncoder
    {
        public Task<Dictionary<string, byte[]>> Encode(byte[] source, int poster, CancellationToken ct) =>
            Task.FromResult(new Dictionary<string, byte[]> { ["master.m3u8"] = "#EXTM3U"u8.ToArray(), ["360-000.ts"] = [1] });
    }

    [PostgreSqlFact]
    public Task AcademyPublication() => AcademyScenario(false);

    [PostgreSqlFact]
    public Task AcademyDiscussion() => AcademyScenario(true);

    Task AcademyScenario(bool discussion) => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--Payments:Mode", "simulator", "--ConnectionStrings:Postgres", connection], h =>
            h.UseTestServer().ConfigureServices(s =>
            {
                s.AddSingleton<IMalwareScanner>(new Verdict());
                s.AddSingleton<IVideoEncoder>(new CourseEncoder());
            }));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Publishing.Infrastructure.PublishingDb>().Database.MigrateAsync();
        var accounts = scope.ServiceProvider.GetRequiredService<AccountsDb>();
        var media = scope.ServiceProvider.GetRequiredService<MediaDb>();
        var learning = scope.ServiceProvider.GetRequiredService<LearningDb>();
        await accounts.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Commerce.Infrastructure.CommerceDb>().Database.MigrateAsync();
        await media.Database.MigrateAsync();
        await learning.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Notifications.Infrastructure.NotificationsDb>().Database.MigrateAsync();
        Assert.False(learning.Database.HasPendingModelChanges());
        var guest = new Visitor(app);
        async Task<Visitor> User(string role)
        {
            var visitor = new Visitor(app);
            var email = role + "32@example.test";
            await visitor.SignIn(email, await Member(app, email, role == "student" ? null : role));
            return visitor;
        }
        var admin = await User("administrator");
        var author = await User("instructor");
        var learner = await User("student");
        var manager = await User("product-manager");
        const string root = "v1/courses";
        const string studio = root + "/studio";
        var teacher = new TeacherProfile(author.Id, "Instructor", "Biography", true, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.Post(studio + "/instructors", teacher)).StatusCode);
        (await admin.Post(studio + "/instructors", teacher)).EnsureSuccessStatusCode();
        var item = new CourseDraft(Guid.NewGuid(), author.Id, "Design", "Make a poster", "Art", "en", "beginner",
            ["Draw"], [], [new("Materials?", "Paper")], [new("BDT", 500)], null, [], [], 0);
        CourseChange Change(int expected, string action) => new(expected, action, item, null, "");
        async Task<CourseVersion> Save(Visitor visitor, CourseChange change) =>
            (await (await visitor.Post(studio, change)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<CourseVersion>())!;
        var first = await Save(author, Change(0, "draft"));
        item = item with { Id = first.Id };
        Assert.Equal(HttpStatusCode.BadRequest, (await author.Post(studio, Change(1, "submit"))).StatusCode);
        accounts.Grants.Add(new(manager.Id, ScopeKind.Product, first.Id, "product-manager"));
        await accounts.SaveChangesAsync();
        async Task<Guid> Upload(Visitor who, Guid? product)
        {
            var input = new OwnedVideo("Demo", 12, product, "en", 0, [new(0, 3, "Caption")], [new(0, "Start")], true);
            var created = (await (await who.Post("v1/media/video", input)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VideoStatus>())!;
            (await who.Post($"v1/media/video/{created.Id}/upload", new VideoChunk(0, "1234ftyp1234"u8.ToArray()))).EnsureSuccessStatusCode();
            await using var job = app.Services.CreateAsyncScope();
            Assert.True(await job.ServiceProvider.GetRequiredService<VideoJob>().Run(default));
            return created.Id;
        }
        var preview = await Upload(admin, null);
        var paid = await Upload(manager, first.Id);
        var resource = new Asset
        {
            Id = Guid.NewGuid(),
            Kind = Library.Paid,
            Scope = first.Id,
            State = "ready",
            Name = "worksheet.pdf",
            Type = "application/pdf",
            Owner = manager.Id,
            Metadata = new("course", "", "", "", null),
            Created = DateTimeOffset.UtcNow
        };
        resource.Objects.Add(new(resource.Id, "original", [1]));
        media.Assets.Add(resource);
        await media.SaveChangesAsync();
        var lesson = new CourseLesson(Guid.NewGuid(), "Shapes", 10, "Private content", paid, [resource.Id]);
        var next = new CourseLesson(Guid.NewGuid(), "Finish", 5, "Locked text", null, [], Guid.NewGuid());
        item = item with { Preview = paid, Sections = [new("First", [lesson, next])] };
        Assert.Equal(HttpStatusCode.BadRequest, (await author.Post(studio, Change(1, "submit"))).StatusCode);
        item = item with { Preview = preview };
        await Save(author, Change(1, "submit"));
        Assert.Equal(HttpStatusCode.Forbidden, (await author.Post(studio, Change(2, "approve"))).StatusCode);
        await Save(admin, Change(2, "approve"));
        var published = await (await guest.Get(root)).Content.ReadAsStringAsync();
        Assert.Contains(preview.ToString(), published);
        Assert.DoesNotContain("Private content", published);
        Assert.DoesNotContain(resource.Id.ToString(), published);
        Assert.DoesNotContain(paid.ToString(), published);
        var content = root + "/" + first.Id + "/content";
        var video = "v1/media/video/" + paid;
        var asset = $"v1/media/{resource.Id}/link?variant=original";
        (await guest.Get($"v1/media/video/{preview}/files/master.m3u8")).EnsureSuccessStatusCode();
        foreach (var url in new[] { content, video, video + "/files/captions.vtt", video + "/files/360-000.ts", asset, studio + "/" + first.Id + "/2" })
        {
            Assert.False((await guest.Get(url)).IsSuccessStatusCode);
            Assert.False((await learner.Get(url)).IsSuccessStatusCode);
        }
        var buyer = new Visitor(app);
        await buyer.SignIn("student35@example.test", await Member(app, "student35@example.test"));
        var study = root + "/learning/" + first.Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(study)).StatusCode);
        var cart = new CartInput([new ProductRef(RetailKind.Course, first.Id)], "BDT", null);
        var quote = (await (await buyer.Post("v1/retail/quotes", cart)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<RetailQuote>())!;
        (await buyer.Post("v1/retail/orders", new ConfirmOrder(quote.Id, quote.Totals.Total, "BDT", new("Fixture", "Test", "BD", null)))).EnsureSuccessStatusCode();
        var pay = "orders/" + quote.Id + "/payment";
        foreach (var action in new[] { "start", "success" })
            (await buyer.Post("v1/retail/" + pay, new PaymentCommand(Guid.NewGuid(), action, null, null))).EnsureSuccessStatusCode();
        if (discussion)
        {
            await DiscussionChecks(buyer, learner, author, await User("moderator"), guest, first.Id);
            (await admin.Post("v1/retail/admin/" + pay, new PaymentCommand(Guid.NewGuid(), "refund", null, null))).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get("v1/community/qa/" + first.Id)).StatusCode);
            return;
        }
        Assert.Contains(first.Id.ToString(), await (await buyer.Get(root + "/learning")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(study + "?lesson=" + next.Id)).StatusCode);
        Assert.DoesNotContain("Locked text", await (await buyer.Get(content)).Content.ReadAsStringAsync());
        var note = new StudyCommand(0, 3, "note", lesson.Id, "personal journal", null, null);
        (await buyer.Post(study, note)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Post(study, note)).StatusCode);
        var complete = note with { Revision = 1, Action = "complete" };
        (await buyer.Post(study, complete)).EnsureSuccessStatusCode();
        Assert.Contains("Locked text", await (await buyer.Get(study + "?lesson=" + next.Id)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(studio + "/progress")).StatusCode);
        var report = await (await author.Get(studio + "/progress")).EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        Assert.DoesNotContain("personal journal", report);
        Assert.Contains("50", report);
        (await buyer.Post(study, complete with { Revision = 2, Action = "schedule", Due = DateTimeOffset.UtcNow.AddDays(1), Zone = "Asia/Dhaka" })).EnsureSuccessStatusCode();
        var clock = new MediaClock();
        var reminders = new StudyReminders(learning, scope.ServiceProvider.GetRequiredService<ICourseMedia>(), clock);
        var notices = scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Notifications.Application.INoticeStore>();
        Task SendDue() => reminders.Send((member, product, key, ct) =>
            notices.AnnounceAsync(new(member, "study-reminder", product.ToString(), key), ct), default);
        await SendDue();
        Assert.Empty((await notices.PageAsync(buyer.Id, new(Limit: 10), default)).Items);
        clock.Now = DateTimeOffset.UtcNow.AddDays(2);
        await SendDue();
        await SendDue();
        Assert.Equal(first.Id.ToString(), Assert.Single((await notices.PageAsync(buyer.Id, new(Limit: 10), default)).Items).Detail);
        media.Entitlements.Add(new(learner.Id, first.Id, Library.Paid, DateTimeOffset.UtcNow.AddDays(1)));
        await media.SaveChangesAsync();
        (await learner.Get(asset)).EnsureSuccessStatusCode();
        (await learner.Get(video + "/files/captions.vtt")).EnsureSuccessStatusCode();
        (await learner.Post(root + "/wishlist", new WishlistChange(first.Id, true))).EnsureSuccessStatusCode();
        Assert.Equal("[]", await (await author.Get(root + "/wishlist")).Content.ReadAsStringAsync());
        item = item with { Title = "New title" };
        var original = item;
        var second = await Save(author, Change(0, "draft") with { Draft = item with { Id = Guid.NewGuid(), Title = "Colour" } });
        item = item with { Id = second.Id, Title = "Colour", Sections = [new("Colour", [lesson with { Video = null, Resources = [] }])] };
        await Save(author, Change(1, "submit"));
        await Save(admin, Change(2, "approve"));
        item = item with { Id = Guid.NewGuid(), Title = "Art bundle", Includes = [first.Id, second.Id], Sections = [], Preview = null };
        var bundle = await Save(admin, Change(0, "draft"));
        item = item with { Id = bundle.Id };
        await Save(admin, Change(1, "submit"));
        await Save(admin, Change(2, "approve"));
        Assert.Contains("Art bundle", await (await guest.Get(root)).Content.ReadAsStringAsync());
        var retail = scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Commerce.Application.IRetailSource>();
        var package = (await retail.Offers(default)).Single(o => o.Product.Id == bundle.Id);
        Assert.Equal(2, package.Grants.Length);
        Assert.Contains(package.Grants, g => g.Product.Id == first.Id && g.Edition == 3);
        Assert.Contains((await retail.Owned(learner.Id, default)), p => p.Id == first.Id);
        Assert.Single(await retail.History(first.Id, default));
        item = original;
        await Save(author, Change(3, "draft"));
        Assert.Equal(HttpStatusCode.Conflict, (await author.Post(studio, Change(3, "draft"))).StatusCode);
        (await learner.Post(study, note with { Action = "open" })).EnsureSuccessStatusCode();
        Assert.Contains("Design", await (await learner.Get(content)).Content.ReadAsStringAsync());
        await Save(author, Change(4, "submit"));
        await Save(admin, Change(5, "approve") with { Release = DateTimeOffset.UtcNow.AddDays(1) });
        Assert.DoesNotContain("New title", await (await guest.Get(root)).Content.ReadAsStringAsync());
        item = item with { Sections = [new("Changed", [lesson with { Body = "Revised text" }])] };
        await Save(author, Change(6, "draft"));
        await Save(author, Change(7, "submit"));
        await Save(admin, Change(8, "approve"));
        Assert.DoesNotContain("Revised text", await (await buyer.Get(study)).Content.ReadAsStringAsync());
        var target = new ExamTarget(first.Id, 9, lesson.Id);
        var bank = new ExamBank([
            new("Select one","single",["red","blue"],["red"],"Red is warm."),
            new("Select two","multi",["x","y","z"],["x","y"],"Two axes."),
            new("Name","short",[],["secret-solution"],"Private explanation.")], 3, 100, 2, 30, "Describe the method");
        var publish = new PublishExam(target, bank);
        const string exams = root + "/exams";
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(studio + "/exams", publish)).StatusCode);
        (await author.Post(studio + "/exams", publish)).EnsureSuccessStatusCode();
        var upgraded = (await (await buyer.Post(study, note with { Revision = 4, Action = "upgrade" })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<StudyView>())!;
        Assert.Equal(9, upgraded.Card.Edition);
        Assert.Empty(upgraded.Finished);
        Assert.Equal("personal journal", upgraded.Notes[lesson.Id]);
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Post(study, complete with { Revision = 5 })).StatusCode);
        var finish = complete with { Revision = 5, Edition = 9 };
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(study, finish)).StatusCode);
        var start = new ExamChange(target, "start", 0, 0, [], "");
        var firstAttempt = await (await buyer.Post(exams, start)).EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-solution", firstAttempt);
        Assert.DoesNotContain("Private explanation", firstAttempt);
        Assert.DoesNotContain("\"key\"", firstAttempt);
        await learning.Database.ExecuteSqlInterpolatedAsync($"UPDATE learning.attempts SET \"Until\"=now() WHERE \"Member\"={buyer.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Post(exams, start with { Action = "submit", Number = 1, Revision = 1 })).StatusCode);
        var attempt = (await (await buyer.Post(exams, start with { Number = 1, Revision = 1 })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExamView>())!;
        var answers = attempt.Questions.Select(q => q.Kind == "short" ? new[] { "Secret-solution" } : q.Kind == "multi" ? new[] { "y", "x" } : new[] { "red" }).ToArray();
        var autosave = new ExamChange(target, "save", 2, 1, answers, "My work");
        (await buyer.Post(exams, autosave)).EnsureSuccessStatusCode();
        var submit = autosave with { Action = "submit", Revision = 2 };
        var responses = await Task.WhenAll(buyer.Post(exams, submit), buyer.Post(exams, submit));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var grade = (await responses.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<ExamView>())!;
        Assert.Equal(100, grade.Score);
        Assert.Equal("review", grade.State);
        Assert.Contains(grade.Questions, q => q.Explanation == "Private explanation.");
        var issue = new CertificateAction(first.Id, 9, buyer.Id, "issue");
        const string certificates = root + "/certificates";
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.Post(certificates, issue)).StatusCode);
        var mark = new MarkExam(target, buyer.Id, 2, true, "Good method");
        (await author.Post(studio + "/mark", mark)).EnsureSuccessStatusCode();
        (await buyer.Post(study, finish)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(certificates, issue)).StatusCode);
        async Task<CertificateView> Issue() => (await (await admin.Post(certificates, issue)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<CertificateView>())!;
        var award = await Issue();
        Assert.Equal(award.Token, (await Issue()).Token);
        var verify = root + "/verify/" + award.Token;
        Assert.Contains("unknown", await (await guest.Get(verify)).Content.ReadAsStringAsync());
        (await buyer.Post(certificates, issue with { Action = "share" })).EnsureSuccessStatusCode();
        var publicData = await (await guest.Get(verify)).Content.ReadAsStringAsync();
        Assert.Contains("valid", publicData);
        Assert.DoesNotContain(buyer.Id.ToString(), publicData);
        Assert.DoesNotContain("My work", publicData);
        (await admin.Post(certificates, issue with { Action = "revoke" })).EnsureSuccessStatusCode();
        Assert.Contains("revoked", await (await guest.Get(verify)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Post(exams, start with { Number = 2, Revision = 4 })).StatusCode);
        (await admin.Post("v1/retail/admin/" + pay, new PaymentCommand(Guid.NewGuid(), "refund", null, null))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get("v1/community/qa/" + first.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(study)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(study, note)).StatusCode);
        await Save(admin, Change(9, "archive"));
        var remaining = await (await guest.Get(root)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Art bundle", remaining);
        Assert.DoesNotContain(first.Id.ToString(), remaining);
        Assert.Contains("Colour", remaining);
        Assert.Contains("Private content", await (await learner.Get(content)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await learner.Get(content + "?edition=4")).StatusCode);
    });
}

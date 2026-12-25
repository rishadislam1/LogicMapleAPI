using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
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
    private sealed class BriefScanner : IStudioScanner
    {
        public Task<bool> Clean(byte[] content, CancellationToken ct)
        {
            var text = Encoding.ASCII.GetString(content);
            if (text.Contains("offline")) throw new IOException("No scanner");
            return Task.FromResult(!text.Contains("infected"));
        }
    }

    private static MultipartFormDataContent Attachment(string name, string type, string text)
    {
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes(text));
        file.Headers.ContentType = new MediaTypeHeaderValue(type);
        return new() { { file, "file", name } };
    }

    [Theory]
    [InlineData("Domain")]
    [InlineData("Application")]
    [InlineData("Infrastructure")]
    public void StudioDependsOnNoOtherBusinessModule(string layer)
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
        var project = XDocument.Load(Path.Combine(root, "Modules", "StudioProjects", layer, $"StudioProjects.{layer}.csproj"));
        // Without a reference to accounts or student planning, a brief cannot be filled from a student profile.
        Assert.All(project.Descendants("ProjectReference"), x => Assert.Contains("StudioProjects.", x.Attribute("Include")!.Value));
    }

    [PostgreSqlFact]
    public Task StudioBriefsStayPrivateAndReachOnlyAssignedStaff() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IStudioScanner>(new BriefScanner())));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<StudioDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());

        var owner = await Person(app, "studioowner", "owner");
        var manager = await Person(app, "manager", "project-manager");
        var colleague = await Person(app, "colleague", "project-manager");
        var agent = await Person(app, "studioagent", "support");
        var client = await Person(app, "client");
        var stranger = await Person(app, "stranger");
        var visitor = new Visitor(app);

        var page = await Read<StudioPage>(visitor.Get("v1/studio/services"));
        Assert.Equal(EnquiryPolicy.Types, page.Services.Select(x => x.Kind));
        Assert.Empty(page.Samples);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Get("v1/studio/briefs/")).StatusCode);
        Assert.Empty(await Read<BriefView[]>(client.Get("v1/studio/briefs/")));

        var id = Guid.NewGuid();
        var brief = $"v1/studio/briefs/{id}";
        var empty = new Enquiry("", "", "", "BDT", null, null, null, "email", "");
        var full = new Enquiry("web-app", "A booking system for our clinic reception.", "Calendar, reminders", "BDT",
            50000, 90000, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(60), "email", "client@example.test");
        var draft = await Read<BriefView>(client.Put(brief, new SaveBrief(0, empty)));
        Assert.Equal(("draft", "", ""), (draft.State, draft.Enquiry!.Contact, draft.Enquiry.Goal));
        // A retried create and a retried save are answered, not duplicated.
        Assert.Equal(draft.Revision, (await Read<BriefView>(client.Put(brief, new SaveBrief(0, empty)))).Revision);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post(brief + "/submit", new SubmitBrief(draft.Revision, true))).StatusCode);
        draft = await Read<BriefView>(client.Put(brief, new SaveBrief(draft.Revision, full)));
        Assert.Equal(draft.Revision, (await Read<BriefView>(client.Put(brief, new SaveBrief(1, full)))).Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await client.Put(brief, new SaveBrief(1, full with { Goal = "Something else entirely." }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Put(brief,
            new SaveBrief(draft.Revision, full with { BudgetTo = 1 }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Put(brief, new SaveBrief(0, empty))).StatusCode);
        // Drafts are invisible to every member of staff.
        Assert.Empty(await Read<BriefView[]>(owner.Get("v1/admin/studio/briefs")));

        // Attachments: wrong type, disguised content and infected files are refused; an unscanned file is held.
        foreach (var (name, type, text) in new[] { ("run.exe", "application/octet-stream", "MZ not allowed here"),
            ("notes.pdf", "application/pdf", "just plain text here"), ("bad.pdf", "application/pdf", "%PDF- infected file") })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.Form(brief + "/files", Attachment(name, type, text))).StatusCode);
        await Read<BriefView>(client.Form(brief + "/files", Attachment("held.pdf", "application/pdf", "%PDF- offline file")));
        var attached = await Read<BriefView>(client.Form(brief + "/files", Attachment("plan.pdf", "application/pdf", "%PDF- good file")));
        attached = await Read<BriefView>(client.Form(brief + "/files", Attachment("plan.pdf", "application/pdf", "%PDF- good file")));
        Assert.Equal(["held.pdf:quarantined", "plan.pdf:clean"], attached.Files.Select(x => x.Name + ":" + x.State));
        var held = $"{brief}/files/{attached.Files[0].Id}";
        var plan = $"{brief}/files/{attached.Files[1].Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(held)).StatusCode);
        var download = await client.Get(plan);
        Assert.Equal((HttpStatusCode.OK, "private, no-store"), (download.StatusCode, download.Headers.CacheControl!.ToString().Replace("no-store, private", "private, no-store")));
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Get(plan)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Get(plan)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post(brief + "/submit", new SubmitBrief(attached.Revision, false))).StatusCode);
        var sent = await Read<BriefView>(client.Post(brief + "/submit", new SubmitBrief(attached.Revision, true)));
        var again = await Read<BriefView>(client.Post(brief + "/submit", new SubmitBrief(attached.Revision, true)));
        Assert.Equal((sent.Reference, sent.Revision, "submitted"), (again.Reference, again.Revision, again.State));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM studio.brief_events WHERE \"Action\"='submit'").SingleAsync());

        // Unauthorised staff and members.
        foreach (var person in new[] { agent, client, stranger })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await person.Get("v1/admin/studio/briefs")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await person.Get("v1/admin/studio/content")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.Get("v1/admin/studio/content")).StatusCode);
        var queued = Assert.Single(await Read<BriefView[]>(manager.Get("v1/admin/studio/briefs")));
        Assert.Equal(("", 0), (queued.Enquiry!.Contact, queued.Files.Length));
        Assert.Equal(HttpStatusCode.NotFound, (await manager.Get(plan)).StatusCode);
        Task<HttpResponseMessage> Triage(Visitor who, int revision, string action, string? email = null, string? message = null) =>
            who.Post($"v1/admin/studio/briefs/{id}", new TriageBrief(revision, action, email, message));
        Assert.Equal(HttpStatusCode.Forbidden, (await Triage(manager, sent.Revision, "decline", null, "No")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Triage(manager, sent.Revision, "assign", "colleague43@example.test")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Triage(owner, sent.Revision, "assign", "stranger43@example.test")).StatusCode);
        var assigned = await Read<BriefView>(Triage(owner, sent.Revision, "assign", "manager43@example.test"));
        Assert.Empty(await Read<BriefView[]>(colleague.Get("v1/admin/studio/briefs")));
        Assert.Equal(HttpStatusCode.NotFound, (await Triage(colleague, assigned.Revision, "review")).StatusCode);
        Assert.Equal("client@example.test", Assert.Single(await Read<BriefView[]>(manager.Get("v1/admin/studio/briefs"))).Enquiry!.Contact);
        Assert.Equal(HttpStatusCode.OK, (await manager.Get(plan)).StatusCode);

        // The client can answer a question, then withdraw and take the details with them.
        var asked = await Read<BriefView>(Triage(manager, assigned.Revision, "ask", null, "Which calendar do you use?"));
        Assert.Equal("needs-info", asked.State);
        var answered = await Read<BriefView>(client.Put(brief, new SaveBrief(asked.Revision, full with { Features = "Google Calendar" })));
        var resent = await Read<BriefView>(client.Post(brief + "/submit", new SubmitBrief(answered.Revision, true)));
        Assert.Equal((sent.Reference, "submitted"), (resent.Reference, resent.State));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.Post(brief + "/withdraw", new ReviseBrief(resent.Revision))).StatusCode);
        var withdrawn = await Read<BriefView>(client.Post(brief + "/withdraw", new ReviseBrief(resent.Revision)));
        Assert.Equal("withdrawn", withdrawn.State);
        await Read<BriefView>(client.Post(brief + "/withdraw", new ReviseBrief(resent.Revision)));
        Assert.Equal(HttpStatusCode.NotFound, (await client.Get(plan)).StatusCode);
        Assert.Empty(await Read<BriefView[]>(manager.Get("v1/admin/studio/briefs")));
        Assert.Null(Assert.Single(await Read<BriefView[]>(owner.Get("v1/admin/studio/briefs"))).Enquiry);
        Assert.Equal(HttpStatusCode.Conflict, (await Triage(owner, withdrawn.Revision, "review")).StatusCode);

        // Spam limit: three new briefs a day, counting the one withdrawn.
        for (var n = 0; n < 3; n++)
        {
            var next = $"v1/studio/briefs/{Guid.NewGuid()}";
            var saved = await Read<BriefView>(client.Put(next, new SaveBrief(0, full)));
            Assert.Equal(n < 2 ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests,
                (await client.Post(next + "/submit", new SubmitBrief(saved.Revision, true))).StatusCode);
        }

        // Published wording is editable; a work sample needs the client's recorded approval.
        var service = page.Services[0] with { En = page.Services[0].En with { Summary = "Fast, accessible websites." } };
        await Read<ServiceView>(owner.Put("v1/admin/studio/services", service));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Put("v1/admin/studio/services", service)).StatusCode);
        var sample = $"v1/admin/studio/samples/{Guid.NewGuid()}";
        var work = new SampleInput(0, "website", "Clinic website", "A booking page.", null, null, null, null, true);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Put(sample, work)).StatusCode);
        work = work with { ApprovedBy = "A. Client", ApprovedOn = DateOnly.FromDateTime(DateTime.UtcNow), ApprovalReference = "Email of today" };
        var stored = await Read<SampleView>(owner.Put(sample, work));
        page = await Read<StudioPage>(visitor.Get("v1/studio/services"));
        Assert.Equal(("Fast, accessible websites.", "Clinic website"), (page.Services[0].En.Summary, Assert.Single(page.Samples).Title));
        // Withdrawing approval removes it from the public page.
        await Read<SampleView>(owner.Put(sample, stored.Sample with { ApprovedBy = null, Published = false }));
        Assert.Empty((await Read<StudioPage>(visitor.Get("v1/studio/services"))).Samples);
    });
}

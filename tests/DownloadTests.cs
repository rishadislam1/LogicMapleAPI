using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Tools.CsvCleanup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class FakeScanner : IBuildScanner
    {
        public bool Down, Infected;
        public Task<bool> Clean(byte[] content, CancellationToken ct) => Down ? throw new IOException("down") : Task.FromResult(!Infected);
    }

    // Carries the installed tool's synchronous calls to the in-memory server.
    private sealed class ToServer(HttpClient server) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct) =>
            SendAsync(request, ct).GetAwaiter().GetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var copy = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Content = new ByteArrayContent(await request.Content!.ReadAsByteArrayAsync(ct))
            };
            copy.Content.Headers.ContentType = request.Content.Headers.ContentType;
            return await server.SendAsync(copy, ct);
        }
    }

    private static byte[] Package(string entry, string text)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(entry).Open()))
            writer.Write(text);
        return bytes.ToArray();
    }

    private static Task<HttpResponseMessage> Upload(Visitor who, Guid tool, string version, byte[] package)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(version), "version" },
            { new StringContent("Unzip, then run dotnet logicmaple-csv.dll --help."), "guide" },
            { new ByteArrayContent(package), "file", "package.zip" }
        };
        return who.Form("v1/downloads/admin/" + tool, form);
    }

    [Fact]
    public void BuildPolicies()
    {
        Assert.Throws<ArgumentException>(() => BuildPolicy.Next(BuildPolicy.Quarantined, "release", true));
        Assert.Throws<ArgumentException>(() => BuildPolicy.Next(BuildPolicy.Rejected, "release", true));
        Assert.Throws<ArgumentException>(() => BuildPolicy.Next(BuildPolicy.Clean, "release", false));
        Assert.Equal(BuildPolicy.Released, BuildPolicy.Next(BuildPolicy.Withdrawn, "release", true));
        var bought = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        Assert.True(BuildPolicy.Covers(bought, 12, bought.AddMonths(12)));
        Assert.False(BuildPolicy.Covers(bought, 12, bought.AddMonths(12).AddSeconds(1)));
    }

    [PostgreSqlFact]
    public Task PurchasedDownloadsUpdatesAndSupport() => WithDatabaseAsync(async (_, connection) =>
    {
        var scanner = new FakeScanner();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IBuildScanner>(scanner)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await MigrateShop(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        Assert.False(db.Database.HasPendingModelChanges());
        var owner = await Person(app, "shopowner", "administrator");
        var reviewer = await Person(app, "shopreviewer", "reviewer");
        var agent = await Person(app, "agent", "support");
        var buyer = await Person(app, "keeper");
        var quiet = await Person(app, "quiet");
        var tool = await PublishTool(owner, reviewer);
        var offer = await Read<LicenceOffer>(owner.Post("v1/licensing/admin/offers",
            new LicenceOffer(Guid.Empty, tool.Card.Id, "CSV Cleanup, one seat", 1, 450, [], true, 0)));
        foreach (var person in new[] { buyer, quiet })
        {
            var order = await Buy(person, new(RetailKind.ToolLicence, offer.Id));
            (await Pay(person, order, "start")).EnsureSuccessStatusCode();
            (await Pay(person, order, "success")).EnsureSuccessStatusCode();
        }
        const string root = "v1/downloads/";
        var version = ToolDraft().Version;
        var package = Package("logicmaple-csv.dll", "first");

        // A file without a scan verdict stays in quarantine; an unsafe one is rejected.
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(agent, tool.Card.Id, version, package)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(buyer, tool.Card.Id, version, package)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(owner, tool.Card.Id, version, Package("../escape", "x"))).StatusCode);
        scanner.Down = true;
        var build = await Read<BuildView>(Upload(owner, tool.Card.Id, version, package));
        Assert.Equal("quarantined", build.State);
        Task<HttpResponseMessage> Act(Visitor who, Guid id, string action) => who.Post(root + "admin/builds/" + id, new BuildAction(action, "Release check"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(reviewer, build.Id, "release")).StatusCode);
        var licence = Assert.Single(await Read<LibraryItem[]>(buyer.Get(root + "library")));
        Assert.Empty(licence.Builds);
        Task<HttpResponseMessage> Link(Visitor who, Guid id) => who.Post(root + "links", new { licence = licence.Licence, build = id });
        Assert.Equal(HttpStatusCode.Forbidden, (await Link(buyer, build.Id)).StatusCode);
        scanner.Down = false;
        Assert.Equal("clean", (await Read<BuildView>(Act(owner, build.Id, "scan"))).State);
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(owner, build.Id, "release")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Act(agent, build.Id, "release")).StatusCode);
        // Each release gate closes its own action only, and nobody can talk their way past a closed one.
        app.Configuration["Gates:ToolRelease"] = "false";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Act(reviewer, build.Id, "release")).StatusCode);
        app.Configuration["Gates:ToolRelease"] = "true";
        (await Act(reviewer, build.Id, "release")).EnsureSuccessStatusCode();
        app.Configuration["Gates:Downloads"] = "false";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Link(buyer, build.Id)).StatusCode);
        Assert.Single(await Read<LibraryItem[]>(buyer.Get(root + "library")));
        app.Configuration["Gates:Downloads"] = "true";

        // Purchased files are private, checked and never cacheable.
        async Task<string> Url() => (await (await Link(buyer, build.Id)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<Dictionary<string, string>>())!["url"]["/api/".Length..];
        var url = await Url();
        var download = await buyer.Get(url);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Contains("no-store", download.Headers.CacheControl!.ToString());
        Assert.True(download.Headers.CacheControl.Private);
        var bytes = await download.Content.ReadAsByteArrayAsync();
        Assert.Equal(package, bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), download.Headers.GetValues("X-Content-SHA256").Single());
        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await quiet.Get(url)).StatusCode);
        var expired = app.Services.GetRequiredService<ISignedAccess>()
            .Issue(new(build.Id, buyer.Id, "tool-build", DateTimeOffset.UtcNow.AddSeconds(-1))).Url.Split('#')[1];
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(root + "file?ticket=" + Uri.EscapeDataString(expired))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(root + "file?ticket=forged")).StatusCode);

        // Update notices go only to members who want them, once, and install nothing.
        (await quiet.Put("v1/notifications/preferences", new SaveContact(0, ContactChoices.Default with { InboxOff = ["news", "tools"] })))
            .EnsureSuccessStatusCode();
        Task<HttpResponseMessage> Notify(Visitor who) => who.Post(root + "admin/builds/" + build.Id + "/notify", new { });
        Assert.Equal(HttpStatusCode.Forbidden, (await Notify(agent)).StatusCode);
        var announced = await Read<Dictionary<string, int>>(Notify(reviewer));
        Assert.Equal((2, 1), (announced["eligible"], announced["delivered"]));
        (await Notify(reviewer)).EnsureSuccessStatusCode();
        Assert.Single((await buyer.Notices()).Items, x => x.Kind == "tool-update");
        Assert.DoesNotContain((await quiet.Notices()).Items, x => x.Kind == "tool-update");

        // A newer release can be withdrawn; the earlier one stays available.
        var next = ToolDraft() with { Version = "1.1.0", Changes = "Second release" };
        var current = tool;
        foreach (var (who, action) in new[] { (owner, "save"), (owner, "submit"), (reviewer, "publish") })
            current = await Read<ToolDetail>(who.Post("v1/automation/admin", new ToolCommand(current.Card.Id, "csv-cleanup",
                current.Card.Revision, action, action == "save" ? next : null)));
        var second = await Read<BuildView>(Upload(owner, tool.Card.Id, "1.1.0", Package("logicmaple-csv.dll", "second")));
        (await Act(reviewer, second.Id, "release")).EnsureSuccessStatusCode();
        var secondUrl = (await (await Link(buyer, second.Id)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<Dictionary<string, string>>())!["url"]["/api/".Length..];
        (await Act(reviewer, second.Id, "withdraw")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(secondUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Link(buyer, second.Id)).StatusCode);
        var builds = Assert.Single(await Read<LibraryItem[]>(buyer.Get(root + "library"))).Builds;
        Assert.True(builds.Single(x => x.Id == second.Id).Withdrawn);
        Assert.True(builds.Single(x => x.Id == build.Id).Eligible);
        Assert.Equal(HttpStatusCode.OK, (await buyer.Get(await Url())).StatusCode);

        // A release after the support window is not covered.
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE commerce.tool_builds SET \"Released\" = now() + interval '3 years' WHERE \"Id\" = {build.Id}");
        Assert.False(Assert.Single(await Read<LibraryItem[]>(buyer.Get(root + "library"))).Builds.Single(x => x.Id == build.Id).Eligible);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(url)).StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE commerce.tool_builds SET \"Released\" = now() WHERE \"Id\" = {build.Id}");

        // Activation and local output: the installed tool exports a file only with the server's consent.
        var folder = Directory.CreateTempSubdirectory("lm output ").FullName;
        try
        {
            var bridge = new HttpClient(new ToServer(app.GetTestClient()));
            var installed = new Licence(bridge, Path.Combine(folder, "licence.json"));
            var input = Path.Combine(folder, "customers.csv");
            var output = Path.Combine(folder, "clean.csv");
            File.WriteAllText(input, "name,email\n Ada ,ada@example.test\n Ada ,ada@example.test\n");
            int Export(string target) => Cli.Run([input, "--output", target, "--key", "email"], TextWriter.Null, TextWriter.Null, installed.Check);
            Assert.Equal(Cli.NotLicensed, Export(output));
            var code = await Read<ActivationCode>(buyer.Post("v1/licensing/codes", new { licence = licence.Licence }));
            Assert.Null(installed.Activate("https://localhost", code.Code, "Office"));
            Assert.Equal(Cli.Ok, Export(output));
            Assert.Equal("name,email\r\nAda,ada@example.test\r\n", File.ReadAllText(output).Replace("\r\n", "\n").Replace("\n", "\r\n"));

            // Support can read the ticket and the licence, and nothing beyond that.
            Assert.Equal(HttpStatusCode.NotFound, (await quiet.Post("v1/me/support/",
                new TicketChange(null, 0, "Not mine", "Help", false, licence.Licence))).StatusCode);
            var ticket = await Read<SupportTicket>(buyer.Post("v1/me/support/",
                new TicketChange(null, 0, "Export question", "The export stopped.", false, licence.Licence)));
            Assert.Contains(licence.Licence.ToString(), ticket.Context);
            await Read<SupportTicket>(buyer.Post("v1/me/support/", new TicketChange(null, 0, "Course question", "A course page.", false)));
            Assert.Equal("Export question", Assert.Single(await Read<SupportTicket[]>(agent.Get("v1/admin/support/"))).Subject);
            Assert.Equal(2, (await Read<SupportTicket[]>(owner.Get("v1/admin/support/"))).Length);
            await Read<SupportTicket>(agent.Post("v1/admin/support/", new TicketChange(ticket.Id, ticket.Version, "", "Please update.", false)));
            Assert.Equal(HttpStatusCode.OK, (await agent.Get("v1/licensing/admin?q=" + licence.Licence)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await agent.Get("v1/licensing/admin")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await agent.Get("v1/licensing/admin/offers")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await agent.Post("v1/licensing/admin",
                new { licence = licence.Licence, action = "revoke", reason = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Act(agent, build.Id, "withdraw")).StatusCode);

            // Revocation ends an already issued link, further links and the installed tool's export.
            var live = await Url();
            (await owner.Post("v1/licensing/admin", new { licence = licence.Licence, action = "revoke", reason = "Test" })).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(live)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Link(buyer, build.Id)).StatusCode);
            Assert.Equal(Cli.NotLicensed, Export(Path.Combine(folder, "after.csv")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM commerce.build_audit"));
    });
}

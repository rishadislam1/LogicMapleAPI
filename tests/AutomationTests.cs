using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static Automation ToolDraft(string version = "1.0.0") => new("CSV Cleanup", "Cleans CSV files.", "Data", "Deduplicate contacts",
        ["Windows", "Linux"], ["csv"], 500m, ".NET 10", ".NET 10 runtime", "Reads the chosen file only", "One-time licence",
        "Version 1 updates", 12, "a,a", "a", version, "First release",
        ["data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="], []);

    [Fact]
    public void ToolReleaseRules()
    {
        ToolDraft().Validate(true);
        new Automation("Draft", "", "", "", [], [], 0, "", "", "", "", "", 0, "", "", "", "", [], []).Validate(false);
        Assert.Throws<ArgumentException>(() => (ToolDraft() with { Version = "" }).Validate(true));
        Assert.Throws<ArgumentException>(() => (ToolDraft() with { Screenshots = [] }).Validate(true));
        Assert.Throws<ArgumentException>(() => (ToolDraft() with { Systems = ["Plan9"] }).Validate(false));
        Assert.Throws<ArgumentException>(() => ToolWorkflow.Next("review", "publish", false));
        Assert.Throws<ArgumentException>(() => ToolWorkflow.Next("draft", "publish", true));
    }

    [PostgreSqlFact]
    public Task ToolCatalogueDraftsFiltersAndArchive() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], h => h.UseTestServer());
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<PublishingDb>().Database.MigrateAsync();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        async Task<Visitor> Login(string name, string? role = null)
        {
            var visitor = new Visitor(app);
            var email = name + "41@example.test";
            await visitor.SignIn(email, await Member(app, email, role));
            return visitor;
        }
        var owner = await Login("owner", "administrator");
        var reviewer = await Login("reviewer", "reviewer");
        var buyer = await Login("buyer");
        var guest = new Visitor(app);
        const string root = "v1/automation";
        async Task<ToolDetail> Step(Visitor who, ToolDetail? current, string action, Automation? product = null)
        {
            var response = await who.Post(root + "/admin", new ToolCommand(current?.Card.Id, "csv-cleanup", current?.Card.Revision ?? 0, action, product));
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<ToolDetail>())!;
        }
        async Task<int> Count(string query) => (await (await guest.Get(root + query)).Content.ReadFromJsonAsync<ToolPage>())!.Items.Length;

        var tool = await Step(owner, null, "save", ToolDraft());
        Assert.Equal(0, await Count(""));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(root + "/products/csv-cleanup")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(root + "/admin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(root + "/admin", new ToolCommand(null, "other", 0, "save", ToolDraft()))).StatusCode);
        tool = await Step(owner, tool, "submit");
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Post(root + "/admin",
            new ToolCommand(tool.Card.Id, "csv-cleanup", tool.Card.Revision, "publish", null))).StatusCode);
        tool = await Step(reviewer, tool, "publish");

        Assert.Equal(1, await Count("?os=Linux&format=csv&category=data&useCase=contacts&min=500&max=500"));
        Assert.Equal(0, await Count("?os=macOS"));
        Assert.Equal(0, await Count("?format=xlsx"));
        Assert.Equal(0, await Count("?min=501"));
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.Get(root + "?os=Plan9")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.Get(root + "?min=9&max=1")).StatusCode);

        // A newer draft stays invisible; the published revision is still served.
        tool = await Step(owner, tool, "save", ToolDraft("1.1.0") with { Title = "Secret title" });
        var seen = await (await guest.Get(root + "/products/csv-cleanup")).Content.ReadFromJsonAsync<ToolDetail>();
        Assert.Equal("CSV Cleanup", seen!.Card.Title);
        tool = await Step(owner, tool, "submit");
        tool = await Step(reviewer, tool, "publish");
        Assert.Equal(["1.1.0", "1.0.0"], tool.History.Select(x => x.Version));
        tool = await Step(owner, tool, "archive");
        Assert.Equal(0, await Count(""));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Get(root + "/products/csv-cleanup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Get(root + "/products/csv-cleanup")).StatusCode);
    });
}

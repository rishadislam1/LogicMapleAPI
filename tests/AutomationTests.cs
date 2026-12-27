using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static readonly Automation Cleaner = new("Column cleaner", "Trim spaces", "Data", "Clean tables", ["Windows"],
        ["csv"], 500m, "Windows 11", "None", "Selected folder", "One device", "Minor updates", 12,
        " A ", "A", "1.0.0", "Initial release",
        ["data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="], []);

    [Fact]
    public void AutomationReleaseGuards()
    {
        Cleaner.Validate(true);
        Assert.Throws<ArgumentException>(() => (Cleaner with { Systems = ["DOS"] }).Validate(true));
        Assert.Throws<ArgumentException>(() => (Cleaner with { Version = "" }).Validate(true));
        Assert.Throws<ArgumentException>(() => (Cleaner with { Screenshots = [] }).Validate(true));
        Assert.Throws<ArgumentException>(() => ToolWorkflow.Next("draft", "publish", true));
    }

    [PostgreSqlFact]
    public Task AutomationCatalogueLifecycle() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        async Task<Visitor> Login(string name, string? role)
        {
            var visitor = new Visitor(app);
            var email = name + "41@example.test";
            await visitor.SignIn(email, await Member(app, email, role));
            return visitor;
        }
        var admin = await Login("author", "administrator");
        var reviewer = await Login("reviewer", "reviewer");
        var buyer = await Login("reader", null);
        const string root = "v1/automation";
        const string edit = root + "/admin";
        const string path = root + "/products/clean";
        var draft = new ToolCommand(null, "clean", 0, "save", Cleaner with { Version = "" });
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(edit, draft)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(edit + "/clean")).StatusCode);
        var saved = await admin.Post(edit, draft);
        var id = (await saved.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ToolDetail>())!.Card.Id;
        ToolCommand Cmd(int version, string action, Automation? data = null) => new(id, "clean", version, action, data);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Get(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(edit, Cmd(1, "submit"))).StatusCode);
        (await admin.Post(edit, Cmd(1, "save", Cleaner))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.Post(edit, Cmd(1, "save", Cleaner))).StatusCode);
        (await admin.Post(edit, Cmd(2, "submit"))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(edit, Cmd(3, "publish"))).StatusCode);
        (await reviewer.Post(edit, Cmd(3, "publish"))).EnsureSuccessStatusCode();
        async Task<ToolPage> Find(string query) =>
            (await (await buyer.Get(root + query)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ToolPage>())!;
        Assert.Single((await Find("?category=Data&useCase=tables&format=CSV&os=Windows&min=500&max=500")).Items);
        Assert.Empty((await Find("?os=Linux")).Items);
        Assert.Empty((await Find("?max=499")).Items);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Get(root + "?os=DOS")).StatusCode);
        (await admin.Post(edit, Cmd(4, "save", Cleaner with { Title = "Secret", Version = "1.1.0" }))).EnsureSuccessStatusCode();
        Assert.Empty((await Find("?q=Secret")).Items);
        Assert.Equal("Column cleaner", (await (await buyer.Get(path)).Content.ReadFromJsonAsync<ToolDetail>())!.Product.Title);
        (await admin.Post(edit, Cmd(5, "submit"))).EnsureSuccessStatusCode();
        (await reviewer.Post(edit, Cmd(6, "publish"))).EnsureSuccessStatusCode();
        (await admin.Post(edit, Cmd(7, "archive"))).EnsureSuccessStatusCode();
        Assert.Empty((await Find("")).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Get(path)).StatusCode);
        var order = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO commerce.orders VALUES ({order},{buyer.Id},'TEST41',now(),'BDT',500,NULL,jsonb_build_object());
            INSERT INTO commerce.payments ("Order","Gateway","Transaction","State","Revision") VALUES ({order},'fixture','test41','paid',1);
            INSERT INTO commerce.rights VALUES ({order},{id},{id},1,{buyer.Id},true);
            """);
        var archived = await (await buyer.Get(path)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ToolDetail>();
        Assert.Equal(2, archived!.History.Length);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get(path)).StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE commerce.rights SET \"Active\"=false WHERE \"Order\"={order}");
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Get(path)).StatusCode);
    });
}

using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;
using System.Net;
using System.Net.Http.Json;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed record Figure(string Area, string Metric, string Detail, decimal Value);
    private sealed record Figures(Figure[] Rows);

    [PostgreSqlFact]
    public Task OperationsReportsReconcileAndStayScoped() => WithDatabaseAsync(async (_, connection) =>
    {
        var source = new OffersFixture();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IRetailSource>(source)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var accounts = services.GetRequiredService<AccountsDb>();
        await accounts.Database.MigrateAsync();
        Assert.False(accounts.Database.HasPendingModelChanges());
        foreach (var context in new[] { typeof(LogicMaple.Modules.Directory.Infrastructure.DirectoryDb), typeof(NotificationsDb), typeof(MediaDb), typeof(CommerceDb), typeof(LearningDb),
            typeof(PublishingDb), typeof(IngestionDb), typeof(AdmissionsDb), typeof(StudioDb) })
            await ((DbContext)services.GetRequiredService(context)).Database.MigrateAsync();

        async Task<Visitor> Login(string name, string? role = null)
        {
            var visitor = new Visitor(app);
            var email = name + "49@example.test";
            await visitor.SignIn(email, await Member(app, email, role));
            return visitor;
        }
        var buyer = await Login("buyer");
        var finance = await Login("finance", "finance");
        var support = await Login("support", "support");
        var reviewer = await Login("reviewer", "reviewer");
        var owner = await Login("boss", "owner");

        async Task<Guid> Purchase(ProductRef product)
        {
            var q = (await (await buyer.Post("v1/retail/quotes", new CartInput([product], "BDT", null))).EnsureSuccessStatusCode()
                .Content.ReadFromJsonAsync<RetailQuote>())!;
            (await buyer.Post("v1/retail/orders", new ConfirmOrder(q.Id, q.Totals.Total, "BDT", new("Fixture", "Test", "BD", null)))).EnsureSuccessStatusCode();
            return q.Id;
        }
        async Task Pay(Guid order, string action, bool admin = false, Guid? line = null, decimal? amount = null) =>
            (await (admin ? finance : buyer).Post($"v1/retail/{(admin ? "admin/" : "")}orders/{order}/payment",
                new PaymentCommand(Guid.NewGuid(), action, line, amount))).EnsureSuccessStatusCode();
        var first = await Purchase(source.Course);
        await Pay(first, "start");
        await Pay(first, "delay");
        await Pay(first, "reconcile", true);
        await Purchase(source.Bundle);   // placed and never paid
        await Pay(first, "refund", true, source.Course.Id, 4);

        var lesson = Guid.NewGuid();
        var teacher = Guid.NewGuid();
        await services.GetRequiredService<LearningDb>().Database.ExecuteSqlAsync($"""
            INSERT INTO learning.editions ("Id","Revision","Instructor","Title","State","Content","Actor","Written","Feedback")
            VALUES ({lesson},1,{teacher},'Fixture','approved',jsonb_build_object(),{teacher},now(),'');
            INSERT INTO learning.enrolments ("Member","Product","Edition","Revision","Work","Completed","Total","Updated","Zone","Reminder")
            VALUES ({buyer.Id},{lesson},1,1,jsonb_build_object(),4,4,now(),'UTC',{Guid.NewGuid()}),
                   ({owner.Id},{lesson},1,1,jsonb_build_object(),1,4,now(),'UTC',{Guid.NewGuid()});
            """);

        static async Task<T> Read<T>(Task<HttpResponseMessage> request) =>
            (await (await request).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<T>())!;
        const string root = "v1/operations/";
        async Task<Figure[]> Report(Visitor who, string query = "") => (await Read<Figures>(who.Get(root + "report" + query))).Rows;
        decimal Value(Figure[] rows, string metric, string detail = "BDT") => rows.Single(x => x.Metric == metric && x.Detail == detail).Value;

        // Sales must equal what the order ledger and its verified events say.
        var money = await Report(finance);
        var ledger = await services.GetRequiredService<CommerceDb>().Database.SqlQuery<decimal>($"""
            SELECT sum(CASE e."Kind" WHEN 'paid' THEN o."Total" ELSE -e."Amount" END) AS "Value"
            FROM commerce.payment_events e JOIN commerce.orders o ON o."Id" = e."Order" WHERE e."Kind" IN ('paid','refund-refunded','lost')
            """).SingleAsync();
        Assert.Equal(ledger, Value(money, "net-sales"));
        Assert.Equal((1m, 4m), (Value(money, "paid-orders"), Value(money, "refunded")));
        Assert.Equal((2m, 1m), (Value(money, "orders-placed", "orders"), Value(money, "orders-paid", "orders")));
        Assert.Equal(Value(money, "gross-sales"), money.Single(x => x.Area == "course-sales" && x.Metric == "line-total").Value);

        // Completion must match the enrolment records.
        var all = await Report(owner);
        Assert.Equal((2m, 1m, 50m), (Value(all, "enrolments", "all time"), Value(all, "completed", "all time"),
            Value(all, "completion-percent", "completed of enrolments")));

        // Each role sees only its own areas, and cannot ask for another one.
        Assert.DoesNotContain(money, x => x.Area is "support" or "coverage" or "completion" or "consent");
        Assert.All(await Report(support), x => Assert.Contains(x.Area, new[] { "support", "downloads" }));
        Assert.All(await Report(reviewer), x => Assert.Contains(x.Area, new[] { "content", "coverage", "imports", "errors", "search-gaps" }));
        foreach (var (who, path) in new[] { (buyer, "report"), (support, "report?area=sales"), (reviewer, "export?area=sales"),
            (finance, "export?area=consent"), (finance, "admin/system"), (support, "admin/requests"), (reviewer, "admin/exports") })
            Assert.Equal(HttpStatusCode.Forbidden, (await who.Get(root + path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Get(root + "report?from=2020-01-01&to=2026-01-01")).StatusCode);
        Assert.Empty((await Report(finance, "?from=2020-01-01&to=2020-02-01")).Where(x => x.Area == "sales"));

        // Exports carry no buyer identity and are written to the audit log.
        var csv = await (await finance.Get(root + "export?area=sales")).EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        Assert.StartsWith("Area,Metric,Detail,Value", csv);
        Assert.DoesNotContain("example.test", csv);
        Assert.Contains("export:sales:", await (await owner.Get(root + "admin/exports")).Content.ReadAsStringAsync());

        // A search that finds nothing is counted only after the member allows analytics, and only as plain words.
        async Task Search(string q) => (await buyer.Get("v1/search?q=" + Uri.EscapeDataString(q))).EnsureSuccessStatusCode();
        await Search("zzz marine archaeology");
        Assert.Empty(await accounts.SearchGaps.ToArrayAsync());
        await accounts.Users.Where(x => x.Id == buyer.Id).ExecuteUpdateAsync(x => x.SetProperty(m => m.Analytics, true));
        await Search("zzz marine archaeology");
        await Search("zzz marine archaeology");
        await Search("zzz someone@example.test");
        await Search("zzz 01700000000");
        var gap = Assert.Single(await accounts.SearchGaps.AsNoTracking().ToArrayAsync());
        Assert.Equal(("zzz marine archaeology", 2), (gap.Query, gap.Count));

        // Data requests: one open request of a kind, resolved once, by an administrator.
        (await buyer.Post(root + "requests", new { kind = "export" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await buyer.Post(root + "requests", new { kind = "export" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post(root + "requests", new { kind = "other" })).StatusCode);
        var id = (await accounts.DataRequests.AsNoTracking().SingleAsync()).Id;
        var done = new { state = "completed", note = "Sent the copy." };
        Assert.Equal(HttpStatusCode.Forbidden, (await finance.Post($"{root}admin/requests/{id}", done)).StatusCode);
        (await owner.Post($"{root}admin/requests/{id}", done)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Post($"{root}admin/requests/{id}", done)).StatusCode);
        Assert.Contains("completed", await (await buyer.Get(root + "requests/mine")).Content.ReadAsStringAsync());
        var system = await (await owner.Get(root + "admin/system")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Password", system);
        Assert.Contains("simulator", system);
    });
}

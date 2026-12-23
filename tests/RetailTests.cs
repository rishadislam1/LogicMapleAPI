using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class OffersFixture : IRetailSource
    {
        public readonly ProductRef Course = new(RetailKind.Course, Guid.NewGuid());
        public readonly ProductRef Other = new(RetailKind.Course, Guid.NewGuid());
        public readonly ProductRef Bundle = new(RetailKind.Bundle, Guid.NewGuid());
        public int Edition = 1;
        public bool Purchased;

        public Task<RetailProduct[]> Offers(CancellationToken ct)
        {
            ItemGrant Grant(ProductRef p) => new(p, Edition, "course-access");
            return Task.FromResult<RetailProduct[]>([
                new(Course, "Design", Edition, [new("BDT", 100.05m)], [Grant(Course)]),
                new(Other, "Art", Edition, [new("USD", 8)], [Grant(Other)]),
                new(Bundle, "Both", Edition, [new("BDT", 150)], [Grant(Course), Grant(Other)])]);
        }
        public Task<HashSet<ProductRef>> Owned(Guid member, CancellationToken ct) =>
            Task.FromResult(Purchased ? new HashSet<ProductRef> { Course } : []);
        public Task<PriceEntry[]> History(Guid id, CancellationToken ct) => Task.FromResult(Array.Empty<PriceEntry>());
    }

    [Fact]
    public async Task RetailPricingRules()
    {
        var source = new OffersFixture();
        var products = await source.Offers(default);
        RetailTotals Price(params ProductRef[] items) => Retail.Calculate(new(items, "BDT", "SAVE"), products, new HashSet<ProductRef>(), 1, 10, 5);
        Assert.Throws<ArgumentException>(() => Price(source.Course, source.Course));
        Assert.Throws<ArgumentException>(() => Price(source.Course, source.Other));
        Assert.Throws<ArgumentException>(() => Price(source.Bundle, source.Course));
        Assert.Throws<ArgumentException>(() => Price(new ProductRef(RetailKind.ToolLicence, source.Course.Id)));
        var totals = Price(source.Course);
        Assert.Equal(10.01m, totals.Discount);
        Assert.Equal(4.50m, totals.Tax);
        Assert.Equal(94.54m, totals.Total);
        Assert.Equal(2, Price(source.Bundle).Lines.Single().Grants.Length);
        foreach (var assembly in new[] { typeof(Retail).Assembly, typeof(IRetailSource).Assembly })
            Assert.All(assembly.GetReferencedAssemblies(), a => Assert.True(a.Name!.StartsWith("System.", StringComparison.Ordinal) || a.Name == "Commerce.Domain", a.Name));
    }

    [PostgreSqlFact]
    public Task RetailCheckoutRace() => WithDatabaseAsync(async (_, connection) =>
    {
        var source = new OffersFixture();
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], h =>
            h.UseTestServer().ConfigureServices(s => s.AddSingleton<IRetailSource>(source)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        async Task<Visitor> Login(string name, string? role = null)
        {
            var visitor = new Visitor(app);
            var email = name + "33@example.test";
            await visitor.SignIn(email, await Member(app, email, role));
            return visitor;
        }
        var finance = await Login("finance", "finance");
        var a = await Login("buyerA");
        var b = await Login("buyerB");
        const string root = "v1/retail/";
        const string orders = root + "orders";
        const string coupons = root + "admin/coupons";
        var now = DateTimeOffset.UtcNow;
        var plan = new CouponPlan("ONE", 10, 1, now.AddHours(-1), now.AddHours(1), true, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Post(coupons, plan)).StatusCode);
        (await finance.Post(coupons, plan)).EnsureSuccessStatusCode();
        (await finance.Post(coupons, plan with { Code = "LATER", Start = now.AddMinutes(20) })).EnsureSuccessStatusCode();
        var cart = new CartInput([source.Course], "BDT", null);
        async Task<RetailQuote> Quote(Visitor buyer, string? code = null) =>
            (await (await buyer.Post(root + "quotes", cart with { Code = code })).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<RetailQuote>())!;
        ConfirmOrder Confirm(RetailQuote q) => new(q.Id, q.Totals.Total, "BDT", new("Test", "Test Street", "BD", null));
        Assert.False((await new Visitor(app).Post(root + "quotes", cart)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Post(root + "quotes", cart with { Code = "LATER" })).StatusCode);
        var first = await Quote(a);
        Assert.Null(first.Totals.TaxPercent);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Post(orders, Confirm(first) with { Total = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Post(orders, Confirm(first) with { Currency = "USD" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Post(orders, Confirm(first))).StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE commerce.quotes SET \"Expires\" = {now.AddMinutes(-1)} WHERE \"Id\" = {first.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await a.Post(orders, Confirm(first))).StatusCode);
        var changed = await Quote(a);
        source.Edition++;
        Assert.Equal(HttpStatusCode.Conflict, (await a.Post(orders, Confirm(changed))).StatusCode);
        source.Purchased = true;
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Post(root + "quotes", cart with { Products = [source.Bundle] })).StatusCode);
        source.Purchased = false;
        var left = await Quote(a, "one");
        var right = await Quote(b, "ONE");
        var results = await Task.WhenAll(a.Post(orders, Confirm(left)), b.Post(orders, Confirm(right)));
        var winner = Assert.Single(results, r => r.IsSuccessStatusCode);
        Assert.Contains(results, r => r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict);
        var receipt = (await winner.Content.ReadFromJsonAsync<OrderReceipt>())!;
        var owner = receipt.Id == left.Id ? a : b;
        var other = owner == a ? b : a;
        (await owner.Post(orders, Confirm(owner == a ? left : right))).EnsureSuccessStatusCode();
        Assert.Equal("[]", await (await other.Get(orders + "?page=0")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await other.Get(orders + "/" + receipt.Id)).StatusCode);
        Assert.Equal(1, (await (await finance.Get(coupons)).Content.ReadFromJsonAsync<CouponUsage[]>())!.Single(c => c.Plan.Code == "ONE").Used);
        Assert.Single((await (await finance.Get(root + "admin/orders?page=0&q=" + receipt.Invoice)).Content.ReadFromJsonAsync<OrderSummary[]>())!);
        var revised = plan with { Revision = 1, Cap = 3 };
        (await finance.Post(coupons, revised)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await finance.Post(coupons, revised)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.Post(root + "quotes", cart with { Code = plan.Code })).StatusCode);
        var repeat = await Quote(other, "ONE");
        (await finance.Post(coupons, revised with { Revision = 2, Active = false })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Post(orders, Confirm(repeat))).StatusCode);
        source.Edition++;
        var stored = (await (await owner.Get(orders + "/" + receipt.Id)).Content.ReadFromJsonAsync<OrderReceipt>())!;
        Assert.Equal(2, stored.Totals.Lines.Single().Grants.Single().Edition);
        Assert.Equal("unpaid", stored.Status);
    });
}

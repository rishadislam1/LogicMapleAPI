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
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class FlakyGateway : IPaymentGateway
    {
        public bool Down;
        public string Name => "flaky";
        public Task<GatewaySession> Start(GatewayOrder order, CancellationToken ct) => Task.FromResult(new GatewaySession("s", null));
        public Task<GatewayResult> Verify(GatewayOrder order, string? validation, string? simulatorState, CancellationToken ct) => Down
            ? throw new GatewayUnavailable()
            : Task.FromResult(new GatewayResult("paid", order.Transaction, "bank-" + order.Id, order.Amount, order.Currency));
        public Task<RefundResult> Refund(GatewayOrder order, string bank, string request, decimal amount, string? reference, CancellationToken ct) =>
            Task.FromResult(new RefundResult("refund-" + request, "refunded"));
    }

    private sealed class BundleSource : IRetailSource
    {
        public readonly ProductRef Course = new(RetailKind.Course, Guid.NewGuid());
        public readonly ProductRef Bundle = new(RetailKind.Bundle, Guid.NewGuid());
        public Guid Tool;

        public Task<RetailProduct[]> Offers(CancellationToken ct) => Task.FromResult<RetailProduct[]>([
            new(Course, "Spreadsheets", 1, [new("BDT", 300)], [new(Course, 1, "course-access")]),
            new(Bundle, "Course and tool", 1, [new("BDT", 700)],
                [new(Course, 1, "course-access"), new(new(RetailKind.ToolLicence, Tool), 3, "tool-licence", 2)], 800)]);
        public Task<HashSet<ProductRef>> Owned(Guid member, CancellationToken ct) => Task.FromResult(new HashSet<ProductRef>());
        public Task<PriceEntry[]> History(Guid id, CancellationToken ct) => Task.FromResult(Array.Empty<PriceEntry>());
    }

    private static async Task MigrateShop(IServiceProvider services)
    {
        await services.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await services.GetRequiredService<PublishingDb>().Database.MigrateAsync();
        await services.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        await services.GetRequiredService<MediaDb>().Database.MigrateAsync();
        await services.GetRequiredService<LearningDb>().Database.MigrateAsync();
        await services.GetRequiredService<CommerceDb>().Database.MigrateAsync();
    }

    private static async Task<Visitor> Person(WebApplication app, string name, string? role = null)
    {
        var visitor = new Visitor(app);
        var email = name + "43@example.test";
        await visitor.SignIn(email, await Member(app, email, role));
        return visitor;
    }

    private static async Task<T> Read<T>(Task<System.Net.Http.HttpResponseMessage> request)
    {
        var response = await request;
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<ToolDetail> PublishTool(Visitor author, Visitor reviewer)
    {
        ToolDetail? tool = null;
        foreach (var (who, action) in new[] { (author, "save"), (author, "submit"), (reviewer, "publish") })
            tool = await Read<ToolDetail>(who.Post("v1/automation/admin", new ToolCommand(tool?.Card.Id, "csv-cleanup",
                tool?.Card.Revision ?? 0, action, action == "save" ? ToolDraft() : null)));
        return tool!;
    }

    private static async Task<Guid> Buy(Visitor buyer, ProductRef product)
    {
        var quote = await Read<RetailQuote>(buyer.Post("v1/retail/quotes", new CartInput([product], "BDT", null)));
        await Read<OrderReceipt>(buyer.Post("v1/retail/orders",
            new ConfirmOrder(quote.Id, quote.Totals.Total, "BDT", new("Fixture", "Test", "BD", null))));
        return quote.Id;
    }

    private static Task<System.Net.Http.HttpResponseMessage> Pay(Visitor who, Guid order, string action, bool admin = false, Guid? line = null) =>
        who.Post($"v1/retail/{(admin ? "admin/" : "")}orders/{order}/payment", new PaymentCommand(Guid.NewGuid(), action, line, null));

    [Fact]
    public void LicencePolicies()
    {
        new LicenceOffer(Guid.Empty, Guid.NewGuid(), "One seat", 1, 500, [], true, 0).Validate();
        Assert.Throws<ArgumentException>(() => new LicenceOffer(Guid.Empty, Guid.NewGuid(), "No seats", 0, 500, [], true, 0).Validate());
        Assert.Throws<ArgumentException>(() => new LicenceOffer(Guid.Empty, Guid.NewGuid(), "Free", 1, 0, [], true, 0).Validate());
        Assert.False(LicencePolicy.Usable(false, LicencePolicy.Open));
        Assert.False(LicencePolicy.Usable(true, LicencePolicy.Suspended));
        Assert.Throws<ArgumentException>(() => LicencePolicy.Hold(LicencePolicy.Revoked, "restore"));
        Assert.True(LicencePolicy.ReleaseAllowed(2, 1));
        Assert.False(LicencePolicy.ReleaseAllowed(3, 1));
    }

    [PostgreSqlFact]
    public Task ToolPurchaseSeatsAndStaffControls() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer());
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await MigrateShop(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<CommerceDb>();
        Assert.False(db.Database.HasPendingModelChanges());
        var owner = await Person(app, "owner", "administrator");
        var reviewer = await Person(app, "reviewer", "reviewer");
        var buyer = await Person(app, "buyer");
        var other = await Person(app, "other");
        var tool = await PublishTool(owner, reviewer);
        const string root = "v1/licensing/";
        var draft = new LicenceOffer(Guid.Empty, tool.Card.Id, "CSV Cleanup, one seat", 1, 450, [], true, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(root + "admin/offers", draft)).StatusCode);
        var offer = await Read<LicenceOffer>(owner.Post(root + "admin/offers", draft));
        var product = new ProductRef(RetailKind.ToolLicence, offer.Id);
        var guest = new Visitor(app);
        Assert.Single(await Read<OfferView[]>(guest.Get(root + "offers")));
        using var device = app.GetTestClient();
        device.BaseAddress = new Uri("https://localhost/");

        // Signed-out visitors reach no member or staff action.
        foreach (var path in new[] { root + "mine", root + "admin" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await guest.Get(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.PostAsJsonAsync(root + "codes", new { licence = offer.Id })).StatusCode);

        var order = await Buy(buyer, product);
        (await Pay(buyer, order, "start")).EnsureSuccessStatusCode();
        (await Pay(buyer, order, "failure")).EnsureSuccessStatusCode();
        Assert.Empty(await Read<LicenceView[]>(buyer.Get(root + "mine")));

        // The same successful delivery arriving twice at once issues one licence.
        var deliveries = await Task.WhenAll(Pay(buyer, order, "success"), Pay(buyer, order, "success"));
        Assert.Contains(deliveries, r => r.IsSuccessStatusCode);
        (await Pay(buyer, order, "success")).EnsureSuccessStatusCode();
        var licence = Assert.Single(await Read<LicenceView[]>(buyer.Get(root + "mine")));
        Assert.True(licence.Active);
        Assert.Equal(HttpStatusCode.BadRequest, (await buyer.Post("v1/retail/quotes", new CartInput([product], "BDT", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Post(root + "codes", new { licence = licence.Id })).StatusCode);

        // Two devices race for the last seat.
        async Task<ActivationCode> Code() => await Read<ActivationCode>(buyer.Post(root + "codes", new { licence = licence.Id }));
        var codes = new[] { await Code(), await Code() };
        var devices = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var race = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => device.PostAsJsonAsync(root + "device/activate",
            new DeviceActivation(codes[i].Code, "csv-cleanup", devices[i], "Laptop " + i))));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], race.Select(r => r.StatusCode).Order());
        var winner = race[0].IsSuccessStatusCode ? 0 : 1;
        var token = (await race[winner].Content.ReadFromJsonAsync<DeviceGrant>())!.Token!;
        var proof = new DeviceProof("csv-cleanup", devices[winner], token);
        Assert.True((await device.PostAsJsonAsync(root + "device/check", proof)).IsSuccessStatusCode);
        foreach (var wrong in new[] { proof with { Device = Guid.NewGuid() }, proof with { Tool = "other-tool" }, proof with { Token = new string('A', 64) } })
            Assert.Equal(HttpStatusCode.Forbidden, (await device.PostAsJsonAsync(root + "device/check", wrong)).StatusCode);
        // A used code cannot activate again.
        Assert.Equal(HttpStatusCode.Forbidden, (await device.PostAsJsonAsync(root + "device/activate",
            new DeviceActivation(codes[winner].Code, "csv-cleanup", devices[winner], "Again"))).StatusCode);

        async Task<HttpStatusCode> Status() => (await device.PostAsJsonAsync(root + "device/check", proof)).StatusCode;
        Task<System.Net.Http.HttpResponseMessage> Manage(Visitor who, string action, string? email = null) =>
            who.Post(root + "admin", new { licence = licence.Id, action, reason = "Support case 1", email });
        Assert.Equal(HttpStatusCode.Forbidden, (await Manage(buyer, "suspend")).StatusCode);
        (await Manage(owner, "suspend")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, await Status());
        (await Manage(owner, "restore")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, await Status());
        (await Pay(owner, order, "dispute", true)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, await Status());
        (await Pay(owner, order, "won", true)).EnsureSuccessStatusCode();
        (await device.PostAsJsonAsync(root + "device/deactivate", proof)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, await Status());
        Assert.Equal(HttpStatusCode.BadRequest, (await Manage(owner, "transfer", "nobody@example.test")).StatusCode);
        (await Manage(owner, "transfer", "other43@example.test")).EnsureSuccessStatusCode();
        Assert.Empty(await Read<LicenceView[]>(buyer.Get(root + "mine")));
        Assert.Single(await Read<LicenceView[]>(other.Get(root + "mine")));
        (await Manage(owner, "recover")).EnsureSuccessStatusCode();

        // Archived products stay visible to holders only.
        await Read<ToolDetail>(owner.Post("v1/automation/admin", new ToolCommand(tool.Card.Id, "csv-cleanup", tool.Card.Revision, "archive", null)));
        Assert.Empty(await Read<OfferView[]>(guest.Get(root + "offers")));
        Assert.Equal(HttpStatusCode.OK, (await other.Get("v1/automation/products/csv-cleanup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.Get("v1/automation/products/csv-cleanup")).StatusCode);

        (await Pay(owner, order, "refund", true)).EnsureSuccessStatusCode();
        var refunded = Assert.Single(await Read<LicenceView[]>(other.Get(root + "mine")));
        Assert.False(refunded.Active);
        (await Manage(owner, "revoke")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Manage(owner, "restore")).StatusCode);

        var history = Assert.Single(await Read<LicenceView[]>(owner.Get(root + "admin?q=" + licence.Id))).History.Select(x => x.Action).ToArray();
        foreach (var action in new[] { "purchase", "activate", "suspend", "restore", "deactivate", "transfer", "recover", "refund", "revoke" })
            Assert.Contains(action, history);
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("UPDATE commerce.licence_audit SET \"Detail\" = 'x'"));
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM commerce.licence_audit"));
    });

    [PostgreSqlFact]
    public Task RefundedBundleKeepsTheSeparateCourseAndOutageGrantsNothing() => WithDatabaseAsync(async (_, connection) =>
    {
        var source = new BundleSource();
        var gateway = new FlakyGateway();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer().ConfigureServices(s =>
            {
                s.AddSingleton<IRetailSource>(source);
                s.AddSingleton<IPaymentGateway>(gateway);
            }));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        await MigrateShop(scope.ServiceProvider);
        var owner = await Person(app, "bundleowner", "administrator");
        var reviewer = await Person(app, "bundlereviewer", "reviewer");
        var buyer = await Person(app, "bundlebuyer");
        source.Tool = (await PublishTool(owner, reviewer)).Card.Id;

        var bundle = await Buy(buyer, source.Bundle);
        var single = await Buy(buyer, source.Course);
        (await Pay(buyer, bundle, "start")).EnsureSuccessStatusCode();
        gateway.Down = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Pay(buyer, bundle, "reconcile")).StatusCode);
        Assert.Empty(await Read<LicenceView[]>(buyer.Get("v1/licensing/mine")));
        var courses = scope.ServiceProvider.GetRequiredService<PaidCourses>();
        Assert.False(await courses.Allows(buyer.Id, source.Course.Id, default));
        gateway.Down = false;
        (await Pay(buyer, bundle, "reconcile")).EnsureSuccessStatusCode();
        (await Pay(buyer, single, "start")).EnsureSuccessStatusCode();
        (await Pay(buyer, single, "reconcile")).EnsureSuccessStatusCode();
        Assert.Equal(2, Assert.Single(await Read<LicenceView[]>(buyer.Get("v1/licensing/mine"))).Seats);
        var receipt = await Read<OrderReceipt>(buyer.Get("v1/retail/orders/" + bundle));
        Assert.Equal(800, receipt.Totals.Lines.Single().ListPrice);

        (await Pay(owner, bundle, "refund", true)).EnsureSuccessStatusCode();
        Assert.False(Assert.Single(await Read<LicenceView[]>(buyer.Get("v1/licensing/mine"))).Active);
        Assert.True(await courses.Allows(buyer.Id, source.Course.Id, default));
    });
}

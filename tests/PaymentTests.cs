using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Domain;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class SandboxStub : HttpMessageHandler
    {
        public string Transaction = "";
        public string Currency = "BDT";
        public string Risk = "0";
        public string Amount = "100.05";
        public string Status = "VALID";
        public string Bank = "bank-34";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            Assert.Equal("sandbox.sslcommerz.com", uri.Host);
            HttpResponseMessage Result(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data, options: new System.Text.Json.JsonSerializerOptions()) };
            if (uri.AbsolutePath.EndsWith("api.php", StringComparison.Ordinal))
            {
                var form = await request.Content!.ReadAsStringAsync(ct);
                Transaction = form.Split('&').Single(x => x.StartsWith("tran_id=", StringComparison.Ordinal))[8..];
                Assert.DoesNotContain("multi_card_name", form);
                return Result(new { status = "SUCCESS", sessionkey = "session", GatewayPageURL = "https://sandbox.sslcommerz.com/pay" });
            }
            if (uri.Query.Contains("refund_amount=")) return Result(new { APIConnect = "DONE", status = "success", refund_ref_id = "ref1" });
            if (uri.Query.Contains("refund_ref_id=")) return Result(new { APIConnect = "DONE", status = "refunded", refund_ref_id = "ref1", bank_tran_id = Bank, tran_id = Transaction });
            if (uri.Query.Contains("tran_id=")) return Result(new { APIConnect = "DONE", element = new[] { new { tran_id = Transaction, status = Status, val_id = "validation" } } });
            return Result(new { status = Status, tran_id = Transaction, currency = Currency, amount = Amount, risk_level = Risk, bank_tran_id = Bank });
        }
    }

    [Fact]
    public async Task PaymentDefaultsStayDisabled()
    {
        foreach (var mode in new[] { "simulator", "ssl-sandbox", "live" })
        {
            await using var app = Api.Program.CreateApp(["--environment", "Production", "--Payments:Mode", mode], h => h.UseTestServer());
            Assert.IsType<DisabledGateway>(app.Services.GetRequiredService<IPaymentGateway>());
        }
        await using var missing = Api.Program.CreateApp(["--environment", "Testing", "--Payments:Mode", "ssl-sandbox",
            "--Payments:Password", ""], h => h.UseTestServer());
        Assert.IsType<DisabledGateway>(missing.Services.GetRequiredService<IPaymentGateway>());
    }

    [PostgreSqlFact]
    public Task PaymentLifecycle() => WithDatabaseAsync(async (_, connection) =>
    {
        var source = new OffersFixture();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IRetailSource>(source)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await services.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        await services.GetRequiredService<MediaDb>().Database.MigrateAsync();
        await services.GetRequiredService<LogicMaple.Modules.StudioProjects.Infrastructure.StudioDb>().Database.MigrateAsync();
        var db = services.GetRequiredService<CommerceDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var buyer = new Visitor(app);
        var finance = new Visitor(app);
        await buyer.SignIn("buyer34@example.test", await Member(app, "buyer34@example.test"));
        await finance.SignIn("staff34@example.test", await Member(app, "staff34@example.test", "finance"));
        async Task<Guid> Purchase(ProductRef product)
        {
            var cart = new CartInput([product], "BDT", null);
            var q = (await (await buyer.Post("v1/retail/quotes", cart)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<RetailQuote>())!;
            (await buyer.Post("v1/retail/orders", new ConfirmOrder(q.Id, q.Totals.Total, "BDT", new("Fixture", "Test", "BD", null)))).EnsureSuccessStatusCode();
            return q.Id;
        }
        var first = await Purchase(source.Course);
        var bundle = await Purchase(source.Bundle);
        var access = services.GetRequiredService<AcademyMedia>();
        Task<bool> Has(ProductRef p) => access.HasAccess(buyer.Id, p.Id, default);
        string Path(Guid order, bool admin) => "v1/retail/" + (admin ? "admin/" : "") + "orders/" + order + "/payment";
        async Task<PaymentView> Act(Guid order, string action, bool admin = false, Guid? line = null, decimal? amount = null, Guid? key = null)
        {
            var response = await (admin ? finance : buyer).Post(Path(order, admin), new PaymentCommand(key ?? Guid.NewGuid(), action, line, amount));
            return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PaymentView>())!;
        }
        Assert.Equal("pending", (await Act(first, "start")).State);
        using var anonymous = app.GetTestClient();
        var forged = await anonymous.PostAsync($"/payments/ssl/return/{first}", new FormUrlEncodedContent(new Dictionary<string, string> { ["status"] = "VALID" }));
        Assert.Equal(HttpStatusCode.SeeOther, forged.StatusCode);
        Assert.False(await Has(source.Course));
        Assert.Equal("failed", (await Act(first, "failure")).State);
        Assert.Equal("cancelled", (await Act(first, "cancel")).State);
        await Act(first, "delay");
        Assert.False(await Has(source.Course));
        Assert.Equal("paid", (await Act(first, "reconcile", true)).State);
        Assert.Equal("paid", (await Act(first, "failure")).State);
        Assert.True(await Has(source.Course));
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Post(Path(first, false), new PaymentCommand(Guid.NewGuid(), "refund", null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await buyer.Get(Path(first, true))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await finance.Get(Path(first, false))).StatusCode);
        await Act(bundle, "start");
        await Act(bundle, "success");
        Assert.True(await Has(source.Other));
        await Act(first, "request");
        Assert.Contains((await (await finance.Get("v1/retail/admin/orders?page=0")).Content.ReadFromJsonAsync<OrderSummary[]>())!,
            o => o.Id == first && o.RefundRequested);
        await Act(first, "decline", true);
        var key = Guid.NewGuid();
        Assert.Equal("partial", (await Act(first, "refund", true, source.Course.Id, 4, key)).State);
        Assert.Equal(4, (await Act(first, "refund", true, source.Course.Id, 4, key)).Refunded);
        Assert.Equal(HttpStatusCode.BadRequest, (await finance.Post(Path(first, true), new PaymentCommand(Guid.NewGuid(), "refund", source.Course.Id, 1000))).StatusCode);
        Assert.Equal("refunded", (await Act(first, "refund", true)).State);
        Assert.True(await Has(source.Course));
        Assert.Equal("disputed", (await Act(bundle, "dispute", true)).State);
        Assert.False(await Has(source.Course));
        Assert.Equal("paid", (await Act(bundle, "won", true)).State);
        Assert.True(await Has(source.Course));
        await Act(bundle, "dispute", true);
        Assert.Equal("chargeback", (await Act(bundle, "lost", true)).State);
        Assert.False(await Has(source.Other));
        Assert.False(await Has(source.Course));
        var relay = services.GetRequiredService<ReceiptRelay>();
        for (var i = 0; i < 8; i++) Assert.True(await relay.Send(default));
        Assert.False(await relay.Send(default));
        Assert.Equal(8, await services.GetRequiredService<NotificationsDb>().Notices.CountAsync(n => n.Kind == "order-receipt"));

        var stub = new SandboxStub();
        using var client = new HttpClient(stub);
        var ssl = new SslSandbox(client, "fixture", Guid.NewGuid().ToString(), new Uri("https://example.test"));
        await using var sandbox = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IPaymentGateway>(ssl)));
        await sandbox.StartAsync();
        var third = await Purchase(source.Course);
        var sandboxBuyer = new Visitor(sandbox);
        await sandboxBuyer.SignIn("buyer34@example.test");
        (await sandboxBuyer.Post(Path(third, false), new PaymentCommand(Guid.NewGuid(), "start", null, null))).EnsureSuccessStatusCode();
        using var ipn = sandbox.GetTestClient();
        Task<HttpResponseMessage> Notify() => ipn.PostAsync($"/payments/ssl/ipn/{third}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["val_id"] = "validation", ["amount"] = "100.05" }));
        stub.Currency = "USD";
        Assert.Equal(HttpStatusCode.BadRequest, (await Notify()).StatusCode);
        stub.Currency = "BDT";
        stub.Amount = "0.05";
        Assert.Equal(HttpStatusCode.BadRequest, (await Notify()).StatusCode);
        stub.Amount = "100.05";
        stub.Risk = "1";
        Assert.Equal(HttpStatusCode.BadRequest, (await Notify()).StatusCode);
        Assert.False(await Has(source.Course));
        stub.Risk = "0";
        var duplicates = await Task.WhenAll(Notify(), Notify());
        Assert.All(duplicates, x => x.EnsureSuccessStatusCode());
        Assert.True(await Has(source.Course));
        var status = (await (await sandboxBuyer.Get(Path(third, false))).Content.ReadFromJsonAsync<PaymentView>())!;
        Assert.Single(status.History, e => e.Kind == "paid");
        var payment = new GatewayOrder(third, stub.Transaction, 100.05m, "BDT");
        Assert.Equal("paid", (await ssl.Verify(payment, null, null, default)).State);
        var refund = await ssl.Refund(payment, stub.Bank, "test", 10, null, default);
        Assert.Equal("processing", refund.State);
        Assert.Equal("refunded", (await ssl.Refund(payment, stub.Bank, "test", 10, refund.Reference, default)).State);
    });
}

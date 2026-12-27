using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using System.Threading.Tasks;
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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static readonly Type[] PrivacyContexts =
        [typeof(AccountsDb), typeof(LogicMaple.Modules.Directory.Infrastructure.DirectoryDb), typeof(NotificationsDb), typeof(MediaDb), typeof(CommerceDb),
         typeof(LearningDb), typeof(PublishingDb), typeof(IngestionDb), typeof(AdmissionsDb), typeof(StudioDb)];

    [PostgreSqlFact]
    public Task MembersExportAndDeleteOnlyTheirOwnData() => WithDatabaseAsync(async (_, connection) =>
    {
        var source = new OffersFixture();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer().ConfigureServices(s => s.AddSingleton<IRetailSource>(source)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        foreach (var context in PrivacyContexts) await ((DbContext)services.GetRequiredService(context)).Database.MigrateAsync();

        async Task<Visitor> Login(string name, string? role = null)
        {
            var visitor = new Visitor(app);
            var email = name + "51@example.test";
            await visitor.SignIn(email, await Member(app, email, role));
            return visitor;
        }
        var leaving = await Login("leaving");
        var staying = await Login("staying");
        var staff = await Login("staff", "support");

        foreach (var buyer in new[] { leaving, staying })
        {
            var quote = (await (await buyer.Post("v1/retail/quotes", new CartInput([source.Course], "BDT", null))).EnsureSuccessStatusCode()
                .Content.ReadFromJsonAsync<RetailQuote>())!;
            (await buyer.Post("v1/retail/orders", new ConfirmOrder(quote.Id, quote.Totals.Total, "BDT",
                new("Buyer " + buyer.Id, "Secret Street " + buyer.Id, "BD", "Private Co")))).EnsureSuccessStatusCode();
            await services.GetRequiredService<AdmissionsDb>().Database.ExecuteSqlAsync(
                $"""INSERT INTO admissions.tool_history ("Id","Member","Created","Feature","Payload") VALUES ({Guid.NewGuid()},{buyer.Id},now(),'essay',{"note of " + buyer.Id})""");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get("v1/privacy/export")).StatusCode);
        var response = (await leaving.Get("v1/privacy/export")).EnsureSuccessStatusCode();
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var mine = await response.Content.ReadAsStringAsync();
        Assert.Contains("leaving51@example.test", mine);
        Assert.Contains("Secret Street " + leaving.Id, mine);
        Assert.DoesNotContain(staying.Id.ToString(), mine);
        Assert.DoesNotContain("PasswordHash", mine, StringComparison.OrdinalIgnoreCase);

        object Delete(string password, string confirm = "DELETE") => new { password, code = (string?)null, confirm };
        Assert.Equal(HttpStatusCode.BadRequest, (await leaving.Post("v1/privacy/delete", Delete("wrong password entirely"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await leaving.Post("v1/privacy/delete", Delete(Secret, "yes"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.Post("v1/privacy/delete", Delete(Secret))).StatusCode);   // staff need their code
        (await leaving.Post("v1/privacy/delete", Delete(Secret))).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await leaving.Get("v1/privacy/export")).StatusCode);

        // The invoice stays for accounting, without the address or company.
        var commerce = services.GetRequiredService<CommerceDb>();
        var invoices = await commerce.Database.SqlQuery<string>($"""SELECT "Payload" AS "Value" FROM commerce.orders WHERE "Buyer" = {leaving.Id}""").ToArrayAsync();
        var invoice = Assert.Single(invoices);
        Assert.DoesNotContain("Secret Street", invoice);
        Assert.DoesNotContain("Private Co", invoice);
        Assert.Contains("Buyer " + leaving.Id, invoice);
        var accounts = services.GetRequiredService<AccountsDb>();
        var row = await accounts.Users.AsNoTracking().SingleAsync(x => x.Id == leaving.Id);
        Assert.Equal(("Deleted account", (string?)null), (row.DisplayName, row.PasswordHash));
        Assert.DoesNotContain("leaving51", row.Email);
        Assert.False(await accounts.Sessions.AnyAsync(x => x.MemberId == leaving.Id));
        var history = services.GetRequiredService<AdmissionsDb>();
        async Task<int> Tools(Guid member) => await history.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM admissions.tool_history WHERE "Member" = {member}""").SingleAsync();
        Assert.Equal(0, await Tools(leaving.Id));

        // The other member is untouched.
        Assert.Equal(1, await Tools(staying.Id));
        Assert.Contains("Secret Street " + staying.Id, await (await staying.Get("v1/privacy/export")).Content.ReadAsStringAsync());

        // Expired grants and short-lived records are removed by the cleanup job; current ones remain.
        accounts.Sessions.Add(new(Guid.NewGuid(), staying.Id, DateTimeOffset.UtcNow.AddDays(-9), DateTimeOffset.UtcNow.AddDays(-8), false));
        accounts.SearchGaps.Add(new() { Day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-200), Query = "old", Count = 1 });
        accounts.SearchGaps.Add(new() { Day = DateOnly.FromDateTime(DateTime.UtcNow), Query = "new", Count = 1 });
        await accounts.SaveChangesAsync();
        Assert.True(await Api.PrivacyCleanup.Run(services, 90, default) >= 2);
        Assert.Equal("new", (await accounts.SearchGaps.AsNoTracking().SingleAsync()).Query);
        (await staying.Get("v1/privacy/consent")).EnsureSuccessStatusCode();
    });

    // Every API route is called with no session. Anything that answers successfully must be on this list.
    [PostgreSqlFact]
    public Task AnonymousVisitorsReachOnlyListedRoutes() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--Payments:Mode", "simulator"], h => h.UseTestServer()
            .ConfigureServices(s => s.AddSingleton<IStartupFilter>(new EveryRequestFromNewAddress())));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        foreach (var context in PrivacyContexts) await ((DbContext)scope.ServiceProvider.GetRequiredService(context)).Database.MigrateAsync();
        var visitor = new Visitor(app);
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        var lines = new List<string>();
        foreach (var route in routes.OrderBy(x => x.RoutePattern.RawText, StringComparer.Ordinal))
        {
            var path = "/" + route.RoutePattern.RawText!.TrimStart('/');
            var methods = route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var guarded = route.Metadata.GetMetadata<IAuthorizeData>() != null;
            var limit = route.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName ?? "-";
            foreach (var method in methods ?? ["ANY"])
                lines.Add($"| {method} | `{path}` | {(guarded ? "sign-in" : "none declared")} | {limit} |");
        }
        var target = Environment.GetEnvironmentVariable("ACCESS_REVIEW_OUTPUT");
        if (!string.IsNullOrEmpty(target))
            await System.IO.File.WriteAllTextAsync(target, "| Method | Route | Authorization metadata | Rate limit |\n|---|---|---|---|\n" + string.Join("\n", lines) + "\n");

        var open = new List<string>();
        foreach (var route in routes)
        {
            var path = route.RoutePattern.RawText!.TrimStart('/');
            if (!path.StartsWith("v1/", StringComparison.Ordinal) || !(route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false)) continue;
            var url = System.Text.RegularExpressions.Regex.Replace(path, @"\{[^}]*\}", "11111111-1111-4111-8111-111111111111");
            var status = (await visitor.Get(url)).StatusCode;
            Assert.NotEqual(HttpStatusCode.TooManyRequests, status);
            if ((int)status < 300) open.Add(path);
        }
        if (!string.IsNullOrEmpty(target)) await System.IO.File.AppendAllTextAsync(target, "\nOPEN\n" + string.Join("\n", open.Order()) + "\n");
        var privatePrefixes = new[] { "v1/me", "v1/admin", "v1/privacy", "v1/operations", "v1/retail/orders", "v1/licensing/mine", "v1/downloads", "v1/sources", "v1/studio/briefs", "v1/studio/projects" };
        Assert.DoesNotContain(open, path => privatePrefixes.Any(x => path.StartsWith(x, StringComparison.Ordinal)) || path.Contains("/admin", StringComparison.Ordinal));
        foreach (var route in routes.Where(x => x.RoutePattern.RawText!.StartsWith("/v1/", StringComparison.Ordinal) &&
            (x.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Any(m => m is "POST" or "PUT" or "DELETE") ?? false)))
        {
            // No state change is accepted without the anti-forgery token.
            var path = System.Text.RegularExpressions.Regex.Replace(route.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]*\}", "11111111-1111-4111-8111-111111111111");
            if (path.StartsWith("v1/licensing/device", StringComparison.Ordinal)) continue;
            using var client = app.GetTestClient();
            var status = (await client.SendAsync(new HttpRequestMessage(new(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods[0]), "/" + path) { Content = JsonContent.Create(new { }) })).StatusCode;
            Assert.True((int)status >= 400, path + " " + status);
        }

        // A signed-in student without staff roles is refused by every staff route.
        var student = new Visitor(app);
        await student.SignIn("student51@example.test", await Member(app, "student51@example.test"));
        // /v1/auth/admin/inbox lists only the caller's own invitations, so any signed-in member may read it.
        foreach (var route in routes.Where(x => x.RoutePattern.RawText!.Contains("/admin", StringComparison.Ordinal) && !x.RoutePattern.RawText.EndsWith("/admin/inbox", StringComparison.Ordinal)))
        {
            var verb = route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0];
            var path = System.Text.RegularExpressions.Regex.Replace(route.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]*\}", "11111111-1111-4111-8111-111111111111");
            var reply = verb switch
            {
                "GET" => await student.Get(path),
                "POST" => await student.Post(path, new { }),
                _ => null
            };
            if (reply != null) Assert.True((int)reply.StatusCode >= 400 && reply.StatusCode != HttpStatusCode.TooManyRequests, verb + " " + path + " " + reply.StatusCode);
        }

        var listing = await student.Get("v1/licensing/offers");
        Assert.Contains("no-store", listing.Headers.CacheControl?.ToString() ?? "");

        // Repeated state changes from one caller are cut off.
        using var repeater = app.GetTestClient();
        repeater.DefaultRequestHeaders.Add("X-Test-Caller", "same");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 700; i++) statuses.Add((await repeater.PostAsJsonAsync("/v1/privacy/delete", new { })).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
    });

    // Named limits are per address; a fresh address each time lets the sweep reach every route's own authorization check.
    private sealed class EveryRequestFromNewAddress : IStartupFilter
    {
        private int next;
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> app) => builder =>
        {
            builder.Use((context, then) =>
            {
                context.Connection.RemoteIpAddress = new IPAddress(context.Request.Headers.ContainsKey("X-Test-Caller") ? 1 : Interlocked.Increment(ref next) + 1);
                return then(context);
            });
            app(builder);
        };
    }
}

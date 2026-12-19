using System;
using System.Linq;
using System.Security.Claims;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OtpNet;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class Inbox : IAccountMail
    {
        public string Code = "";
        public Task SendAsync(string address, string purpose, string code, CancellationToken token)
        {
            Code = code;
            return Task.CompletedTask;
        }
    }

    [PostgreSqlFact]
    public Task AccountBoundaries() => WithDatabaseAsync(async (_, connection) =>
    {
        var inbox = new Inbox();
        await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection], h =>
            h.UseTestServer().ConfigureServices(s => s.AddSingleton<IAccountMail>(inbox)));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AccountsDb>();
        await db.Database.MigrateAsync();
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/v1/auth/");
        const string email = "alice@example.test";
        var password = Guid.NewGuid() + "Aa1!";
        var login = new Login(email, password, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("login", login)).StatusCode);
        string cookies = "";
        async Task Refresh(string session = "")
        {
            client.DefaultRequestHeaders.Remove("Cookie");
            if (session.Length > 0) client.DefaultRequestHeaders.Add("Cookie", session);
            var response = await client.GetAsync("csrf");
            cookies = response.Headers.GetValues("Set-Cookie").First().Split(';')[0] + "; " + session;
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", cookies);
            client.DefaultRequestHeaders.Remove("X-CSRF");
            client.DefaultRequestHeaders.Add("X-CSRF", (await response.Content.ReadFromJsonAsync<Csrf>())!.Token);
        }
        async Task<AccountReply> Post(string path, object body)
        {
            var response = await client.PostAsJsonAsync(path, body);
            response.EnsureSuccessStatusCode();
            if (path == "login" && response.Headers.TryGetValues("Set-Cookie", out var values))
            {
                var cookie = values.First();
                Assert.Contains("secure", cookie.ToLowerInvariant());
                Assert.Contains("httponly", cookie.ToLowerInvariant());
                await Refresh(cookie.Split(';')[0]);
            }
            return (await response.Content.ReadFromJsonAsync<AccountReply>())!;
        }
        await Refresh();
        await Post("register", login);
        Assert.Equal("invalid", (await Post("login", login)).Status);
        var ttl = services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value;
        ttl.TokenLifespan = TimeSpan.FromMinutes(-1);
        Assert.Equal("invalid", (await Post("verify", new Verify(email, inbox.Code))).Status);
        ttl.TokenLifespan = TimeSpan.FromMinutes(30);
        Assert.Equal("ok", (await Post("verify", new Verify(email, inbox.Code))).Status);
        Assert.Equal(await Post("recover", new Address("unknown@example.test")), await Post("recover", new Address(email)));
        var reset = new Reset(email, inbox.Code, password + "2");
        await Post("login", login);
        var me = (await client.GetFromJsonAsync<Profile>("me"))!;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, me.Id.ToString())], "Test");
        var principal = new ClaimsPrincipal(identity);
        foreach (var role in new[] { "student", "buyer", "client", "developer", "product-manager" })
            identity.AddClaim(new(ClaimTypes.Role, role));
        Assert.All(Access.Members, role => Assert.True(Access.HasRole(principal, role)));
        var access = services.GetRequiredService<IScopedAccess>();
        var product = new Scope(ScopeKind.Product, Guid.NewGuid());
        var project = new Scope(ScopeKind.Project, Guid.NewGuid());
        db.Grants.Add(new(me.Id, product.Kind, product.Id, "product-manager"));
        db.Grants.Add(new(me.Id, project.Kind, project.Id, "developer"));
        await db.SaveChangesAsync();
        Assert.False(await access.AllowsAsync(principal, product, "product-manager", default));
        identity.AddClaim(new("amr", "mfa"));
        Assert.True(await access.AllowsAsync(principal, product, "product-manager", default));
        Assert.True(await access.AllowsAsync(principal, project, "developer", default));
        Assert.False(await access.AllowsAsync(principal, project with { Id = Guid.NewGuid() }, "developer", default));
        Assert.False(await access.AllowsAsync(principal, project, "client", default));
        Assert.False(await access.AllowsAsync(principal, project, "product-manager", default));
        var other = Guid.NewGuid().ToString();
        var prefs = new Preferences("Alice", true, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(other)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(other, prefs)).StatusCode);
        (await client.PutAsJsonAsync(me.Id.ToString(), prefs)).EnsureSuccessStatusCode();
        Assert.True((await client.GetFromJsonAsync<Profile>("me"))!.Analytics);
        Assert.Equal("ok", (await Post("reset", reset)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("me")).StatusCode);
        await Refresh();
        Assert.Equal("invalid", (await Post("reset", reset)).Status);
        login = login with { Password = reset.Password };
        await Post("login", login);
        var key = (await Post("mfa", login)).Key!;
        var otp = new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();
        var codes = (await Post("mfa", login with { Code = otp })).RecoveryCodes!;
        var service = services.GetRequiredService<AccountService>();
        await service.Bootstrap(email);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.Bootstrap(email));
        Assert.Single(await db.AuditTrail.Where(a => a.Action == "bootstrap-owner").ToListAsync());
        await Refresh();
        Assert.Equal("mfa", (await Post("login", login)).Status);
        Assert.Equal("invalid", (await Post("login", login with { Code = "bad" })).Status);
        await Post("login", login with { Code = otp });
        me = (await client.GetFromJsonAsync<Profile>("me"))!;
        Assert.Contains("owner", me.Roles);
        (await client.DeleteAsync("sessions/" + me.Sessions.Single().Id)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("me")).StatusCode);
        await Refresh();
        await Post("login", login with { Code = codes[0], Recovery = true });
        Assert.DoesNotContain("owner", (await client.GetFromJsonAsync<Profile>("me"))!.Roles);
        await Post("logout", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("me")).StatusCode);
    });
}

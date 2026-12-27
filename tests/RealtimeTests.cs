using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Api;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.Notifications.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class RedisFact : FactAttribute
    {
        public RedisFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DIRECTORY_TEST_POSTGRES")) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("REALTIME_TEST_REDIS")))
                Skip = "Set DIRECTORY_TEST_POSTGRES and REALTIME_TEST_REDIS to disposable instances.";
        }
    }

    private const string Secret = "Realtime-only-42!";

    private sealed class Visitor(WebApplication app)
    {
        private readonly HttpClient http = CreateClient(app);
        public string Cookie { get; private set; } = "";
        public Guid Id { get; private set; }

        private static HttpClient CreateClient(WebApplication app)
        {
            var client = app.GetTestClient();
            client.BaseAddress = new Uri("https://localhost/");
            return client;
        }

        private async Task Csrf()
        {
            http.DefaultRequestHeaders.Remove("Cookie");
            if (Cookie.Length > 0) http.DefaultRequestHeaders.Add("Cookie", Cookie);
            var response = await http.GetAsync("v1/auth/csrf");
            var csrf = response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
            http.DefaultRequestHeaders.Remove("Cookie");
            http.DefaultRequestHeaders.Add("Cookie", Cookie.Length > 0 ? csrf + "; " + Cookie : csrf);
            http.DefaultRequestHeaders.Remove("X-CSRF");
            http.DefaultRequestHeaders.Add("X-CSRF", (await response.Content.ReadFromJsonAsync<Csrf>())!.Token);
        }

        public async Task SignIn(string email, string? key = null)
        {
            Cookie = "";
            await Csrf();
            var code = key == null ? null : new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();
            var response = await http.PostAsJsonAsync("v1/auth/login", new Login(email, Secret, code));
            response.EnsureSuccessStatusCode();
            var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
            Assert.Contains(cookies, c => c.StartsWith(AccountEndpointsHint + "=1") && !c.Contains("httponly", StringComparison.OrdinalIgnoreCase));
            Cookie = cookies.Single(c => c.StartsWith("__Host-account=")).Split(';')[0];
            await Csrf();
            Id = (await http.GetFromJsonAsync<Profile>("v1/auth/me"))!.Id;
        }

        public Task<HttpResponseMessage> Get(string path) => http.GetAsync(path);
        public Task<HttpResponseMessage> Put(string path, object body) => http.PutAsJsonAsync(path, body);
        public Task<HttpResponseMessage> Delete(string path) => http.DeleteAsync(path);
        public Task<HttpResponseMessage> Post(string path, object body) => http.PostAsJsonAsync(path, body);
        public Task<HttpResponseMessage> Form(string path, HttpContent body) => http.PostAsync(path, body);
        public async Task<NoticePage> Notices(long after = 0) =>
            (await http.GetFromJsonAsync<NoticePage>("v1/notifications?after=" + after))!;
        public async Task<HttpStatusCode> Admin(string action, Guid id, string value) =>
            (await Post("v1/auth/admin/change", new AdminChange(action, id, value))).StatusCode;

        public HubConnection Hub(string path, string? origin = null)
        {
            var server = app.GetTestServer();
            var cookie = Cookie;
            return new HubConnectionBuilder().WithUrl("https://localhost" + path, o =>
            {
                o.Transports = HttpTransportType.WebSockets;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                if (cookie.Length > 0) o.Headers["Cookie"] = cookie;
                if (origin != null) o.Headers["Origin"] = origin;
                o.WebSocketFactory = async (context, token) =>
                {
                    var socket = server.CreateWebSocketClient();
                    socket.ConfigureRequest = request =>
                    {
                        if (cookie.Length > 0) request.Headers["Cookie"] = cookie;
                        request.Headers["Origin"] = origin ?? "https://localhost";
                    };
                    return await socket.ConnectAsync(context.Uri, token);
                };
            }).Build();
        }
    }

    private const string AccountEndpointsHint = "lm-signed-in";

    private static async Task Eventually(Func<Task<bool>> condition, string what, int milliseconds = 10000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail("Timed out waiting for " + what);
            await Task.Delay(50);
        }
    }

    private static Task Eventually(Func<bool> condition, string what, int milliseconds = 10000) =>
        Eventually(() => Task.FromResult(condition()), what, milliseconds);

    private static WebApplication RealtimeApp(string connection, string? redis = null, int revalidate = 1) =>
        Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection,
            "--ConnectionStrings:Redis", redis ?? "", "--Realtime:RevalidateSeconds", revalidate.ToString(),
            "--Realtime:RelayMilliseconds", "50", "--Realtime:JobPollMilliseconds", "100"], h => h.UseTestServer());

    private static async Task MigrateAll(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<DirectoryDb>().Database.MigrateAsync();
    }

    // Returns the authenticator key for staff, null for members.
    private static async Task<string?> Member(WebApplication app, string email, string? role = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<Member>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var member = new Member { Email = email, UserName = email, EmailConfirmed = true };
        Assert.True((await users.CreateAsync(member, Secret)).Succeeded);
        foreach (var name in new[] { "student", role }.OfType<string>())
        {
            if (!await roles.RoleExistsAsync(name)) Assert.True((await roles.CreateAsync(new(name))).Succeeded);
            Assert.True((await users.AddToRoleAsync(member, name)).Succeeded);
        }
        if (role == null) return null;
        Assert.True((await users.ResetAuthenticatorKeyAsync(member)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(member, true)).Succeeded);
        return await users.GetAuthenticatorKeyAsync(member);
    }

    private sealed class Listener
    {
        public readonly ConcurrentQueue<NoticeSignal> Notices = new();
        public readonly ConcurrentQueue<JobSignal> Jobs = new();
        public int Revoked;
        public volatile bool Closed;

        public HubConnection Attach(HubConnection hub)
        {
            hub.On<NoticeSignal>("Notice", Notices.Enqueue);
            hub.On<JobSignal>("Jobs", Jobs.Enqueue);
            hub.On("Revoked", () => Interlocked.Increment(ref Revoked));
            hub.Closed += _ => { Closed = true; return Task.CompletedTask; };
            return hub;
        }
    }

    [PostgreSqlFact]
    public Task RealtimeDeliveryAndRevocation() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await app.StartAsync();
        var ownerKey = await Member(app, "owner@example.test", "owner");
        var stewardKey = await Member(app, "steward@example.test", "data-steward");
        await Member(app, "alice@example.test");
        await Member(app, "bob@example.test");
        var owner = new Visitor(app);
        await owner.SignIn("owner@example.test", ownerKey);
        var alice = new Visitor(app);
        await alice.SignIn("alice@example.test");
        var bob = new Visitor(app);
        await bob.SignIn("bob@example.test");

        // Anonymous and cross-site sockets are refused before a hub is created.
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => new Visitor(app).Hub("/hubs/notifications").StartAsync());
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => alice.Hub("/hubs/notifications", "https://evil.example").StartAsync());

        var aliceEvents = new Listener();
        var bobEvents = new Listener();
        await using var aliceHub = aliceEvents.Attach(alice.Hub("/hubs/notifications"));
        await using var bobHub = bobEvents.Attach(bob.Hub("/hubs/notifications"));
        await aliceHub.StartAsync();
        await bobHub.StartAsync();
        var registry = app.Services.GetRequiredService<ConnectionRegistry>();
        // The handshake completes before OnConnectedAsync registers the socket.
        await Eventually(() => registry.Count("notifications") == 2, "two registered sockets");

        // Two users: only the addressed member is signalled, and only with identifiers.
        Assert.Equal(HttpStatusCode.NoContent, await owner.Admin("invite", alice.Id, "author"));
        await Eventually(() => !aliceEvents.Notices.IsEmpty, "alice notice");
        var first = Assert.Single(aliceEvents.Notices);
        Assert.Equal((1, NoticeKinds.RoleInvited), (first.V, first.Kind));
        var page = await alice.Notices();
        var notice = Assert.Single(page.Items);
        Assert.Equal((first.Id, first.Seq, "author", false), (notice.Id, notice.Seq, notice.Detail, notice.Read));
        Assert.Equal(1, page.Unread);
        await Task.Delay(300);
        Assert.Empty(bobEvents.Notices);
        Assert.Empty((await bob.Notices()).Items);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Post($"v1/notifications/{notice.Id}/read", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await alice.Get("v1/notifications?limit=500")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new Visitor(app).Get("v1/notifications")).StatusCode);

        // Duplicate delivery: a redelivered outbox event resolves to the same notice and the same sequence.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<AccountsDb>();
            Assert.Equal(1, await accounts.Events.Where(e => e.MemberId == alice.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Published, (DateTimeOffset?)null)));
        }
        await Eventually(() => aliceEvents.Notices.Count == 2, "redelivered signal");
        Assert.Single(aliceEvents.Notices.Select(n => (n.Id, n.Seq)).Distinct());
        Assert.Single((await alice.Notices()).Items);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<INoticeStore>();
            var source = Guid.NewGuid();
            var once = await store.AnnounceAsync(new(bob.Id, NoticeKinds.RoleChanged, "", source), default);
            var twice = await store.AnnounceAsync(new(bob.Id, NoticeKinds.RoleChanged, "", source), default);
            Assert.Equal(once!.Notice, twice!.Notice);
            Assert.Equal((true, false), (once.Fresh, twice.Fresh));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.AnnounceAsync(new(bob.Id, "free-text", "", Guid.NewGuid()), default));
        }

        // Dropped events: changes while disconnected are recovered from the durable sequence on reconnect.
        await aliceHub.StopAsync();
        Assert.Equal(HttpStatusCode.NoContent, await owner.Admin("invite", alice.Id, "reviewer"));
        await Eventually(async () => (await alice.Notices(first.Seq)).Items.Length == 1, "missed notice persisted");
        Assert.Equal(2, aliceEvents.Notices.Count);
        await aliceHub.StartAsync();
        aliceEvents.Closed = false;
        var missed = Assert.Single((await alice.Notices(first.Seq)).Items);
        Assert.Equal(("reviewer", 2), (missed.Detail, (await alice.Notices()).Unread));
        Assert.Equal(HttpStatusCode.NoContent, (await alice.Post($"v1/notifications/{notice.Id}/read", new { })).StatusCode);
        Assert.Equal(1, (await alice.Notices()).Unread);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.Post("v1/notifications/read-all", new { })).StatusCode);
        Assert.Equal(0, (await alice.Notices()).Unread);

        // Job monitor: members are denied over HTTP and at the hub; operators get version markers.
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Get("v1/realtime/jobs")).StatusCode);
        var denied = new Listener();
        await using var deniedHub = denied.Attach(alice.Hub("/hubs/jobs"));
        try { await deniedHub.StartAsync(); } catch (Exception) { denied.Closed = true; }
        await Eventually(() => denied.Closed, "denied job socket closed");
        var steward = new Visitor(app);
        await steward.SignIn("steward@example.test", stewardKey);
        var operatorEvents = new Listener();
        await using var stewardJobs = operatorEvents.Attach(steward.Hub("/hubs/jobs"));
        await stewardJobs.StartAsync();
        var stewardNoticeEvents = new Listener();
        await using var stewardNotices = stewardNoticeEvents.Attach(steward.Hub("/hubs/notifications"));
        await stewardNotices.StartAsync();
        var before = (await (await steward.Get("v1/realtime/jobs")).Content.ReadFromJsonAsync<JobSnapshot>())!;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var jobs = scope.ServiceProvider.GetRequiredService<CountryJobs>();
            Assert.True(await jobs.ScheduleInvalidationAsync("realtime-test", DateTimeOffset.UtcNow.AddHours(1), default));
            await scope.ServiceProvider.GetRequiredService<DirectoryDb>().Database.ExecuteSqlRawAsync(
                "UPDATE directory.outbox SET poisoned_at = now(), attempts = 5, last_error = 'Synthetic' WHERE job_key = 'invalidate:realtime-test'");
        }
        await Eventually(() => operatorEvents.Jobs.Any(j => j.Version != before.Version), "job version marker");
        var after = (await (await steward.Get("v1/realtime/jobs")).Content.ReadFromJsonAsync<JobSnapshot>())!;
        Assert.Equal(operatorEvents.Jobs.Last().Version, after.Version);
        Assert.Equal(1, after.Failed);
        Assert.Equal(("failed", "Synthetic"), (after.Recent[0].State, after.Recent[0].Error));
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Post("v1/realtime/jobs/replay", new JobReplay("invalidate:realtime-test"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await steward.Post("v1/realtime/jobs/replay", new JobReplay("invalidate:realtime-test"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await steward.Post("v1/realtime/jobs/replay", new JobReplay("invalidate:realtime-test"))).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccountsDb>().Changes
                .AnyAsync(c => c.Action == "replay-job" && c.Actor == steward.Id));

        // Permission revocation: removing the role closes the operator's sockets on its own.
        Assert.Equal(HttpStatusCode.NoContent, await owner.Admin("remove", steward.Id, "data-steward"));
        await Eventually(() => operatorEvents.Closed && stewardNoticeEvents.Closed, "revoked sockets closed");
        Assert.Equal(HttpStatusCode.Unauthorized, (await steward.Get("v1/realtime/jobs")).StatusCode);

        // Heartbeat revalidation still closes a socket when no revocation message arrives.
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AccountsDb>().Sessions.Where(s => s.MemberId == alice.Id).ExecuteDeleteAsync();
        await Eventually(() => aliceEvents.Closed, "heartbeat revalidation");

        // Logout disposal: the server closes the socket and the old cookie cannot reconnect.
        Assert.False(bobEvents.Closed);
        var logout = await bob.Post("v1/auth/logout", new { });
        logout.EnsureSuccessStatusCode();
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"), c => c.StartsWith(AccountEndpointsHint + "=;"));
        await Eventually(() => bobEvents.Closed, "logout closed socket");
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => bob.Hub("/hubs/notifications").StartAsync());
        await Eventually(() => registry.Count("notifications") == 0, "registry drained");
        await app.StopAsync();
    });

    [RedisFact]
    public Task RealtimeAcrossTwoInstances() => WithDatabaseAsync(async (_, connection) =>
    {
        var redis = Environment.GetEnvironmentVariable("REALTIME_TEST_REDIS")!;
        // A long heartbeat isolates the Redis revocation path from periodic revalidation.
        await using var first = RealtimeApp(connection, redis, 300);
        await using var second = RealtimeApp(connection, redis, 300);
        await MigrateAll(first);
        await first.StartAsync();
        await second.StartAsync();
        var ownerKey = await Member(first, "owner@example.test", "owner");
        await Member(first, "alice@example.test");
        var owner = new Visitor(second);
        await owner.SignIn("owner@example.test", ownerKey);
        var alice = new Visitor(first);
        await alice.SignIn("alice@example.test");
        var events = new Listener();
        await using var hub = events.Attach(alice.Hub("/hubs/notifications"));
        await hub.StartAsync();
        await Eventually(() => first.Services.GetRequiredService<ConnectionRegistry>().Count("notifications") == 1, "socket on first");
        Assert.Equal(0, second.Services.GetRequiredService<ConnectionRegistry>().Count("notifications"));

        // Both instances relay concurrently. SKIP LOCKED and the source key keep one notice per event.
        foreach (var role in new[] { "author", "reviewer", "moderator" })
            Assert.Equal(HttpStatusCode.NoContent, await owner.Admin("invite", alice.Id, role));
        await Eventually(() => events.Notices.Count >= 3, "backplane delivery to the other instance");
        await Task.Delay(500);
        Assert.Equal(3, events.Notices.Count);
        Assert.Equal(3, events.Notices.Select(n => n.Seq).Distinct().Count());
        Assert.Equal(3, (await alice.Notices()).Items.Length);

        // A revocation raised on the second instance closes the socket held by the first one.
        var session = (await (await alice.Get("v1/auth/me")).Content.ReadFromJsonAsync<Profile>())!.Sessions.Single().Id;
        Assert.Equal(HttpStatusCode.NoContent, await owner.Admin("terminate", session, ""));
        await Eventually(() => events.Closed, "cross-instance revocation", 5000);
        await first.StopAsync();
        await second.StopAsync();
    });
}

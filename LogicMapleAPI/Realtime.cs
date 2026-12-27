using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.Notifications.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace LogicMaple.Api;

public sealed record Revocation(Guid? Member, Guid? Session);
public sealed record JobReplay(string Key);
public sealed record RealtimeSettings(TimeSpan Revalidate, TimeSpan JobPoll, TimeSpan Relay, string[] Origins);

internal static class RealtimeMetrics
{
    public static readonly Meter Meter = new("LogicMaple.Realtime");
    public static readonly Counter<long> Events = Meter.CreateCounter<long>("realtime.events");
    public static void Count(string outcome) => Events.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}

internal sealed record Live(string Id, string Hub, Guid Member, Guid Session, HubCallerContext Context);

// Each instance tracks only its own sockets. Cross-instance work arrives through the Redis backplane or revocation channel.
public sealed class ConnectionRegistry
{
    private readonly ConcurrentDictionary<string, Live> live = new();

    internal void Add(HubCallerContext context, string hub)
    {
        var user = context.User!;
        live[context.ConnectionId] = new(context.ConnectionId, hub,
            Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), Guid.Parse(user.FindFirstValue("sid")!), context);
    }

    internal void Remove(string id) => live.TryRemove(id, out _);
    internal Live[] All() => live.Values.ToArray();
    public int Count(string hub) => live.Values.Count(l => l.Hub == hub);
    internal string[] Ids(string hub) => live.Values.Where(l => l.Hub == hub).Select(l => l.Id).ToArray();
}

[Authorize]
public sealed class NotificationHub(ConnectionRegistry registry) : Hub<INotificationClient>
{
    public override async Task OnConnectedAsync()
    {
        registry.Add(Context, "notifications");
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

[Authorize]
public sealed class JobHub(ConnectionRegistry registry) : Hub<IJobClient>
{
    public override async Task OnConnectedAsync()
    {
        if (!Access.CanManageDirectory(Context.User!))
            throw new HubException("denied");
        registry.Add(Context, "jobs");
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

// Revocations fan out to every instance through Redis. The periodic guard pass covers a Redis outage.
public sealed class RealtimeSignals : IAsyncDisposable
{
    private static readonly RedisChannel Channel = RedisChannel.Literal("logicmaple:realtime:revoke");
    private readonly Channel<Revocation> local = System.Threading.Channels.Channel.CreateBounded<Revocation>(
        new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Lazy<Task<ConnectionMultiplexer>>? redis;
    private readonly IHubContext<NotificationHub, INotificationClient> notices;
    private readonly ILogger<RealtimeSignals> logger;

    public RealtimeSignals(IConfiguration configuration, IHubContext<NotificationHub, INotificationClient> notices,
        ILogger<RealtimeSignals> logger)
    {
        (this.notices, this.logger) = (notices, logger);
        var connection = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(connection)) return;
        var options = ConfigurationOptions.Parse(connection);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 1000;
        options.AsyncTimeout = 1000;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        redis = new(() => ConnectionMultiplexer.ConnectAsync(options));
    }

    internal ChannelReader<Revocation> Reader => local.Reader;

    internal async Task SubscribeAsync(CancellationToken token)
    {
        if (redis == null) return;
        var client = await redis.Value.WaitAsync(token);
        await client.GetSubscriber().SubscribeAsync(Channel, (_, value) =>
        {
            var text = value.ToString();
            if (text.Length > 2 && Guid.TryParse(text[2..], out var id))
                local.Writer.TryWrite(text[0] == 'm' ? new(id, null) : new(null, id));
        });
    }

    public async Task RevokeAsync(Revocation revocation)
    {
        local.Writer.TryWrite(revocation);
        if (redis == null) return;
        try
        {
            var client = await redis.Value.WaitAsync(TimeSpan.FromSeconds(2));
            var text = revocation.Member is { } m ? "m:" + m : "s:" + revocation.Session;
            await client.GetSubscriber().PublishAsync(Channel, text);
        }
        catch (Exception error) when (error is RedisException or TimeoutException)
        {
            RealtimeMetrics.Count("revoke_publish_failed");
            logger.LogWarning("Revocation publish failed ({Type}). Other instances revalidate on their next pass", error.GetType().Name);
        }
    }

    public async Task NoticeAsync(Guid member, NoticeSignal signal)
    {
        try
        {
            await notices.Clients.User(member.ToString()).Notice(signal);
            RealtimeMetrics.Count("notice_sent");
        }
        catch (Exception error) when (error is RedisException or TimeoutException or IOException)
        {
            // The notice is durable. Clients recover it on reconnect or refresh.
            RealtimeMetrics.Count("notice_send_failed");
            logger.LogWarning("Live notice delivery failed ({Type})", error.GetType().Name);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (redis is { IsValueCreated: true })
        {
            try { await (await redis.Value).DisposeAsync(); }
            catch (RedisException) { RealtimeMetrics.Count("disconnect_error"); }
        }
    }
}

// Heartbeat revalidation: sockets outlive the HTTP request that authorized them, so access is checked again.
public sealed class ConnectionGuard(ConnectionRegistry registry, RealtimeSignals signals, IServiceScopeFactory scopes,
    IHubContext<NotificationHub, INotificationClient> notices, IHubContext<JobHub, IJobClient> jobs,
    RealtimeSettings settings, ILogger<ConnectionGuard> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = Task.Run(async () =>
        {
            for (var delay = 1; !stoppingToken.IsCancellationRequested; delay = Math.Min(delay * 2, 30))
            {
                try { await signals.SubscribeAsync(stoppingToken); return; }
                catch (Exception error) when (error is RedisException or TimeoutException)
                {
                    logger.LogWarning("Revocation channel unavailable ({Type})", error.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
                }
            }
        }, stoppingToken);
        var next = DateTimeOffset.UtcNow + settings.Revalidate;
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = next - DateTimeOffset.UtcNow;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(wait > TimeSpan.Zero ? wait : TimeSpan.Zero);
            var targeted = new List<Revocation>();
            try
            {
                if (await signals.Reader.WaitToReadAsync(timeout.Token))
                    while (targeted.Count < 256 && signals.Reader.TryRead(out var item)) targeted.Add(item);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
            var everything = targeted.Count == 0;
            if (everything) next = DateTimeOffset.UtcNow + settings.Revalidate;
            var candidates = registry.All().Where(l => everything || targeted.Any(r =>
                r.Member == l.Member || r.Session == l.Session)).ToArray();
            if (candidates.Length == 0) continue;
            try { await RevalidateAsync(candidates, stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // Fail open only for the duration of one pass. A database outage also blocks every HTTP refetch.
                logger.LogWarning("Connection revalidation failed ({Type})", error.GetType().Name);
            }
        }
    }

    internal async Task RevalidateAsync(IReadOnlyCollection<Live> connections, CancellationToken token)
    {
        foreach (var session in connections.GroupBy(l => l.Session))
        {
            await using var scope = scopes.CreateAsyncScope();
            var identity = new ClaimsIdentity([new Claim("sid", session.Key.ToString())], "account");
            var valid = await AccountEndpoints.Hydrate(identity, session.Key, scope.ServiceProvider, token);
            var principal = new ClaimsPrincipal(identity);
            foreach (var live in session)
            {
                if (valid && (live.Hub != "jobs" || Access.CanManageDirectory(principal))) continue;
                RealtimeMetrics.Count("revoked");
                try
                {
                    if (live.Hub == "jobs") await jobs.Clients.Client(live.Id).Revoked();
                    else await notices.Clients.Client(live.Id).Revoked();
                }
                catch (Exception error) when (error is RedisException or TimeoutException or IOException)
                {
                    RealtimeMetrics.Count("revoke_notify_failed");
                }
                registry.Remove(live.Id);
                live.Context.Abort();
            }
        }
    }
}

// Pushes a version marker to local monitor sockets only, so N instances never duplicate one change.
public sealed class JobFeed(ConnectionRegistry registry, IServiceScopeFactory scopes, IHubContext<JobHub, IJobClient> hub,
    RealtimeSettings settings, ILogger<JobFeed> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? last = null;
        using var timer = new PeriodicTimer(settings.JobPoll);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var ids = registry.Ids("jobs");
            if (ids.Length == 0) { last = null; continue; }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var snapshot = await scope.ServiceProvider.GetRequiredService<JobMonitor>().SnapshotAsync(stoppingToken);
                if (snapshot.Version == last) continue;
                await hub.Clients.Clients(ids).Jobs(new(1, snapshot.Version));
                last = snapshot.Version;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Job feed failed ({Type})", error.GetType().Name);
            }
        }
    }
}

// Relays the Accounts outbox into durable notices, then signals live sockets after commit.
public sealed class AccountRelay(IServiceScopeFactory scopes, RealtimeSignals signals, RealtimeSettings settings,
    ILogger<AccountRelay> logger) : BackgroundService
{
    private static string Kind(string source) => source switch
    {
        "invited" => NoticeKinds.RoleInvited,
        "role-changed" => NoticeKinds.RoleChanged,
        "session-ended" => NoticeKinds.SessionEnded,
        _ => throw new InvalidOperationException("Unknown account event")
    };

    public async Task<int> RunOnceAsync(CancellationToken token)
    {
        var delivered = new List<(AccountEvent Event, NoticeView Notice)>();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<INoticeStore>();
            await scope.ServiceProvider.GetRequiredService<AccountEvents>().RelayAsync(async (e, ct) =>
                delivered.Add((e, (await store.AnnounceAsync(new(e.MemberId, Kind(e.Kind), e.Detail, e.Id), ct))!.Notice)), 50, token);
        }
        foreach (var (e, notice) in delivered)
        {
            if (e.Kind == "role-changed") await signals.RevokeAsync(new(e.MemberId, null));
            if (e.SessionId is { } session) await signals.RevokeAsync(new(null, session));
            await signals.NoticeAsync(e.MemberId, new(1, notice.Seq, notice.Id, notice.Kind));
        }
        return delivered.Count;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
                failures = 0;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                failures = Math.Min(failures + 1, 5);
                logger.LogWarning("Account event relay failed ({Type})", error.GetType().Name);
            }
            var delay = settings.Relay * (1 << failures) + TimeSpan.FromMilliseconds(Random.Shared.Next(250));
            await Task.Delay(delay, stoppingToken);
        }
    }
}

internal static class RealtimeEndpoints
{
    public static void AddRealtime(this IServiceCollection services, IConfiguration configuration, string? connection)
    {
        var section = configuration.GetSection("Realtime");
        services.AddSingleton(new RealtimeSettings(
            TimeSpan.FromSeconds(Math.Clamp(section.GetValue("RevalidateSeconds", 15), 1, 300)),
            TimeSpan.FromMilliseconds(Math.Clamp(section.GetValue("JobPollMilliseconds", 2000), 100, 60000)),
            TimeSpan.FromMilliseconds(Math.Clamp(section.GetValue("RelayMilliseconds", 1000), 50, 60000)),
            section.GetSection("Origins").Get<string[]>() ?? []));
        var signalr = services.AddSignalR(o =>
        {
            o.KeepAliveInterval = TimeSpan.FromSeconds(15);
            o.ClientTimeoutInterval = TimeSpan.FromSeconds(35);
            o.HandshakeTimeout = TimeSpan.FromSeconds(10);
            o.MaximumReceiveMessageSize = 1024;
            o.EnableDetailedErrors = false;
        });
        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
            signalr.AddStackExchangeRedis(redis, o =>
            {
                o.Configuration.ChannelPrefix = RedisChannel.Literal("logicmaple");
                o.Configuration.AbortOnConnectFail = false;
            });
        services.AddSingleton<ConnectionRegistry>();
        services.AddSingleton<RealtimeSignals>();
        services.AddSingleton<ConnectionGuard>();
        services.AddHostedService(s => s.GetRequiredService<ConnectionGuard>());
        services.AddRateLimiter(o => o.AddPolicy("realtime", c => RateLimitPartition.GetFixedWindowLimiter(
            c.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? c.Connection.RemoteIpAddress?.ToString() ?? "local",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) })));
        services.AddDbContext<NotificationsDb>(o => { if (connection != null) NotificationsDb.Configure(o, connection); });
        services.AddScoped<INoticeStore, NoticeStore>();
        services.AddScoped<AccountEvents>();
        services.AddScoped<JobMonitor>();
        services.AddScoped<CountryJobs>();
        services.AddSingleton<AccountRelay>();
        if (string.IsNullOrWhiteSpace(connection)) return;
        services.AddHostedService(s => s.GetRequiredService<AccountRelay>());
        services.AddHostedService<JobFeed>();
    }

    private static Guid Me(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void MapRealtime(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<RealtimeSettings>();
        app.Use(async (ctx, next) =>
        {
            // Browsers send Origin on WebSocket upgrades. Reject cross-site sockets that would ride the session cookie.
            if (ctx.Request.Path.StartsWithSegments("/hubs") && ctx.Request.Headers.Origin is [{ } origin] &&
                !(Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(uri.Authority, ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)) &&
                !settings.Origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                ctx.Response.StatusCode = 403;
                return;
            }
            await next();
        });
        void Hub(HttpConnectionDispatcherOptions o)
        {
            o.Transports = HttpTransportType.WebSockets | HttpTransportType.LongPolling;
            o.CloseOnAuthenticationExpiration = true;
        }
        app.MapHub<NotificationHub>("/hubs/notifications", Hub).RequireAuthorization().RequireRateLimiting("realtime");
        app.MapHub<JobHub>("/hubs/jobs", Hub).RequireAuthorization().RequireRateLimiting("realtime");
        app.MapHub<ProjectHub>("/hubs/projects", Hub).RequireAuthorization().RequireRateLimiting("realtime");
        var notices = app.MapGroup("/v1/notifications").RequireAuthorization().RequireRateLimiting("realtime");
        notices.MapGet("", async (long? after, long? before, int? limit, string? topic, bool? unread, ClaimsPrincipal user, INoticeStore store, CancellationToken ct) =>
            after is < 0 || before is < 1 || limit is < 1 or > 50 || topic != null && !Topics.All.Contains(topic) ? Results.BadRequest() :
                Results.Ok(await store.PageAsync(Me(user), new(after ?? 0, before, limit ?? 20, topic, unread ?? false), ct)))
            .Produces<NoticePage>();
        notices.MapPost("/{id:guid}/read", async (Guid id, ClaimsPrincipal user, INoticeStore store, CancellationToken ct) =>
            await store.MarkReadAsync(Me(user), id, ct) ? Results.NoContent() : Results.NotFound());
        notices.MapPost("/read-all", async (ClaimsPrincipal user, INoticeStore store, CancellationToken ct) =>
        {
            await store.MarkAllAsync(Me(user), ct);
            return Results.NoContent();
        });
        var jobs = app.MapGroup("/v1/realtime/jobs").RequireAuthorization().RequireRateLimiting("realtime");
        jobs.MapGet("", async (ClaimsPrincipal user, JobMonitor monitor, CancellationToken ct) =>
            Access.CanManageDirectory(user) ? Results.Ok(await monitor.SnapshotAsync(ct)) : Results.Forbid())
            .Produces<JobSnapshot>();
        jobs.MapPost("/replay", async (JobReplay input, ClaimsPrincipal user, CountryJobs queue, AccountsDb audit, CancellationToken ct) =>
        {
            if (!Access.CanManageDirectory(user)) return Results.Forbid();
            if (input.Key is not { Length: > 0 and <= 160 }) return Results.BadRequest();
            if (!await queue.ReplayAsync(input.Key, ct)) return Results.NotFound();
            var actor = Me(user);
            audit.Changes.Add(new(Guid.NewGuid(), actor, Guid.Empty, "replay-job", "failed", input.Key[..Math.Min(input.Key.Length, 120)], DateTimeOffset.UtcNow));
            await audit.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }
}

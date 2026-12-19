using System.Text.Json;
using LogicMaple.Modules.Directory.Application;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace LogicMaple.Modules.Directory.Infrastructure;

public sealed class PageRedis : IAsyncDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>>? connection;
    private readonly SemaphoreSlim[] stripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public PageRedis(string? configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration))
            return;
        var options = ConfigurationOptions.Parse(configuration);
        options.AbortOnConnectFail = false;
        options.ConnectRetry = 1;
        options.ConnectTimeout = 500;
        options.AsyncTimeout = 500;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        connection = new(() => ConnectionMultiplexer.ConnectAsync(options));
    }

    internal SemaphoreSlim Gate(string key) => stripes[(uint)key.GetHashCode() % stripes.Length];

    internal async Task<IDatabase?> DatabaseAsync(CancellationToken token)
    {
        if (connection is null)
            return null;
        var client = await connection.Value.WaitAsync(TimeSpan.FromMilliseconds(600), token);
        return client.IsConnected ? client.GetDatabase() : null;
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is { IsValueCreated: true })
        {
            try
            {
                await (await connection.Value).DisposeAsync();
            }
            catch (RedisException)
            {
                DirectoryMetrics.Count(DirectoryMetrics.Cache, "disconnect_error");
            }
        }
        foreach (var gate in stripes)
            gate.Dispose();
    }
}

public sealed class CountryPageCache(DirectoryDb db, PageRedis redis) : ICountryPageCache
{
    public async Task<CountryPage> GetAsync(string? cursor, int limit, Func<CancellationToken, Task<CountryPage>> load,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IDatabase? cache;
        try
        {
            cache = await redis.DatabaseAsync(token);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            cache = null;
        }
        if (cache is null)
        {
            DirectoryMetrics.Count(DirectoryMetrics.Cache, "bypass");
            return await load(token);
        }

        // Old keys expire naturally. A fill racing a commit writes only to the old generation.
        var generation = await db.Database.SqlQueryRaw<Guid>(
            "SELECT generation AS \"Value\" FROM directory.page_epoch").SingleAsync(token);
        var key = $"logicmaple:directory:v1:published:{generation:N}:{cursor}:{limit}";
        var gate = redis.Gate(key);
        await gate.WaitAsync(token);
        try
        {
            try
            {
                var value = await cache.StringGetAsync(key).WaitAsync(token);
                if (value.HasValue && JsonSerializer.Deserialize<CountryPage>(value.ToString()) is { Items: not null } hit)
                {
                    DirectoryMetrics.Count(DirectoryMetrics.Cache, "hit");
                    return hit;
                }
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
            {
                DirectoryMetrics.Count(DirectoryMetrics.Cache, "read_error");
            }
            DirectoryMetrics.Count(DirectoryMetrics.Cache, "miss");
            var page = await load(token);
            try
            {
                var ttl = TimeSpan.FromSeconds(Random.Shared.Next(45, 76));
                await cache.StringSetAsync(key, JsonSerializer.Serialize(page), expiry: ttl).WaitAsync(token);
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException)
            {
                DirectoryMetrics.Count(DirectoryMetrics.Cache, "write_error");
            }
            return page;
        }
        finally
        {
            gate.Release();
        }
    }
}

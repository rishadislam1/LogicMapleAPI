using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using LogicMaple.Modules.Ingestion.Application;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class AcquisitionHttp(HttpClient client, IAcquisitionRights gate, HostBudget budgets, TimeProvider clock,
    TimeSpan? timeout = null) : IAcquisitionTransport
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const string Agent = "LogicMapleCollector";

    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, MaxResponseHeadersLength = 32,
            PooledConnectionLifetime = TimeSpan.Zero, ConnectTimeout = TimeSpan.FromSeconds(8),
            AutomaticDecompression = DecompressionMethods.None, ConnectCallback = ConnectPublicAddress
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static async ValueTask<Stream> ConnectPublicAddress(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        if (addresses.Length == 0 || addresses.Any(address => !PublicAddress(address)))
            throw new AcquisitionFailure("blocked-address");
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new AcquisitionFailure("connect-failed", true);
    }

    public static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) return PublicAddress(address.MapToIPv4());
        var b = address.GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] is > 0 and < 224 and not 10 and not 127 &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127) && !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] is >= 16 and <= 31) && !(b[0] == 192 && b[1] is 0 or 168) &&
                !(b[0] == 192 && b[1] == 88 && b[2] == 99) && !(b[0] == 198 && b[1] is 18 or 19) &&
                !(b[0] == 198 && b[1] == 51 && b[2] == 100) && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }
        return b.Length == 16 && (b[0] & 0xE0) == 0x20 &&
            !(b[0] == 0x20 && b[1] == 0x02) &&
            !(b[0] == 0x20 && b[1] == 0x01 && (b[2] < 2 || b[2] == 0x0d && b[3] == 0xb8)) &&
            !(b[0] == 0x3f && b[1] == 0xff);
    }

    public async Task<Downloaded> GetAsync(AcquisitionPlan plan, Uri url, AcquisitionRights rights, Validator? validator, CancellationToken ct)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var redirects = 0; redirects <= 4; redirects++)
        {
            if (!visited.Add(url.AbsoluteUri)) throw new AcquisitionFailure("redirect-loop");
            await gate.RequireAsync(plan, url, rights.Revision, false, ct);
            if (rights.Terms.Method == "permitted-page")
            {
                var robots = new Uri(url, "/robots.txt");
                var rules = await Request(plan, robots, rights, null, 128 * 1024, true, ct);
                if (rules.Redirect != null || !Robots.Allows(rules.Download!.Content, url.PathAndQuery))
                    throw new AcquisitionFailure("robots-denied");
            }
            var result = await Request(plan, url, rights, validator, MaxBytes, false, ct);
            if (result.Download != null) return result.Download;
            url = result.Redirect!;
            validator = null;
        }
        throw new AcquisitionFailure("redirect-limit");
    }

    private async Task<(Downloaded? Download, Uri? Redirect)> Request(AcquisitionPlan plan, Uri uri,
        AcquisitionRights rights, Validator? validator, int limit, bool robots, CancellationToken ct)
    {
        using var slot = await budgets.EnterAsync(uri.IdnHost, rights.Terms.RequestsPerMinute, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(20));
        try
        {
            await gate.RequireAsync(plan, uri, rights.Revision, false, deadline.Token);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd(Agent + "/1.0");
            if (EntityTagHeaderValue.TryParse(validator?.ETag, out var tag) && tag != EntityTagHeaderValue.Any)
                req.Headers.IfNoneMatch.Add(tag);
            req.Headers.IfModifiedSince = validator?.LastModified;
            using var response = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(uri, location, out var next))
                    throw new AcquisitionFailure("invalid-redirect");
                await gate.RequireAsync(plan, next, rights.Revision, false, deadline.Token);
                return (null, next);
            }
            if (status == 304 && validator != null) return (new(uri, [], validator, true), null);
            if (status is 429 or 503)
            {
                var now = clock.GetUtcNow();
                var retry = response.Headers.RetryAfter;
                var delta = retry?.Delta ?? TimeSpan.FromMinutes(1);
                var after = retry?.Date ?? (delta > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(delta));
                await budgets.DeferAsync(uri.IdnHost, after, ct);
                throw new AcquisitionFailure("http-" + status, true, after < now ? now : after);
            }
            if (robots && status is 404 or 410) return (new(uri, [], new(null, null), false), null);
            if (status != 200) throw new AcquisitionFailure("http-" + status, status >= 500);
            if (response.Content.Headers.ContentEncoding.Any(e => e != "identity")) throw new AcquisitionFailure("unsupported-encoding");
            if (response.Content.Headers.ContentLength > limit) throw new AcquisitionFailure("size-limit");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            return (new(uri, await ReadBounded(stream, limit, deadline.Token),
                new(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified), false), null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AcquisitionFailure("timeout", true); }
        catch (HttpRequestException error) when (error.InnerException is AcquisitionFailure refusal)
        { throw new AcquisitionFailure(refusal.Code, refusal.Retryable); }
        catch (HttpRequestException) { throw new AcquisitionFailure("transport-failed", true); }
        catch (IOException) { throw new AcquisitionFailure("transport-failed", true); }
    }

    public static async Task<byte[]> ReadBounded(Stream stream, int cap, CancellationToken ct)
    {
        var bytes = new byte[32768];
        using var output = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(bytes.AsMemory(), ct)) != 0)
        {
            if (output.Length + read > cap) throw new AcquisitionFailure("size-limit");
            output.Write(bytes, 0, read);
        }
        return output.ToArray();
    }
}

public sealed class HostBudget(TimeProvider clock, Func<string, int, CancellationToken, Task<DateTimeOffset>>? reserve = null,
    Func<string, DateTimeOffset, CancellationToken, Task>? defer = null)
{
    private sealed class Slot
    {
        public SemaphoreSlim Gate { get; } = new(1);
        public DateTimeOffset Previous { get; set; }
        public int Limit { get; set; } = 60;
    }
    private readonly ConcurrentDictionary<string, Slot> hosts = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IDisposable> EnterAsync(string host, int perMinute, CancellationToken ct)
    {
        var slot = hosts.GetOrAdd(host, _ => new());
        await slot.Gate.WaitAsync(ct);
        try
        {
            slot.Limit = Math.Min(slot.Limit, Math.Clamp(perMinute, 1, 60));
            var due = reserve == null ? slot.Previous.AddSeconds(60d / slot.Limit) : await reserve(host, slot.Limit, ct);
            var delay = due - clock.GetUtcNow();
            if (delay > TimeSpan.FromMinutes(2)) throw new AcquisitionFailure("host-budget", true, due);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
            slot.Previous = clock.GetUtcNow();
            return new Release(slot.Gate);
        }
        catch { slot.Gate.Release(); throw; }
    }

    public async Task DeferAsync(string host, DateTimeOffset until, CancellationToken ct)
    {
        var slot = hosts.GetOrAdd(host, _ => new());
        if (until > slot.Previous) slot.Previous = until;
        if (defer != null) await defer(host, until, ct);
    }

    private sealed class Release(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

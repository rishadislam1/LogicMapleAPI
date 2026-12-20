using System.Text;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.Playwright;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class OfflineChromium(bool enabled, string? channel = null) : IOfflineRenderer
{
    public async Task<byte[]> RenderAsync(byte[] html, CancellationToken ct)
    {
        if (!enabled) throw new AcquisitionFailure("renderer-disabled");
        const string policy = """
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; object-src 'none'; frame-src 'none'">
            """;
        try
        {
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new()
            {
                Headless = true, ChromiumSandbox = true, Channel = channel, Timeout = 8000,
                Args = ["--no-proxy-server", "--disable-quic", "--host-resolver-rules=MAP * ~NOTFOUND",
                    "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"]
            });
            await using var context = await browser.NewContextAsync(new()
            {
                Offline = true, AcceptDownloads = false, ServiceWorkers = ServiceWorkerPolicy.Block
            });
            await context.RouteAsync("**/*", route => route.AbortAsync());
            var page = await context.NewPageAsync();
            var input = new UTF8Encoding(false, true).GetString(html).TrimStart('\uFEFF');
            await page.SetContentAsync(policy + input, new() { Timeout = 8000, WaitUntil = WaitUntilState.DOMContentLoaded }).WaitAsync(ct);
            var body = await page.ContentAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
            if (Encoding.UTF8.GetByteCount(body) > AcquisitionHttp.MaxBytes) throw new AcquisitionFailure("size-limit");
            return Encoding.UTF8.GetBytes(body);
        }
        catch (PlaywrightException) { throw new AcquisitionFailure("render-failed", true); }
        catch (System.TimeoutException) { throw new AcquisitionFailure("render-timeout", true); }
        catch (DecoderFallbackException) { throw new AcquisitionFailure("malformed-file"); }
    }
}

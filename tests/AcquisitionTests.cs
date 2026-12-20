using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Xunit;

namespace LogicMaple.Tests;

public sealed class AcquisitionTests
{
    private static readonly Uri Entry = new("https://register.example.test/open/data");
    private static readonly AcquisitionPlan Plan = new(Guid.NewGuid(), Entry, FeedFormat.Api);
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(40);

    private sealed class FixtureClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Gate : IAcquisitionRights
    {
        public string Method = "api";
        public bool Retention;
        public Task<AcquisitionRights> RequireAsync(AcquisitionPlan plan, Uri url, int? revision, bool upload, CancellationToken ct)
        {
            var terms = SourceRuleTests.Terms(Method) with { RetainSnapshots = Retention, AllowedUrls = [
                "https://register.example.test/open", "https://register.example.test/robots.txt"] };
            if (!terms.Allows(url.AbsoluteUri)) throw new AcquisitionFailure("url-not-allowed");
            if (upload != (Method == "manual-import")) throw new AcquisitionFailure("method-not-approved");
            return Task.FromResult(new AcquisitionRights(1, terms));
        }
    }

    private sealed class MemoryState : IAcquisitionState
    {
        public readonly Dictionary<Guid, Checkpoint> Runs = [];
        public readonly List<Snapshot> Pages = [];
        public Task<Checkpoint?> ReadAsync(Guid id, CancellationToken ct) => Task.FromResult(Runs.GetValueOrDefault(id));
        public Task CreateAsync(Checkpoint cp, CancellationToken ct) { Runs.Add(cp.Id, cp); return Task.CompletedTask; }
        public Task<Snapshot?> PreviousAsync(Checkpoint cp, string requested, CancellationToken ct) => Task.FromResult(
            Pages.LastOrDefault(p => p.Run != cp.Id && p.Requested == requested && p.State != "quarantined"));
        public Task<bool> SeenAsync(Guid run, string url, CancellationToken ct) => Task.FromResult(
            Pages.Any(p => p.Run == run && (p.Requested == url || p.FinalUrl == url)));
        public Task SaveAsync(Checkpoint before, Checkpoint after, Snapshot? snapshot, CancellationToken ct)
        {
            Assert.Equal(Runs[before.Id], before);
            Runs[after.Id] = after;
            if (snapshot != null) Pages.Add(snapshot);
            return Task.CompletedTask;
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => send(r, ct);
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static AcquisitionRunner Runner(HttpClient client, Gate gate, MemoryState state, FixtureClock clock) =>
        new(gate, new AcquisitionHttp(client, gate, new HostBudget(clock, (_, _, _) => Task.FromResult(clock.Now)),
            clock, Deadline), state, new OfflineChromium(false), clock);

    [Fact]
    public async Task PaginationRetriesAndResumesWithValidators()
    {
        var requests = new List<string>();
        var fail = true;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            requests.Add(request.RequestUri!.PathAndQuery);
            var last = request.RequestUri.Query == "?page=2";
            if (last && fail)
            {
                fail = false;
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
                return Task.FromResult(limited);
            }
            if (request.Headers.IfNoneMatch.Any())
            {
                Assert.NotNull(request.Headers.IfModifiedSince);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            }
            var response = Ok(last ? """{"items":[2]}""" : """{"items":[1],"next":"?page=2"}""");
            response.Headers.ETag = new EntityTagHeaderValue(last ? "\"last\"" : "\"first\"");
            response.Content.Headers.LastModified = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
            return Task.FromResult(response);
        }));
        var gate = new Gate();
        var store = new MemoryState();
        var clock = new FixtureClock();
        var runner = Runner(http, gate, store, clock);
        var partial = await runner.StartAsync(Plan, default);
        Assert.Equal("http-429", partial.Status);
        Assert.Equal(clock.Now.AddSeconds(90), partial.RetryAt);
        Assert.Equal(1, partial.Pages);
        Assert.Equal("retry", (await runner.ResumeAsync(partial.Run, default)).Status);
        clock.Now = clock.Now.AddSeconds(90);
        Assert.Equal("complete", (await Runner(http, gate, store, clock).ResumeAsync(partial.Run, default)).Status);
        Assert.Equal(new[] { "/open/data", "/open/data?page=2", "/open/data?page=2" }, requests);
        var conditional = await runner.StartAsync(Plan, default);
        Assert.Equal(2, conditional.Pages);
        Assert.All(store.Pages.Where(p => p.Run == conditional.Run), p => Assert.Equal("unchanged", p.State));
        Assert.All(store.Pages, p => { Assert.Equal(64, p.Digest.Length); Assert.Null(p.Body); });
    }

    [Fact]
    public async Task LoopTimeoutAndUnsafeRedirectStopWithoutFollowing()
    {
        var count = 0;
        using var loop = new HttpClient(new Handler((_, _) => {
            count++;
            return Task.FromResult(Ok("""{"items":[1],"next":"/open/data"}"""));
        }));
        var gate = new Gate();
        var clock = new FixtureClock();
        Assert.Equal("pagination-loop", (await Runner(loop, gate, new(), clock).StartAsync(Plan, default)).Status);
        Assert.Equal(1, count);
        using var timeout = new HttpClient(new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Ok("[]");
        }));
        Assert.Equal("timeout", (await Runner(timeout, gate, new(), clock).StartAsync(Plan, default)).Status);
        using var redirect = new HttpClient(new Handler((_, _) =>
        {
            count++;
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://unapproved.example.test/fixture");
            return Task.FromResult(response);
        }));
        Assert.Equal("url-not-allowed", (await Runner(redirect, gate, new(), clock).StartAsync(Plan, default)).Status);
        Assert.Equal(2, count);
        await Assert.ThrowsAsync<AcquisitionFailure>(() => Runner(redirect, gate, new(), clock)
            .StartAsync(Plan with { Entry = new("https://unapproved.example.test/fixture") }, default));
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task RobotsAndUploadsFailClosed()
    {
        var count = 0;
        using var http = new HttpClient(new Handler((r, _) =>
        {
            count++;
            Assert.Equal("/robots.txt", r.RequestUri!.AbsolutePath);
            return Task.FromResult(Ok("User-agent: *\nDisallow: /open\nAllow: /open/public$"));
        }));
        var gate = new Gate { Method = "permitted-page" };
        var clock = new FixtureClock();
        Assert.Equal("robots-denied", (await Runner(http, gate, new(), clock)
            .StartAsync(Plan with { Format = FeedFormat.Html }, default)).Status);
        Assert.Equal(1, count);
        gate.Method = "manual-import";
        var store = new MemoryState();
        var runner = Runner(http, gate, store, clock);
        var upload = Plan with { Format = FeedFormat.Csv };
        using var unreadable = new MemoryStream("one,two\nonly one"u8.ToArray());
        Assert.Equal("malformed-file", (await runner.UploadAsync(upload, unreadable, (_, _) => Task.FromResult(true), default)).Status);
        using var rejected = new MemoryStream("one,two\n1,2"u8.ToArray());
        Assert.Equal("scan-rejected", (await runner.UploadAsync(upload, rejected, (_, _) => Task.FromResult(false), default)).Status);
        Assert.All(store.Pages, p => { Assert.Equal("quarantined", p.State); Assert.Null(p.Body); });
        gate.Retention = true;
        using var clean = new MemoryStream("one,two\n1,2"u8.ToArray());
        Assert.Equal("complete", (await runner.UploadAsync(upload, clean, (_, _) => Task.FromResult(true), default)).Status);
        Assert.NotNull(store.Pages.Last().Body);
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::ffff:192.168.1.7", false)]
    [InlineData("::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void AddressPolicy(string value, bool allowed) => Assert.Equal(allowed, AcquisitionHttp.PublicAddress(IPAddress.Parse(value)));

    [Theory]
    [InlineData(FeedFormat.Api, "{\"items\":[1]}", 1)]
    [InlineData(FeedFormat.Json, "[1,2]", 2)]
    [InlineData(FeedFormat.Csv, "name,cost\n\"Sample, text\",900", 1)]
    [InlineData(FeedFormat.Xml, "<rows><row/><row/></rows>", 2)]
    [InlineData(FeedFormat.Html, "<article>Fixture</article><a href='/next'>Link</a>", 1)]
    [InlineData(FeedFormat.Sitemap, "<urlset><url><loc>https://register.example.test/open/page</loc></url></urlset>", 1)]
    public void ParsesFixture(FeedFormat format, string input, int rows) =>
        Assert.Equal(rows, FeedParser.Parse(format, Encoding.UTF8.GetBytes(input)).Items);

    [Fact]
    public void ReadsSpreadsheetAndTextPdf()
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            foreach (var (path, body) in new[] { ("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<workbook/>"),
                ("xl/worksheets/sheet1.xml", "<worksheet><sheetData><row><c><v>1</v></c></row></sheetData></worksheet>") })
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                writer.Write(body);
            }
        }
        Assert.Equal(1, FeedParser.Parse(FeedFormat.Spreadsheet, file.ToArray()).Items);

        var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = pdf.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        page.AddText("Fixture", 12, new UglyToad.PdfPig.Core.PdfPoint(20, 20), font);
        Assert.Equal(1, FeedParser.Parse(FeedFormat.Pdf, pdf.Build()).Items);
        Assert.Throws<AcquisitionFailure>(() => FeedParser.Parse(FeedFormat.Pdf, "bad PDF"u8.ToArray()));
    }

    [Fact]
    public async Task ByteBudgetStopsOversizedStream()
    {
        using var input = new MemoryStream(new byte[128]);
        var error = await Assert.ThrowsAsync<AcquisitionFailure>(() => AcquisitionHttp.ReadBounded(input, 127, default));
        Assert.Equal("size-limit", error.Code);
    }

    private sealed class LocalBrowserFact : FactAttribute
    {
        public LocalBrowserFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ACQUISITION_TEST_BROWSER")))
                Skip = "Set ACQUISITION_TEST_BROWSER to an installed Chromium channel.";
        }
    }

    [LocalBrowserFact]
    public async Task OfflineBrowserExecutesInlineFixture()
    {
        var renderer = new OfflineChromium(true, Environment.GetEnvironmentVariable("ACQUISITION_TEST_BROWSER"));
        var html = "<article id='fixture'>initial</article><script>document.getElementById('fixture').textContent='local render';</script>";
        var output = Encoding.UTF8.GetString(await renderer.RenderAsync(Encoding.UTF8.GetBytes(html), default));
        Assert.Contains(">local render</article>", output);
    }
}

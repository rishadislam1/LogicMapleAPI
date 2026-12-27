using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class SegmentEncoder : IVideoEncoder
    {
        public Task<Dictionary<string, byte[]>> Encode(byte[] source, int poster, CancellationToken ct) =>
            Task.FromResult(new Dictionary<string, byte[]> { ["master.m3u8"] = "#EXTM3U"u8.ToArray(), ["360-000.ts"] = new byte[1024 * 1024] });
    }

    private sealed record Latency(string Phase, string Call, int Requests, int Failures, double P50, double P95, double Max);

    // Public search and playback are read while the repository's source files are imported into the same database.
    [PostgreSqlFact]
    public Task SearchAndPlaybackStayAvailableDuringImports() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], h => h.UseTestServer()
            .ConfigureServices(s =>
            {
                s.AddSingleton<IStartupFilter>(new EveryRequestFromNewAddress());
                s.AddSingleton<IMalwareScanner>(new Verdict());
                s.AddSingleton<IVideoEncoder>(new SegmentEncoder());
            }));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        foreach (var context in PrivacyContexts) await ((DbContext)services.GetRequiredService(context)).Database.MigrateAsync();
        await CatalogueStore.SeedAsync(services.GetRequiredService<DirectoryDb>());

        var editor = new Visitor(app);
        await editor.SignIn("editor52@example.test", await Member(app, "editor52@example.test", "editor"));
        var bytes = new byte[524300];
        "ftyp"u8.CopyTo(bytes.AsSpan(4));
        var input = new OwnedVideo("Capacity clip", bytes.Length, null, "en", 1, [new(0, 3, "Caption")], [new(0, "Start")], true);
        var video = (await (await editor.Post("v1/media/video", input)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VideoStatus>())!;
        for (var offset = 0; offset < bytes.Length; offset += 524288)
            (await editor.Post($"v1/media/video/{video.Id}/upload", new VideoChunk(offset, bytes[offset..Math.Min(offset + 524288, bytes.Length)]))).EnsureSuccessStatusCode();
        await using (var job = app.Services.CreateAsyncScope()) Assert.True(await job.ServiceProvider.GetRequiredService<VideoJob>().Run(default));

        var sources = new DirectoryInfo(AppContext.BaseDirectory);
        while (sources != null && !System.IO.Directory.Exists(Path.Combine(sources.FullName, "data", "sources"))) sources = sources.Parent;
        var folder = Path.Combine(Assert.IsType<DirectoryInfo>(sources).FullName, "data", "sources");

        var calls = new (string Name, string Url)[]
        {
            ("search", "/v1/search/?q=university"), ("home search", "/v1/search/home?q=germany"),
            ("segment 1 MiB", $"/v1/media/video/{video.Id}/files/360-000.ts")
        };
        var results = new List<Latency>();
        async Task Measure(string phase, Func<bool> more)
        {
            var samples = calls.Select(_ => new ConcurrentBag<(double Ms, bool Ok)>()).ToArray();
            await Task.WhenAll(Enumerable.Range(0, 12).Select(async worker =>
            {
                using var client = app.GetTestClient();
                for (var i = 0; more() || i < 20; i++)
                {
                    var call = (worker + i) % calls.Length;
                    var clock = Stopwatch.StartNew();
                    using var reply = await client.GetAsync(calls[call].Url);
                    await reply.Content.ReadAsByteArrayAsync();
                    samples[call].Add((clock.Elapsed.TotalMilliseconds, reply.IsSuccessStatusCode));
                }
            }));
            for (var call = 0; call < calls.Length; call++)
            {
                var times = samples[call].Select(x => x.Ms).Order().ToArray();
                results.Add(new(phase, calls[call].Name, times.Length, samples[call].Count(x => !x.Ok),
                    Math.Round(times[times.Length / 2], 1), Math.Round(times[(int)(times.Length * .95)], 1), Math.Round(times[^1], 1)));
            }
        }

        await Measure("idle", () => false);
        var imported = 0;
        var clock = Stopwatch.StartNew();
        var importing = Task.Run(async () =>
        {
            do
            {
                await using var work = app.Services.CreateAsyncScope();
                var result = await SourceImport.RunAsync(work.ServiceProvider.GetRequiredService<IngestionDb>(), folder, TimeProvider.System, default);
                imported += result.Documents;
            } while (clock.Elapsed < TimeSpan.FromSeconds(20));
        });
        await Measure("during import", () => !importing.IsCompleted);
        await importing;
        Assert.True(imported > 0);

        var output = Environment.GetEnvironmentVariable("CAPACITY_OUTPUT");
        if (!string.IsNullOrEmpty(output))
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { imported, seconds = clock.Elapsed.TotalSeconds, results }, new JsonSerializerOptions { WriteIndented = true }));
        Assert.All(results, x => Assert.Equal(0, x.Failures));
        // A regression ceiling, not a service level: it is wide enough for a loaded CI runner.
        Assert.All(results, x => Assert.True(x.P95 < 5000, $"{x.Phase} {x.Call} p95 {x.P95} ms"));
    });
}

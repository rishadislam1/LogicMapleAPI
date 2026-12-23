using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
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
    private sealed class RetryEncoder(VideoEncoder real, bool useCodec) : IVideoEncoder
    {
        private int attempts;
        public Task<Dictionary<string, byte[]>> Encode(byte[] source, int poster, CancellationToken ct)
        {
            if (attempts++ == 0) throw new IOException("fixture failure");
            return useCodec ? real.Encode(source, poster, ct) : Task.FromResult(new Dictionary<string, byte[]>
            {
                ["master.m3u8"] = "#EXTM3U"u8.ToArray(),
                ["360-000.ts"] = [1, 2]
            });
        }
    }

    [PostgreSqlFact]
    public Task VideoPipelineAndRevocation() => WithDatabaseAsync(async (_, connection) =>
    {
        var clip = Environment.GetEnvironmentVariable("VIDEO_TEST_CLIP");
        var bytes = clip == null ? new byte[524300] : await File.ReadAllBytesAsync(clip);
        if (clip == null) "ftyp"u8.CopyTo(bytes.AsSpan(4));
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], h =>
            h.UseTestServer().ConfigureServices(s =>
            {
                s.AddSingleton<IMalwareScanner>(new Verdict());
                s.AddSingleton<VideoEncoder>();
                s.AddSingleton<IVideoEncoder>(sp => new RetryEncoder(sp.GetRequiredService<VideoEncoder>(), clip != null));
            }));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<AccountsDb>();
        var media = scope.ServiceProvider.GetRequiredService<MediaDb>();
        await accounts.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Commerce.Infrastructure.CommerceDb>().Database.MigrateAsync();
        await media.Database.MigrateAsync();
        Assert.False(media.Database.HasPendingModelChanges());
        var manager = new Visitor(app);
        var viewer = new Visitor(app);
        var guest = new Visitor(app);
        await manager.SignIn("manage31@example.test", await Member(app, "manage31@example.test", "product-manager"));
        await viewer.SignIn("watch31@example.test", await Member(app, "watch31@example.test"));
        var product = Guid.NewGuid();
        accounts.Grants.Add(new(manager.Id, ScopeKind.Product, product, "product-manager"));
        await accounts.SaveChangesAsync();
        var input = new OwnedVideo("Demo", bytes.Length, product, "en", 1, [new(0, 3, "Test caption")], [new(0, "Start")], true);
        const string root = "v1/media/video";
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Post(root, input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.Post(root, input with { RightsConfirmed = false })).StatusCode);
        Assert.Throws<ArgumentException>(() => (input with { Captions = [new(5, 1, "bad")] }).Validate());
        var status = (await (await manager.Post(root, input)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VideoStatus>())!;
        var path = root + "/" + status.Id;
        var upload = path + "/upload";
        Assert.False((await viewer.Get(upload)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.Post(upload, new VideoChunk(1, [1]))).StatusCode);
        while (status.Offset < bytes.Length)
        {
            var end = Math.Min(bytes.Length, status.Offset + 524288);
            (await manager.Post(upload, new VideoChunk(status.Offset, bytes[status.Offset..end]))).EnsureSuccessStatusCode();
            status = (await (await manager.Get(upload)).Content.ReadFromJsonAsync<VideoStatus>())!;
            Assert.Equal(end, status.Offset);
        }
        async Task Run()
        {
            await using var job = app.Services.CreateAsyncScope();
            Assert.True(await job.ServiceProvider.GetRequiredService<VideoJob>().Run(default));
        }
        await Run();
        Assert.Equal("failed", (await (await manager.Get(upload)).Content.ReadFromJsonAsync<VideoStatus>())!.State);
        (await manager.Post(path + "/retry", new { })).EnsureSuccessStatusCode();
        await Run();
        Assert.Equal("ready", (await (await manager.Get(upload)).Content.ReadFromJsonAsync<VideoStatus>())!.State);
        var videoStore = scope.ServiceProvider.GetRequiredService<VideoStore>();
        await Assert.ThrowsAsync<ArgumentException>(() => videoStore.RequirePublicStreams([status.Id], default));
        var file = path + "/files/";
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.Get(file + "master.m3u8")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Get(file + "360-000.ts")).StatusCode);
        var grant = new Entitlement(viewer.Id, product, Library.Paid, DateTimeOffset.UtcNow.AddDays(1));
        media.Entitlements.Add(grant);
        await media.SaveChangesAsync();
        Assert.Contains("WEBVTT", await (await viewer.Get(file + "captions.vtt")).Content.ReadAsStringAsync());
        Assert.True((await viewer.Get(file + "360-000.ts")).Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Get(file + "raw-000000000")).StatusCode);
        var progress = path + "/progress";
        var watch = new WatchState(0, 2, [new(1, "Private")]);
        (await viewer.Post(progress, watch)).EnsureSuccessStatusCode();
        Assert.Equal(2, (await (await viewer.Get(progress)).Content.ReadFromJsonAsync<WatchState>())!.Seconds);
        Assert.Equal(HttpStatusCode.Conflict, (await viewer.Post(progress, watch)).StatusCode);
        media.Entitlements.Remove(grant);
        await media.SaveChangesAsync();
        foreach (var name in new[] { "master.m3u8", "360.m3u8", "360-000.ts", "captions.vtt", "poster.jpg" })
            Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Get(file + name)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Get(progress)).StatusCode);

        var editor = new Visitor(app);
        await editor.SignIn("editor31@example.test", await Member(app, "editor31@example.test", "editor"));
        var created = await editor.Post(root, input with { Product = null });
        var free = (await created.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VideoStatus>())!;
        await Assert.ThrowsAsync<ArgumentException>(() => videoStore.RequirePublicStreams([free.Id], default));
        for (var offset = 0; offset < bytes.Length; offset += 524288)
        {
            var chunk = new VideoChunk(offset, bytes[offset..Math.Min(offset + 524288, bytes.Length)]);
            (await editor.Post($"{root}/{free.Id}/upload", chunk)).EnsureSuccessStatusCode();
        }
        await Run();
        await videoStore.RequirePublicStreams([free.Id], default);
        (await guest.Get($"{root}/{free.Id}/files/master.m3u8")).EnsureSuccessStatusCode();
        (await guest.Get($"{root}/{free.Id}/files/360-000.ts")).EnsureSuccessStatusCode();
    });
}

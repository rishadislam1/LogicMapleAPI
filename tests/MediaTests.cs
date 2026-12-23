using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class Verdict : IMalwareScanner
    {
        public bool? Clean = true;
        public Task<bool> CleanAsync(byte[] content, CancellationToken ct) =>
            Task.FromResult(Clean ?? throw new IOException());
    }

    private sealed class MediaClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void MediaTypeLimits()
    {
        Assert.False(Library.Matches("x.png", "image/png", new byte[Library.Limit + 1], "document"));
        Assert.False(Library.Matches("x.svg", "image/svg+xml", "<svg></svg>  "u8, "public"));
        Assert.False(Library.Matches("../file.pdf", "application/pdf", "%PDF-1.4\n%%EOF"u8, "document"));
        Assert.False(Library.Matches("file.pdf", "application/pdf", "%PDF-1.4\n%%EOF"u8, "release"));
        Assert.True(Library.Matches("bundle.zip", "application/zip", "PK\u0003\u0004abcdefgh"u8, "release"));
    }

    [PostgreSqlFact]
    public Task MediaBoundaries() => WithDatabaseAsync(async (_, connection) =>
    {
        var scan = new Verdict();
        var clock = new MediaClock();
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], h =>
            h.UseTestServer().ConfigureServices(s =>
            {
                s.AddSingleton<IMalwareScanner>(scan);
                s.AddSingleton<TimeProvider>(clock);
            }));
        await app.StartAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var accounts = services.GetRequiredService<AccountsDb>();
        var db = services.GetRequiredService<MediaDb>();
        await accounts.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LogicMaple.Modules.Commerce.Infrastructure.CommerceDb>().Database.MigrateAsync();
        await db.Database.MigrateAsync();
        var manager = services.GetRequiredService<UserManager<Member>>();
        var password = Guid.NewGuid() + "Ab1!";
        var member = new Member { Email = "media@example.test", UserName = "media@example.test", EmailConfirmed = true };
        Assert.True((await manager.CreateAsync(member, password)).Succeeded);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://localhost/v1/");
        async Task Refresh(string session)
        {
            client.DefaultRequestHeaders.Remove("Cookie");
            if (session != "") client.DefaultRequestHeaders.Add("Cookie", session);
            var csrf = await client.GetAsync("auth/csrf");
            client.DefaultRequestHeaders.Remove("Cookie");
            client.DefaultRequestHeaders.Add("Cookie", csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0] + "; " + session);
            client.DefaultRequestHeaders.Remove("X-CSRF");
            client.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);
        }
        await Refresh("");
        var login = await client.PostAsJsonAsync("auth/login", new Login(member.Email, password, null));
        await Refresh(login.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        using var bitmap = new SKBitmap(480, 240);
        bitmap.Erase(SKColors.Blue);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = png.ToArray();
        var project = Guid.NewGuid();
        var metadata = new Details("portfolio", "maple", "Blue", "Test", null);
        async Task<HttpStatusCode> Upload(byte[] data, string kind = "document")
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(data);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "file", "image.png");
            form.Add(new StringContent(kind), "kind");
            if (kind == "client") form.Add(new StringContent(project.ToString()), "scope");
            form.Add(new StringContent(JsonSerializer.Serialize(metadata)), "metadata");
            return (await client.PostAsync("media/upload", form)).StatusCode;
        }
        async Task<string> Token(Guid id, string variant) =>
            (await client.GetFromJsonAsync<SignedLink>($"media/{id}/link?variant={variant}"))!.Url.Split('#')[1];
        async Task<HttpResponseMessage> Fetch(string token, bool anonymous = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://localhost/v1/media/content");
            request.Headers.Add("X-Media-Link", token);
            if (!anonymous) return await client.SendAsync(request);
            using var guest = app.GetTestClient();
            return await guest.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.BadRequest, await Upload(new byte[20]));
        Assert.Equal(HttpStatusCode.Forbidden, await Upload(bytes, "public"));
        Assert.Equal(HttpStatusCode.Forbidden, await Upload(bytes, "client"));
        Assert.Equal(HttpStatusCode.Created, await Upload(bytes));
        var page = await client.GetFromJsonAsync<AssetPage>("media?kind=document&page=0&query=maple");
        var id = Assert.Single(page!.Items).Id;
        var original = await Token(id, "original");
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch(original, true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch("broken")).StatusCode);
        var library = services.GetRequiredService<AssetLibrary>();
        var strangerId = Guid.NewGuid();
        var stranger = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, strangerId.ToString())], "Test"));
        Assert.Null(await library.Download(stranger, original, default));
        Assert.Null(await library.Link(stranger, id, "original", default));
        Assert.Equal(404, await library.Modify(stranger, id, "delete", null, default));
        Assert.Null(await library.Search(stranger, "public", null, "", 0, default));
        var product = Guid.NewGuid();
        db.Entitlements.Add(new(strangerId, product, "paid", clock.Now.AddMinutes(1)));
        await db.SaveChangesAsync();
        Assert.True(await library.Allows(stranger, "paid", product, null, false, default));
        Assert.False(await library.Allows(stranger, "paid", product, null, true, default));
        Assert.False(await library.Allows(stranger, "release", product, null, false, default));
        Assert.False(await library.Allows(stranger, "paid", Guid.NewGuid(), null, false, default));
        var download = await Fetch(original);
        Assert.True(download.Headers.CacheControl!.NoStore && download.Headers.CacheControl.Private);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync());
        var thumb = await Fetch(await Token(id, "thumb"));
        Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType!.MediaType);
        using var decoded = SKBitmap.Decode(await thumb.Content.ReadAsByteArrayAsync());
        Assert.Equal(240, decoded.Width);
        clock.Now = clock.Now.AddMinutes(3);
        Assert.False(await library.Allows(stranger, "paid", product, null, false, default));
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch(original)).StatusCode);
        var resource = Guid.NewGuid();
        await db.AttachAsync(id, resource, default);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync("media/" + id)).StatusCode);
        await db.DetachAsync(id, resource, default);
        var link = await Token(id, "preview");
        (await client.PutAsJsonAsync("media/" + id, metadata with { Expires = clock.Now.AddSeconds(10) })).EnsureSuccessStatusCode();
        clock.Now = clock.Now.AddSeconds(12);
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch(link)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("media/" + id)).StatusCode);
        Assert.Empty(await db.Objects.ToListAsync());
        var roles = services.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        Assert.True((await roles.CreateAsync(new("client"))).Succeeded);
        await accounts.Entry(member).ReloadAsync();
        Assert.True((await manager.AddToRoleAsync(member, "client")).Succeeded);
        accounts.Grants.Add(new(member.Id, ScopeKind.Project, project, "client"));
        await accounts.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Created, await Upload(bytes, "client"));
        var clientLink = await Token((await db.Assets.SingleAsync()).Id, "original");
        await accounts.Grants.ExecuteDeleteAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Fetch(clientLink)).StatusCode);
        scan.Clean = false;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Upload(bytes));
        var rejected = await db.Assets.SingleAsync(a => a.State == "rejected");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"media/{rejected.Id}/link?variant=original")).StatusCode);
        scan.Clean = null;
        Assert.Equal(HttpStatusCode.Accepted, await Upload(bytes));
        var pending = await db.Assets.SingleAsync(a => a.State == "quarantine");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"media/{pending.Id}/link?variant=preview")).StatusCode);
        scan.Clean = true;
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"media/{pending.Id}/scan", null)).StatusCode);
        await db.AttachAsync(pending.Id, resource, default);
        await db.DetachAsync(pending.Id, resource, default);
        clock.Now = clock.Now.AddDays(8);
        Assert.Equal(2, await library.Cleanup(default));
        Assert.Equal("client", (await db.Assets.SingleAsync()).Kind);
    });
}

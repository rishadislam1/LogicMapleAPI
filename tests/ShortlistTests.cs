using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [Fact]
    public void ShortlistRejectsInjectedRoutesAndOrphanCollections()
    {
        Assert.Throws<InvalidProgramme>(() => ShortlistRules.Validate([new("countries", "../")], 1, 2));
        Assert.Throws<InvalidProgramme>(() => ShortlistRules.Validate(new([], [], [new("Other", "//example.test")])));
        Assert.Throws<InvalidProgramme>(() => ShortlistRules.Validate(new([], [new("Unknown", [new("countries", "FR")])], [])));
        Assert.Throws<InvalidProgramme>(() => ShortlistRules.Validate(new([], [new("A", []), new("a", [])], [])));
    }

    [Fact]
    public Task ShortlistDeviceMergeAndPrivateLinks() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        const string path = "v1/admissions/saved";
        const string links = path + "/links";
        const string read = "v1/admissions/comparisons/read";
        using var guest = app.GetTestClient();
        guest.BaseAddress = new("https://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
        var csrf = await guest.GetAsync("v1/auth/csrf");
        guest.DefaultRequestHeaders.Add("Cookie", csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        guest.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);
        var phone = new Visitor(app);
        var laptop = new Visitor(app);
        var other = new Visitor(app);
        await Member(app, "lists@example.test");
        await Member(app, "other-list@example.test");
        await phone.SignIn("lists@example.test");
        await laptop.SignIn("lists@example.test");
        await other.SignIn("other-list@example.test");
        var fr = new SavedTarget("countries", "FR");
        var de = new SavedTarget("countries", "DE");
        var personal = new Shortlist([new(fr, "secret note")], [new("Private plans", [fr])], [new("secret search", "/search?q=art")]);
        var original = new ShortlistState(personal, null);
        (await phone.Put(path, original)).EnsureSuccessStatusCode();
        for (var n = 0; n < 2; n++)
            (await laptop.Post(path + "/merge", new MergeChoices([fr, de]))).EnsureSuccessStatusCode();
        var saved = (await (await phone.Get(path)).Content.ReadFromJsonAsync<ShortlistState>())!;
        Assert.Equal(2, saved.List.Choices.Length);
        Assert.Equal("secret note", saved.List.Choices[0].Note);
        Assert.Equal("Private plans", saved.List.Folders.Single().Name);
        Assert.Equal("/search?q=art", saved.List.Searches.Single().Url);
        Assert.Equal(HttpStatusCode.Conflict, (await phone.Put(path, original)).StatusCode);
        Assert.Empty((await (await other.Get(path)).Content.ReadFromJsonAsync<ShortlistState>())!.List.Choices);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Post(links, new ShareSelection([fr, de], 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await phone.Post(links, new ShareSelection([fr, fr], 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await phone.Post(links, new ShareSelection([fr, de], 0))).StatusCode);
        async Task<Guid> Share() =>
            (await (await laptop.Post(links, new ShareSelection([fr, de], 1))).Content.ReadFromJsonAsync<ComparisonLink>())!.Token;
        var token = await Share();
        var opened = await guest.PostAsJsonAsync(read, new ReadComparison(token));
        opened.EnsureSuccessStatusCode();
        var json = await opened.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("Private plans", json);
        Assert.DoesNotContain("note", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(phone.Id.ToString(), json);
        Assert.Equal(2, (await opened.Content.ReadFromJsonAsync<PublicComparison>())!.Targets.Length);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Delete(links + "/" + token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await phone.Delete(links + "/" + token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(read, new ReadComparison(token))).StatusCode);
        var expired = await Share();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE admissions.comparison_links SET \"Expires\" = now() - interval '1 minute' WHERE \"Token\" = {expired}");
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(read, new ReadComparison(expired))).StatusCode);
        await db.GetService<IMigrator>().MigrateAsync("20261221070200_GradeTools");
    });
}

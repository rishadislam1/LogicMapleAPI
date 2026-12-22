using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task ReadingLibrarySync() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PublishingDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var first = new Visitor(app);
        var second = new Visitor(app);
        var other = new Visitor(app);
        const string url = "v1/me/reading";
        const string page = "27000000-0000-4000-8000-000000000010";
        Assert.False((await first.Get(url)).IsSuccessStatusCode);
        const string email = "reader29@example.test";
        await Member(app, email);
        await first.SignIn(email);
        await second.SignIn(email);
        await other.SignIn("other29@example.test", await Member(app, "other29@example.test"));
        async Task<ReadingState> Read(Visitor v) =>
            (await (await v.Get(url)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ReadingState>())!;
        var item = new ReadingItem("/tutorials/27000000-0000-4000-8000-000000000000/" + page, "Row", 47, "Data",
            [new(Guid.NewGuid(), "session", "reading ", " log", "blue", "Check this")]);
        var save = new ReadingChange(first.Id, 0, "save", item, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.Post(url, save)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.Post(url, save with { Item = item with { Path = "//bad" } })).StatusCode);
        var response = await first.Post(url, save);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl!.NoStore);
        var resume = Assert.Single((await Read(second)).Library.History).Item;
        Assert.Equal(47, resume.Percent);
        Assert.Equal(item.Path, resume.Path);
        Assert.Equal("Check this", Assert.Single(resume.Marks).Note);
        Assert.Empty((await Read(other)).Library.History);
        Assert.Equal(HttpStatusCode.Conflict, (await second.Post(url, save)).StatusCode);
        (await second.Post(url, save with { Action = "goal", Expected = 1, Goal = 4 })).EnsureSuccessStatusCode();
        Assert.Equal(4, (await Read(first)).Library.Goal);
        (await first.Post(url, save with { Action = "delete", Expected = 2 })).EnsureSuccessStatusCode();
        Assert.Empty((await Read(second)).Library.History);
        Assert.Equal(HttpStatusCode.Conflict, (await first.Post(url, save)).StatusCode);
        (await first.Post(url, save with { Action = "clear", Expected = 3 })).EnsureSuccessStatusCode();
        Assert.Equal(0, (await Read(second)).Library.Goal);
        Assert.Contains("Choose a unit", await (await first.Get(url + "/offline/" + page)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await first.Get(url + "/offline/" + Guid.NewGuid())).StatusCode);
    });
}

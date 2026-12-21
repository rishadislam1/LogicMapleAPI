using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    static readonly CalendarRound Leap = new("Science", "DE", 2028, "Round one", "estimated", null,
        new(2028, 2, 29), null, null, "Europe/Berlin", "February", new("https://example.test/"),
        new(2026, 1, 1), null, null, "Submit the form");

    [Fact]
    public void CalendarPrecision()
    {
        DateOnly today = new(2027, 1, 1);
        Assert.Null(Leap.Validate(today));
        Assert.Throws<ArgumentException>(() => (Leap with { Cycle = 2029, Status = "confirmed" }).Validate(today));
        Assert.Throws<ArgumentException>(() => (Leap with { Excerpt = "restricted" }).Validate(today));
        var gap = Leap with { Closes = new(2028, 3, 26), Hour = new(2, 30) };
        Assert.Throws<ArgumentException>(() => gap.Validate(today));
        var fold = gap with { Closes = new(2028, 10, 29) };
        Assert.Throws<ArgumentException>(() => fold.Validate(today));
        Assert.Equal(1, (fold with { OffsetMinutes = 60 }).Validate(today)!.Value.Hour);
        Assert.Equal(0, (fold with { OffsetMinutes = 120 }).Validate(today)!.Value.Hour);
    }

    [PostgreSqlFact]
    public Task CalendarSubscriptions() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var reader = new Visitor(app);
        await Member(app, "watch@example.test");
        await reader.SignIn("watch@example.test");
        var staff = new Visitor(app);
        await staff.SignIn("dates@example.test", await Member(app, "dates@example.test", "reviewer"));
        const string path = "v1/admissions/deadlines";
        const string admin = "v1/admissions/admin/deadlines";
        var create = new CalendarWrite(null, 0, Leap);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Post(admin, create)).StatusCode);
        var first = (await staff.Post(admin, create)).EnsureSuccessStatusCode();
        var id = await first.Content.ReadFromJsonAsync<Guid>();
        (await staff.Post(admin, create with { Details = Leap with { Round = "Other" } })).EnsureSuccessStatusCode();
        var all = await (await reader.Get(path + "/export.ics?country=DE")).Content.ReadAsStringAsync();
        Assert.Equal(2, all.Split("DTSTART;VALUE=DATE:20280229").Length - 1);
        Assert.Contains("STATUS:TENTATIVE", all);
        Assert.Contains("TRIGGER:-P7D", all);
        Assert.Contains("TRIGGER:-P1D", all);
        (await reader.Post($"{path}/{id}/track?sequence=1", new { })).EnsureSuccessStatusCode();
        var subscription = await reader.Post(path + "/subscription?revoke=false", new { });
        var url = path + "/private.ics?token=" + (await subscription.Content.ReadFromJsonAsync<Subscription>())!.Token;
        var update = new CalendarWrite(id, 1, Leap with { Closes = new(2028, 4, 1), Status = "confirmed", Hour = new(12, 0) });
        (await staff.Post(admin, update)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await staff.Post(admin, update)).StatusCode);
        var feed = await (await staff.Get(url)).Content.ReadAsStringAsync();
        Assert.Contains($"UID:{id}@logicmaple\r\nSEQUENCE:2", feed);
        Assert.Contains("DTSTART:20280401T100000Z", feed);
        Assert.DoesNotContain("Other", feed);
        var list = await (await reader.Get(path)).Content.ReadFromJsonAsync<CalendarList>();
        Assert.Single(list!.Items, x => x.Changed);
        (await staff.Post(admin, update with { Sequence = 2, Details = update.Details with { Status = "cancelled" } })).EnsureSuccessStatusCode();
        var cancelled = await (await staff.Get(url)).Content.ReadAsStringAsync();
        Assert.Contains("STATUS:CANCELLED", cancelled);
        Assert.DoesNotContain("VALARM", cancelled);
        (await reader.Post(path + "/subscription?revoke=true", new { })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await staff.Get(url)).StatusCode);
    });
}

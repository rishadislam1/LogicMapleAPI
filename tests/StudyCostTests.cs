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
    private static readonly BudgetInput Plan = new(18, "EUR", "BDT",
        [new("tuition", 1000, "year"), new("fees", 20, "semester"), new("rent", 100, "month"),
        new("deposit", 300, "once"), new("scholarship", 100, "year"), new("proof", 9000, "once")]);
    private static FxQuote Quote(DateTimeOffset now) => new("EUR", "BDT", 125m, now,
        new("https://rates.example.test/"), "fixture only");

    [Fact]
    public void StudyCostArithmetic()
    {
        var now = DateTimeOffset.UtcNow;
        var quote = Quote(now);
        var result = StudyCosts.Calculate(Plan, quote, now);
        Assert.Equal(new BudgetPeriod(2240, 100, 2140, 300, 2440, 9000), result.FirstYear);
        Assert.Equal(new BudgetPeriod(3860, 200, 3660, 300, 3960, 9000), result.Degree);
        Assert.Equal(495000, result.ConvertedDegree!.CashNeeded);
        var inverse = Plan with { Currency = "BDT", Target = "EUR", Lines = [new("food", 1250, "once")] };
        Assert.Equal(10, StudyCosts.Calculate(inverse, quote, now).ConvertedFirst!.Net);
        Assert.Null(StudyCosts.Calculate(Plan, null, now).ConvertedDegree);
        Assert.Equal("missing", StudyCosts.Calculate(Plan, null, now).FxStatus);
        var stale = StudyCosts.Calculate(Plan, quote, now.AddHours(73));
        Assert.Equal("stale", stale.FxStatus);
        Assert.Null(stale.ConvertedFirst);
        Assert.Throws<ArgumentException>(() => StudyCosts.Calculate(Plan, quote with { Rate = 0 }, now));
        Assert.Throws<ArgumentException>(() => StudyCosts.Calculate(Plan with { Lines = [new("proof", 1, "month")] }, null, now));
    }

    [PostgreSqlFact]
    public Task StudyCostPublishing() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        var staff = new Visitor(app);
        await staff.SignIn("costs@example.test", await Member(app, "costs@example.test", "reviewer"));
        var reader = new Visitor(app);
        await Member(app, "student24@example.test");
        await reader.SignIn("student24@example.test");
        const string root = "v1/admissions/";
        const string guides = root + "admin/guides";
        const string rates = root + "admin/rates";
        var batch = new RateImport([Quote(DateTimeOffset.UtcNow.AddMinutes(-1))], true);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Post(rates, batch)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.Post(rates, batch with { Permitted = false })).StatusCode);
        (await staff.Post(rates, batch)).EnsureSuccessStatusCode();
        var estimate = await (await reader.Post(root + "budget", Plan)).Content.ReadFromJsonAsync<StudyBudget>();
        Assert.Equal(495000, estimate!.ConvertedDegree!.CashNeeded);
        var url = new Uri("https://guide.example.test/");
        var guide = new GuideRevision(new("DE", "en", 2020, "Graduate", "Costs", "Documents", "Routes", "Housing",
            "Work", "After", "Family", url, url, new(2020, 1, 1), new(2020, 5, 1), [new("BD", "Check", url)]), 0, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Post(guides, guide)).StatusCode);
        (await staff.Post(guides, guide)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await staff.Post(guides, guide)).StatusCode);
        async Task<GuidePage[]> Read() => (await (await reader.Get(root + "guides?country=DE")).Content.ReadFromJsonAsync<GuidePage[]>())!;
        var page = Assert.Single(await Read());
        Assert.True(page.Outdated);
        Assert.Equal("BD", Assert.Single(page.Entry.Guide.Exceptions).Nationality);
        (await staff.Post(guides, guide with { Archived = true, Revision = 1 })).EnsureSuccessStatusCode();
        Assert.Empty(await Read());
        (await staff.Post(guides, guide with { Revision = 2 })).EnsureSuccessStatusCode();
        Assert.Single(await Read());
    });
}

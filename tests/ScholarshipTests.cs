using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private static readonly AwardDetails SampleAward = new("Science grant", 2027,
        new("Test foundation", "https://provider.example.test/", "Research grants"), "partial",
        [new("tuition", "Half", null, null, "year"), new("stipend", "Living costs", 500, "EUR", "month"),
         new("travel", "One ticket", null, null, "once"), new("accommodation", "Room", null, null, "term")],
        12, new(["BD", "FR"], 18, 30, 3, "CGPA 4", 12, "Science graduates", true),
        new(null, new(2027, 4, 1), "confirmed", "Europe/Paris", "April call"), [],
        "https://provider.example.test/apply", new(new("https://provider.example.test/terms"), new(2025, 1, 1)));

    [Fact]
    public void ScholarshipConditionsAndDatePrecision()
    {
        var now = new DateTimeOffset(2027, 4, 1, 10, 0, 0, TimeSpan.Zero);
        var a = SampleAward;
        AwardValidation.Check(a);
        var answers = new FundingAnswers("BD", 30, 3, "CGPA 4", 12);
        FundingDecision Decide(FundingAnswers x) => FundingRules.Match(a, x, now);
        Assert.Equal("eligible", Decide(answers).Status);
        Assert.Equal("ineligible", Decide(answers with { Citizenship = "DE" }).Status);
        Assert.Contains("age", Decide(answers with { Age = null }).Review);
        Assert.Contains("age", Decide(answers with { Age = 31 }).Failed);
        Assert.Contains("grade", Decide(answers with { GradeScale = "CGPA 5" }).Review);
        Assert.Contains("grade", Decide(answers with { Grade = 2.99m }).Failed);
        Assert.Contains("work", Decide(answers with { WorkMonths = 11 }).Failed);
        Assert.Contains("closed", FundingRules.Match(a, answers, now.AddHours(13)).Failed);
        var estimate = a with { Call = a.Call with { Certainty = "estimated" } };
        Assert.Equal("review", FundingRules.Match(estimate, answers, now.AddDays(2)).Status);
        Assert.Throws<InvalidProgramme>(() => AwardValidation.Check(a with { Benefits = [] }));
        Assert.Throws<InvalidProgramme>(() => AwardValidation.Check(a with { ApplicationUrl = "http://example.test/" }));
        Assert.Throws<InvalidProgramme>(() => AwardValidation.Check(a with { Call = a.Call with { Deadline = null } }));
    }

    [Theory]
    [InlineData("erasmus-mundus", "FR", "joint_master,project_id,scholarship,consortium")]
    [InlineData("stipendium-hungaricum", "HU", "study_programme,programme_id,award,host")]
    [InlineData("romania-mfa", "RO", "programme,programme_id,scholarship,university")]
    public async Task ScholarshipFeedMapsForReview(string scheme, string country, string headers)
    {
        var feed = new ScholarshipFeed(scheme, country, Guid.NewGuid(), 1, "https://feed.example.test/data", 2027, "csv", "en-GB");
        var profile = feed.Profile();
        Assert.True(ScheduledRefresh.Valid(profile));
        Assert.Equal(24, profile.IntervalHours);
        Assert.Equal("scholarships", profile.Connector.Category);
        Assert.Throws<ArgumentException>(() => (feed with { RightsRevision = 0 }).Profile());
        using var client = new HttpClient();
        var parser = new SnapshotExtractor(new TesseractText(null, "eng"), new LocalSchemaExtraction(client, null));
        var bytes = Encoding.UTF8.GetBytes(headers + ",coverage,eligibility,deadline_wording,application_url\n" +
            "Science,P01,Science grant,Foundation,Half tuition,Graduates,Expected May,https://feed.example.test/apply");
        var result = Assert.Single(await parser.ExtractAsync(profile.Connector.Extraction(Guid.NewGuid(), 0),
            FeedFormat.Csv, bytes, SnapshotExtractor.Hash(bytes), default));
        Assert.Equal("Science grant", result.Fields.Single(f => f.Field == "title").Value);
        Assert.Equal("Expected May", result.Fields.Single(f => f.Field == "deadline-wording").Value);
        Assert.All(result.Fields, f => Assert.Equal(SnapshotExtractor.Hash(bytes), f.Evidence.Digest));
    }

    [Fact]
    public Task ScholarshipReviewAndPublicAccess() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await app.StartAsync();
        const string path = "v1/admissions/scholarships";
        const string admin = "v1/admissions/admin/scholarships";
        var reader = new Visitor(app);
        await Member(app, "scholar@example.test");
        await reader.SignIn("scholar@example.test");
        var staff = new Visitor(app);
        await staff.SignIn("funding@example.test", await Member(app, "funding@example.test", "reviewer"));
        var draft = new AwardWrite(null, 0, "draft", SampleAward);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.Post(admin, draft)).StatusCode);
        var invalid = draft with { Details = SampleAward with { Programmes = [Guid.NewGuid()] } };
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.Post(admin, invalid)).StatusCode);
        async Task<AwardView> Write(AwardWrite input)
        {
            var response = await staff.Post(admin, input);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<AwardView>())!;
        }
        var item = await Write(draft);
        using var guest = app.GetTestClient();
        guest.BaseAddress = new("https://localhost");
        var url = path + "/" + item.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
        var publish = draft with { Id = item.Id, Revision = 1, Action = "publish" };
        await Write(publish);
        Assert.Equal(HttpStatusCode.Conflict, (await staff.Post(admin, publish)).StatusCode);
        var live = (await guest.GetFromJsonAsync<AwardView>(url))!;
        Assert.Equal("partial", live.Details.Funding);
        Assert.Equal(4, live.Details.Benefits.Length);
        Assert.Equal(1, (await guest.GetFromJsonAsync<AwardPage>(path + "?q=Science"))!.Total);
        var answers = new FundingRequest(new("BD", null, 3, "CGPA 4", 24), null, null, 0);
        var results = (await (await reader.Post(path + "/match", answers)).Content.ReadFromJsonAsync<FundingResults>())!;
        Assert.Contains("age", Assert.Single(results.Items).Decision.Review);
        await Write(publish with { Action = "archive", Revision = 2 });
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
        await Write(publish with { Revision = 3 });
        Assert.Equal(4, (await guest.GetFromJsonAsync<AwardView>(url))!.Revision);
        await db.GetService<IMigrator>().MigrateAsync("20261221070300_Shortlists");
    });
}

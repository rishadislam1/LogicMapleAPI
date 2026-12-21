using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LogicMaple.Tests;

public sealed class EligibilityTests
{
    internal static readonly Evidence Official = new(new Uri("https://eligibility.example.test/entry"), new(2025, 2, 1));
    internal static readonly Evidence Bangladesh = new(new Uri("https://eligibility.example.test/bd-equivalency"), new(2025, 2, 2));

    internal static ProgrammeDraft Draft() => new("Evidence science", 2026, DegreeLevel.Master, Modality.OnCampus, 24, "English",
        new(120, "ECTS"), new("061", "Computing"), Official, [], [new("international", "International")], [],
        [new(RuleKind.Grade, "international", null, 3.5m, "CGPA 4.0", "Published 3.50 minimum", Official, null)], [], [],
        [new("grade", "hard", "minimum", 3.2m, null, "CGPA 4.0", new("international", QualificationCountry: "BD"),
            true, "Bangladeshi qualification minimum is 3.20", Bangladesh),
         new("work-months", "preferred", "minimum", 12, null, null, null, false, "One year preferred", Official)]);

    private static ProgrammeView Programme(ProgrammeDraft draft) => new(new(Guid.NewGuid(), draft.Title, draft.AcademicYearStart,
        4, 4, new(Guid.NewGuid(), Guid.NewGuid(), "Science"), null, false), draft, []);

    internal static ApplicantDetails Applicant(decimal? grade = 3.2m) => new("IN", "DE", "BD", DegreeLevel.Master, DegreeLevel.Bachelor,
        "Computing", "CGPA 4.0", grade, WorkMonths: 6, Category: "international");

    [Fact]
    public void BorderlineEvidenceUsesTheQualificationCountryAndPreferredFitSeparately()
    {
        var programme = Programme(Draft());
        var matched = EligibilityRules.Evaluate(programme, Applicant(), null);
        Assert.Equal(("matched", 0, 4, 1), (matched.Status, matched.PreferredMatched, matched.Revision, matched.EngineVersion));
        Assert.Equal(Bangladesh, Assert.Single(matched.Explanations.Single(x => x.Metric == "grade").Sources));
        var other = EligibilityRules.Evaluate(programme, Applicant() with { Citizenship = "BD", QualificationCountry = "IN" }, null);
        Assert.Equal("failed", other.Status);
        Assert.Equal(Official, Assert.Single(other.Explanations.Single(x => x.Metric == "grade").Sources));
        Assert.Equal("matched", EligibilityRules.Evaluate(programme, Applicant(3.5m) with { QualificationCountry = "IN" }, null).Status);
        Assert.Equal("failed", EligibilityRules.Evaluate(programme, Applicant(3.199m), null).Status);
        Assert.Equal("needs-review", EligibilityRules.Evaluate(programme, Applicant(null), null).Status);
        Assert.Equal("scope-unconfirmed", EligibilityRules.Evaluate(programme, Applicant() with { QualificationCountry = null }, null)
            .Explanations.Single(x => x.Metric == "grade").Reason);
        Assert.Equal("different-scale-or-currency", EligibilityRules.Evaluate(programme, Applicant() with { GradeScale = "CGPA 5.0" }, null)
            .Explanations.Single(x => x.Metric == "grade").Reason);
        Assert.Throws<InvalidProgramme>(() => EligibilityRules.Validate(Applicant(4.1m)));
    }

    [Fact]
    public void ContradictionsMissingBandsAndManualExceptionsRequireReview()
    {
        var draft = Draft();
        var conflict = Programme(draft with { Eligibility = [.. draft.Eligibility!, draft.Eligibility![0] with { Amount = 3.4m, Source = Official }] });
        var conflicting = EligibilityRules.Evaluate(conflict, Applicant(3.6m), null);
        Assert.Equal("needs-review", conflicting.Status);
        var grade = conflicting.Explanations.Single(x => x.Metric == "grade");
        Assert.Equal("conflicting-requirements", grade.Reason);
        Assert.Equal(2, grade.Sources.Length);

        var languageRule = new RuleInput(RuleKind.Ielts, "international", null, 6.5m, "IELTS", "Overall 6.5 and writing 6.0", Official,
            new(null, null, 6m, null));
        var withTest = Programme(draft with { Rules = [.. draft.Rules, languageRule] });
        var evidence = Applicant() with { Tests = [new("ielts", "IELTS", 7m)] };
        Assert.Equal("missing-evidence", EligibilityRules.Evaluate(withTest, evidence, null).Explanations.Single(x => x.Metric == "ielts").Reason);
        Assert.Equal("failed", EligibilityRules.Evaluate(withTest, evidence with { Tests = [new("ielts", "IELTS", 7m, new(null, null, 5.5m, null))] }, null).Status);
        var allowed = evidence with { Tests = [new("ielts", "IELTS", 7m, new(null, null, 6m, null))] };
        Assert.Equal("matched", EligibilityRules.Evaluate(withTest, allowed, null).Status);
        var exception = Programme(draft with { Exceptions = [new("international", null, "Individual waiver review", Official)] });
        Assert.Equal("needs-review", EligibilityRules.Evaluate(exception, allowed, null).Status);
        var waiver = Programme(draft with { Rules = [.. draft.Rules, languageRule], Eligibility = [.. draft.Eligibility!,
            new("ielts", "hard", "moi-waiver", null, null, null, new("international", QualificationCountry: "BD"), true,
                "Medium-of-instruction evidence replaces IELTS for this qualification path", Bangladesh)] });
        Assert.Equal("matched", EligibilityRules.Evaluate(waiver, Applicant() with { MoiEvidence = true }, null).Status);
        Assert.Equal("needs-review", EligibilityRules.Evaluate(waiver, Applicant(), null).Status);
    }

    [Fact]
    public void AgeAndFundsUseExplicitRulesAndMatchingCurrency()
    {
        var draft = Draft();
        Assert.False(EligibilityRules.Evaluate(Programme(draft), Applicant(), 22).AgeRelevant);
        var checks = Programme(draft with { Eligibility = [.. draft.Eligibility!,
            new("age", "hard", "minimum", 18, null, null, new("international", QualificationCountry: "BD"), false, "Minimum 18", Bangladesh),
            new("sponsor-funds", "hard", "minimum", 2000, null, "EUR", null, false, "Verifiable sponsor funds in EUR", Official)] });
        var applicant = Applicant() with { SponsorFunds = new(2000, "EUR") };
        Assert.True(EligibilityRules.Evaluate(checks, applicant, null).AgeRelevant);
        Assert.Equal("needs-review", EligibilityRules.Evaluate(checks, applicant, null).Status);
        Assert.Equal("matched", EligibilityRules.Evaluate(checks, applicant, 18).Status);
        Assert.Equal("failed", EligibilityRules.Evaluate(checks, applicant, 17).Status);
        Assert.Equal("needs-review", EligibilityRules.Evaluate(checks, applicant with { SponsorFunds = new(9999, "BDT") }, 18).Status);
        Assert.False(EligibilityRules.Evaluate(checks, applicant with { QualificationCountry = "IN" }, null).AgeRelevant);
    }
}

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task EligibilityDraftProfileAndPublicationAreScoped() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        Guid id;
        await using (var setup = app.Services.CreateAsyncScope())
        {
            var services = setup.ServiceProvider;
            var db = services.GetRequiredService<AdmissionsDb>();
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.MigrateAsync();
            var catalogue = services.GetRequiredService<CatalogueStore>();
            var evidence = new DirectoryEvidence("https://eligibility.example.test", new(2025, 2, 1), "Fixture");
            await catalogue.SaveDestination("FR", new("FR", "France", "FR", new([new("en", "France")], "France",
                "Authority", "Europe", [], [], [], evidence), 0, "verified"), true, null, default);
            var institution = (await catalogue.SaveInstitution(null, new("FR", new([new("en", "Eligibility fixture")], "Public",
                [], [], [], [], evidence), 0, "verified"), true, null, default))!.Id;
            var programmes = services.GetRequiredService<ProgrammeCatalogue>();
            var department = (await programmes.AddDepartment(new(institution, "Science"), default)).Id;
            var draft = EligibilityTests.Draft();
            id = (await programmes.Save(null, new(department, 0, "publish", draft), true, null, default))!.Programme.Id;
            await programmes.Save(id, new(department, 1, "draft", draft with { Eligibility = [], Title = "Private draft title" }), false, null, default);
        }
        await app.StartAsync();
        using var guest = app.GetTestClient();
        guest.BaseAddress = new Uri("https://localhost/");
        const string route = "v1/admissions/eligibility/";
        var applicant = EligibilityTests.Applicant();
        var draftInput = new AssessmentDraft(applicant, id, 2);
        using var csrf = await guest.GetAsync("v1/auth/csrf");
        var antiCookie = csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        guest.DefaultRequestHeaders.Add("Cookie", antiCookie);
        guest.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);
        var save = await guest.PutAsJsonAsync(route + "draft", draftInput);
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var cookie = Assert.Single(save.Headers.GetValues("Set-Cookie"), entry => entry.StartsWith("__Host-lm-assessment="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("citizenship", cookie, StringComparison.OrdinalIgnoreCase);
        var savedCookie = cookie.Split(';')[0];
        using var resumed = app.GetTestClient();
        resumed.DefaultRequestHeaders.Add("Cookie", savedCookie);
        var loaded = (await resumed.GetFromJsonAsync<AssessmentDraftView>(route + "draft"))!.Draft;
        Assert.Equal((id, 2, "BD"), (loaded!.Programme, loaded.Stage, loaded.Applicant.QualificationCountry));
        resumed.DefaultRequestHeaders.Remove("Cookie");
        var middle = savedCookie.Length / 2;
        resumed.DefaultRequestHeaders.Add("Cookie", savedCookie[..middle] + (savedCookie[middle] == 'A' ? 'B' : 'A') + savedCookie[(middle + 1)..]);
        Assert.True((await resumed.GetFromJsonAsync<AssessmentDraftView>(route + "draft"))!.Expired);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(route + "profile")).StatusCode);

        async Task<EligibilityPage> Assess(AssessmentRequest input) =>
            (await (await guest.PostAsJsonAsync(route + "assess", input)).Content.ReadFromJsonAsync<EligibilityPage>())!;
        var published = Assert.Single((await Assess(new(applicant))).Items);
        Assert.Equal((id, 1, "matched", "Evidence science"), (published.Programme, published.Revision, published.Status, published.Title));
        Assert.Empty((await Assess(new(applicant with { TargetLevel = DegreeLevel.Doctorate }))).Items);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.PostAsJsonAsync(route + "assess", new AssessmentRequest(applicant, Age: 17))).StatusCode);

        async Task<HttpClient> Student(string email)
        {
            await Member(app, email);
            var client = app.GetTestClient();
            client.BaseAddress = new Uri("https://localhost/");
            async Task AddCsrf(string auth)
            {
                client.DefaultRequestHeaders.Remove("Cookie");
                client.DefaultRequestHeaders.Remove("X-CSRF");
                if (auth.Length > 0) client.DefaultRequestHeaders.Add("Cookie", auth);
                using var response = await client.GetAsync("v1/auth/csrf");
                var xsrf = response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
                client.DefaultRequestHeaders.Remove("Cookie");
                client.DefaultRequestHeaders.Add("Cookie", auth.Length == 0 ? xsrf : auth + "; " + xsrf);
                client.DefaultRequestHeaders.Add("X-CSRF", (await response.Content.ReadFromJsonAsync<Csrf>())!.Token);
            }
            await AddCsrf("");
            var login = await client.PostAsJsonAsync("v1/auth/login", new Login(email, Secret, null));
            login.EnsureSuccessStatusCode();
            await AddCsrf(login.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("__Host-account=")).Split(';')[0]);
            return client;
        }

        using var first = await Student("eligibility-one@example.test");
        using var second = await Student("eligibility-two@example.test");
        var profile = await first.PutAsJsonAsync(route + "profile", new EligibilityProfileWrite(draftInput));
        profile.EnsureSuccessStatusCode();
        var version = (await profile.Content.ReadFromJsonAsync<EligibilityProfileView>())!.Version;
        Assert.NotNull(version);
        Assert.Equal(id, (await first.GetFromJsonAsync<EligibilityProfileView>(route + "profile"))!.Draft!.Programme);
        Assert.Null((await second.GetFromJsonAsync<EligibilityProfileView>(route + "profile"))!.Draft);
        Assert.Equal(HttpStatusCode.Conflict, (await second.DeleteAsync(route + $"profile?version={version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await first.PutAsJsonAsync(route + "profile", new EligibilityProfileWrite(draftInput))).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<AdmissionsDb>().Set<SavedApplicantProfile>().SingleAsync();
            Assert.DoesNotContain("qualificationCountry", stored.Payload, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync(route + $"profile?version={version}")).StatusCode);
        Assert.Null((await first.GetFromJsonAsync<EligibilityProfileView>(route + "profile"))!.Draft);

        var staffPath = $"v1/admissions/admin/programmes/{id}/";
        Assert.Equal(HttpStatusCode.Forbidden, (await first.PostAsJsonAsync(staffPath + "simulate", new RuleSimulation(applicant, 2))).StatusCode);
        var staff = new Visitor(app);
        await staff.SignIn("eligibility-reviewer@example.test", await Member(app, "eligibility-reviewer@example.test", "reviewer"));
        var simulated = await (await staff.Post(staffPath + "simulate", new RuleSimulation(applicant, 2))).Content.ReadFromJsonAsync<EligibilityMatch>();
        Assert.Equal((2, "failed"), (simulated!.Revision, simulated.Status));
        var history = await (await staff.Get(staffPath + "publications")).Content.ReadFromJsonAsync<EligibilityPublication[]>();
        Assert.Equal(new[] { (2, "draft", false), (1, "publish", true) }, history!.Select(x => (x.Revision, x.Action, x.Current)).ToArray());

        await using var rollback = app.Services.CreateAsyncScope();
        var finalDb = rollback.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await Assert.ThrowsAsync<PostgresException>(() => finalDb.Database.ExecuteSqlRawAsync("UPDATE admissions.revisions SET \"Title\" = 'Tampered'"));
        await finalDb.GetService<IMigrator>().MigrateAsync("20261221070000_PublicSearchIndexes");
        Assert.Equal(1, (await rollback.ServiceProvider.GetRequiredService<ProgrammeCatalogue>().Detail(id, false, null, default))!.Programme.Revision);
    });
}

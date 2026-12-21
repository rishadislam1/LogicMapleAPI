using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Api;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task PublicSearchKeepsPublicationAndApplicantEvidenceScoped() => WithDatabaseAsync(async (_, connection) =>
    {
        await using var app = RealtimeApp(connection);
        await MigrateAll(app);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var sourceUri = new Uri("https://register.example.test/open/item");
        var source = new Evidence(sourceUri, today);
        var directorySource = new DirectoryEvidence(sourceUri.AbsoluteUri, today, "Synthetic search fixture");
        Guid publishedId;
        Guid departmentId;
        var rolling = new DeadlineInput("Rolling, confirmed by institution", true, null, null, null, null);
        DeadlineInput Fixed(int offset) => new("Published local cutoff", false, today.AddDays(offset).ToString("yyyy-MM-dd") + "T17:00",
            "Etc/UTC", 0, CutoffPrecision.Minute);
        IntakeInput Intake(DeadlineInput deadline, bool closed = false) => new(Guid.NewGuid(), "Autumn",
            [new(Guid.NewGuid(), "International call", "international", sourceUri, deadline, closed, source)], null);
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            var admissionsDb = services.GetRequiredService<AdmissionsDb>();
            await admissionsDb.Database.MigrateAsync();
            var ingest = services.GetRequiredService<IngestionDb>();
            await ingest.Database.MigrateAsync();
            var catalogue = services.GetRequiredService<CatalogueStore>();
            await catalogue.SaveDestination("FR", new("FR", "France", "FR",
                new([new("en", "France"), new("bn", "ফ্রান্স")], "France", "Authority", "Europe", [], [],
                    [new("paris", [new("en", "Paris")])], directorySource), 0, "verified"), true, null, default);
            var institution = (await catalogue.SaveInstitution(null, new("FR", new([new("en", "Université Rivière"),
                new("fr", "École Azurée")], "Public", [], [], [new(Guid.NewGuid(), "FR", "paris", [new("en", "Paris campus")])],
                [], directorySource), 0, "verified"), true, null, default))!;
            var programmes = services.GetRequiredService<ProgrammeCatalogue>();
            departmentId = (await programmes.AddDepartment(new(institution.Id, "Computing"), default)).Id;
            var baseline = new ProgrammeDraft("Énergie appliquée", 2026, DegreeLevel.Master, Modality.Hybrid, 24, "French",
                new(120, "ECTS"), new("061", "Computing"), source, [], [new("international", "International"), new("local", "Local")],
                [new("Tuition", 950, "EUR", "Semester", "international", source), new("Lab", 50, "EUR", "Semester", "international", source)],
                [new(RuleKind.MediumOfInstruction, "international", null, null, null, "Source confirms MOI", source, null, true),
                 new(RuleKind.Grade, "international", null, 3.2m, "CGPA 4.0", "Minimum on a 4-point scale", source, null)],
                [], [Intake(Fixed(12))]);
            async Task<ProgrammeView> Save(ProgrammeDraft draft, string action = "publish", Guid? id = null, int revision = 0) =>
                (await programmes.Save(id, new(departmentId, revision, action, draft), true, null, default))!;
            publishedId = (await Save(baseline)).Programme.Id;
            var replacement = Intake(rolling, true);
            await Save(baseline with { Title = "Énergie closed", Rules = [], Fees = [baseline.Fees[0] with { Amount = null }],
                Intakes = [Intake(Fixed(-2)), replacement, Intake(rolling) with { Successor = replacement.Id }] });
            await Save(baseline with { Title = "Énergie rolling", Rules = [baseline.Rules[0] with { MoiAccepted = null }], Intakes = [Intake(rolling)] });
            await Save(baseline with { Title = "Énergie denied", Rules = [baseline.Rules[0] with { MoiAccepted = false }],
                Intakes = [Intake(rolling, true)] });
            await Save(baseline with { Title = "Énergie draft secret" }, "draft");
            await Save(baseline with { Title = "Unpublished preview" }, "draft", publishedId, 1);
            var archived = (await Save(baseline with { Title = "Énergie archive" })).Programme.Id;
            await Save(baseline, "archive", archived, 1);

            var rights = Source.Register(Guid.NewGuid(), "scholarship-test", "Funding fixture", "Fixture publisher", "FR", institution.Id)!;
            var terms = SourceRuleTests.Terms() with { Categories = ["scholarships"], Fields = ["title"] };
            var owner = Guid.NewGuid();
            rights.Revise();
            Assert.True(rights.Approve(1, today.AddDays(20), today));
            ingest.Sources.Add(rights);
            ingest.Revisions.Add(new(rights.Id, 1, terms, owner, DateTimeOffset.UtcNow));
            ingest.Fields.Add(new(Guid.NewGuid(), rights.Id, 1, institution.Id, "scholarships", 2026, "award-1", "title",
                "Bourse Énergie", sourceUri.AbsoluteUri, SourceRuleTests.Hash, "Award heading", today, Guid.NewGuid(),
                DateTimeOffset.UtcNow, publishedId, 1));
            await ingest.SaveChangesAsync();
        }
        await app.StartAsync();
        using var guest = app.GetTestClient();
        async Task<SearchPage> Find(string query) => (await guest.GetFromJsonAsync<SearchPage>("/v1/search?" + query))!;
        SearchResult[] Hits(SearchPage page) => page.Groups.SelectMany(x => x.Items).ToArray();

        var grouped = await Find("q=energie");
        Assert.Contains(grouped.Groups, x => x.Kind == "scholarships" && x.Items[0].Title == "Bourse Énergie");
        Assert.Equal(4, Hits(grouped).Count(x => x.Kind == "programmes"));
        Assert.DoesNotContain(Hits(grouped), x => x.Title.Contains("draft", StringComparison.OrdinalIgnoreCase) || x.Title.Contains("archive", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(grouped.Facets, f => f.Kind == "degree" && f.Value == "1" && f.Count == 4);
        Assert.Contains(Hits(await Find("q=ecole%20azuree")), x => x.Kind == "universities" && x.Title == "Université Rivière");
        Assert.Contains(Hits(await Find("q=energye&kind=programmes")), x => x.Id == publishedId.ToString());
        Assert.Empty(Hits(await Find("q=unpublished%20preview")));
        Assert.Equal(2, Hits(await Find("q=energie&kind=programmes&openNow=true")).Length);
        var confident = Assert.Single(Hits(await Find("q=energie&moi=true&applicant=international&country=FR&city=paris&degree=1&field=061&language=French&publicOnly=true")));
        Assert.Equal((publishedId.ToString(), true), (confident.Id, confident.MoiConfirmed));
        Assert.Empty(Hits(await Find("q=energie&moi=true&applicant=local")));
        Assert.Empty(Hits(await Find("kind=programmes&maxCost=999&currency=EUR&basis=Semester&applicant=international&funding=true")));
        Assert.Equal(publishedId.ToString(), Assert.Single(Hits(await Find("funding=true&maxCost=1000&currency=EUR&basis=Semester&applicant=international"))).Id);
        Assert.Single(Hits(await Find("cgpa=3.4&scale=CGPA%204.0&applicant=international")));
        Assert.Empty(Hits(await Find("cgpa=3.1&scale=CGPA%204.0&applicant=international")));
        Assert.Empty(Hits(await Find("cgpa=4&scale=CGPA%205.0&applicant=international")));
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/v1/search?moi=true")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/v1/search?kind=programmes&after=invalid")).StatusCode);
        var home = (await guest.GetFromJsonAsync<SearchHome>("/v1/search/home?locale=bn"))!;
        Assert.Equal(publishedId.ToString(), Assert.Single(home.ClosingSoon).Id);
        Assert.Equal("ফ্রান্স", Assert.Single(home.CountryGuides).Title);
        Assert.Single(home.Scholarships);
        Assert.Contains((await guest.GetFromJsonAsync<SearchResult[]>("/v1/search/suggest?q=ener&kind=programmes"))!, x => x.Kind == "programmes");

        await using var raw = new NpgsqlConnection(connection);
        await raw.OpenAsync();
        await using (var seed = new NpgsqlCommand("""
            WITH added AS (
              INSERT INTO admissions.programmes ("Id", "DepartmentId", "Head", "Published", "Archived")
              SELECT gen_random_uuid(), @department, 1, 1, false FROM generate_series(1, 4500)
              RETURNING "Id"
            )
            INSERT INTO admissions.revisions ("ProgrammeId", "Number", "Title", "Year", "Payload", "Action", "Written")
            SELECT "Id", 1, 'Seeded biology ' || row_number() OVER (), 2026,
                   '{"draft":{"field":{"name":"Life Sciences","code":"051"},"specializations":[]}}', 'publish', now() FROM added;
            ANALYZE admissions.revisions;
            """, raw))
        {
            seed.Parameters.AddWithValue("department", departmentId);
            await seed.ExecuteNonQueryAsync();
        }
        var plans = new Dictionary<string, string>
        {
            ["ix_public_programme_text"] = "to_tsvector('simple', admissions.programme_terms(\"Title\", \"Payload\")) @@ plainto_tsquery('simple', 'energie')",
            ["ix_public_programme_trigram"] = "admissions.programme_terms(\"Title\", \"Payload\") LIKE '%energie%'",
        };
        foreach (var (index, condition) in plans)
        {
            await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, COSTS OFF) SELECT \"ProgrammeId\" FROM admissions.revisions " +
                "WHERE \"Action\" = 'publish' AND " + condition, raw);
            await using var output = await explain.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await output.ReadAsync()) lines.Add(output.GetString(0));
            Assert.True(lines.Any(line => line.Contains("Bitmap Index Scan on " + index, StringComparison.Ordinal)),
                index + Environment.NewLine + string.Join(Environment.NewLine, lines));
        }
        var first = Assert.Single((await Find("kind=programmes&q=biology&sort=title")).Groups);
        Assert.Equal(20, first.Items.Length);
        Assert.NotNull(first.Next);
        var next = Assert.Single((await Find("kind=programmes&q=biology&sort=title&after=" + first.Next)).Groups);
        Assert.DoesNotContain(next.Items, item => first.Items.Any(before => before.Id == item.Id));
        await using var cleanup = app.Services.CreateAsyncScope();
        var db = cleanup.ServiceProvider.GetRequiredService<AdmissionsDb>();
        await db.GetService<IMigrator>().MigrateAsync("20261220020216_ProgrammeCatalogue");
        Assert.Single(await db.Database.GetAppliedMigrationsAsync());
    });
}

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace LogicMaple.Tests;

public sealed class BaselineTests
{
    internal static readonly BaselineProfile Ror = new("ror", "GB", 2026, "fixture-a");

    internal static Task<BaselineSnapshot> Read(BaselineProfile profile, string content) =>
        BaselineReader.ReadAsync(profile, new MemoryStream(Encoding.UTF8.GetBytes(content)), default);

    internal static async Task<BaselineSnapshot> Fixture(string name, BaselineProfile profile)
    {
        await using var source = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "baseline", name + ".json"));
        return await BaselineReader.ReadAsync(profile, source, default);
    }

    [Fact]
    public async Task BulkReviewDiffSeparatesOrganizationsAndNeverInfersRecognition()
    {
        var first = await Fixture("ror-a", Ror);
        var second = await Fixture("ror-b", Ror with { Release = "fixture-b" });
        Assert.Equal(2, first.Candidates.Length);
        Assert.All(first.Candidates, c => Assert.Equal("education-candidate", c.EvidenceStatus));
        Assert.Equal(1, first.Rejections["non-teaching-type"]);
        Assert.Equal(first.ManifestHash, (await Fixture("ror-a", Ror)).ManifestHash);
        Assert.NotEqual(first.ManifestHash, second.ManifestHash);
        var prior = first.Candidates.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var changes = BaselineReconciliation.Compare(second.Candidates, prior);
        Assert.Equal(new(1, 1, 1, 1), BaselineReconciliation.Count(changes, second.Rejections.Values.Sum()));
        var withdrawn = Assert.Single(changes, c => c.Action == "changed");
        Assert.Equal("withdrawn", withdrawn.After.EvidenceStatus);
        Assert.Equal("education-candidate", withdrawn.Before!.EvidenceStatus);
    }

    [Fact]
    public async Task RorZipSelectsV2AndRejectsConflictingOfficialIds()
    {
        var content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "baseline", "ror-a.json"));
        await using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var old = new StreamWriter(zip.CreateEntry("v1.74-ror-data.json").Open())) old.Write("[]");
            using (var current = new StreamWriter(zip.CreateEntry("v1.74-ror-data_schema_v2.json").Open())) current.Write(content);
        }
        bytes.Position = 0;
        Assert.Equal(2, (await BaselineReader.ReadAsync(Ror, bytes, default)).Candidates.Length);
        var json = System.Text.Json.JsonDocument.Parse(content);
        var row = json.RootElement[0].GetRawText();
        var samples = await Read(Ror, "[" + row + "," + row.Replace("Teaching University", "Namesake University") + "]");
        Assert.Empty(samples.Candidates);
        Assert.Equal(2, samples.Rejections["conflicting-id"]);
    }

    [Fact]
    public async Task ParcoursupUsesCampaignAndUaiOfferPairAndRefusesForeignAndWrongCycle()
    {
        var profile = new BaselineProfile("parcoursup", "FR", 2027, "fixture");
        var rows = """
            {"results":[
              {"annee":"2027","etab_uai":"0440030T","etab_nom":"Établissement de test","gta":"534","nm":["Langues"],"tf":["Licence"],"pays":null,"commune":"Ville","fiche":"https://dossierappel.parcoursup.fr/Candidats/public/fiches/afficherFicheFormation?g_ta_cod=534"},
              {"annee":"2027","pays":"Espagne"},
              {"annee":"2026"},
              {"annee":"2027","etab_uai":"0440030T","gta":"566","fiche":"https://invalid.example.test/course"}
            ]}
            """;
        var report = await Read(profile, rows);
        var offer = Assert.Single(report.Candidates);
        Assert.Equal("0440030T:534", offer.Key);
        Assert.Equal("catalogue-listing", offer.EvidenceStatus);
        Assert.Equal("Licence", offer.Qualification);
        Assert.Equal(3, report.Rejections.Values.Sum());
        Assert.Equal("invalid-feed-scope", (await Assert.ThrowsAsync<BaselineFailure>(() => Read(profile with { Destination = "GB" }, rows))).Code);
    }

    [Fact]
    public async Task DiscoverUniKeysDifferentModesAndIgnoresExtraData()
    {
        const string csv = """
            PUBUKPRN,KISCOURSEID,KISMODE,TITLE,KISAIM,PRIVATE
            12345678,TEST-1,01,"Computing, BSc",23,discard
            12345678,TEST-1,02,Computing,23,discard
            12345678,TEST-2,03,Unknown mode,23,discard
            12345678,../Test,01,Unknown record,23,discard
            """;
        var report = await Read(new("discover-uni", "GB", 2026, "fixture"), csv);
        Assert.Equal(2, report.Candidates.Length);
        Assert.Equal(2, report.Rejections.Values.Sum());
        Assert.Contains(report.Candidates, c => c.Key == "12345678:TEST-1:full-time" && c.OfficialLink!.EndsWith("/FullTime/"));
        Assert.Contains(report.Candidates, c => c.Key == "12345678:TEST-1:part-time" && c.OfficialLink!.EndsWith("/PartTime/"));
        Assert.All(report.Candidates, c => Assert.Equal("undergraduate-course", c.Kind));
    }

    [Fact]
    public void ProfileDiscoveryOnlyReturnsPendingExactCountryLinks()
    {
        var enic = BaselineLinkDiscovery.Discover("enic", "FR", """
            <a href="/page-France">France</a><a href="https://third-party.test/page-France">France</a>
            <a href="https://www.enic-naric.net/page-Georgia">Georgia</a><a href="javascript:alert(1)">France</a>
            """);
        Assert.Equal(new("https://www.enic-naric.net/page-countries-of-the-networks", "FR",
            "https://www.enic-naric.net/page-France"), Assert.Single(enic));
        var eu = BaselineLinkDiscovery.Discover("eu", "FR", """
            <eac-topics title="France" url="/study-in-europe/country-profiles/france"></eac-topics>
            <a href="/news/france">France</a>
            """);
        Assert.Equal("pending-review", Assert.Single(eu).State);
    }

    [Fact]
    public async Task DeqarRequiresCredentialsAndRefusesRedirects()
    {
        const string json = """
            {"count":3,"next":null,"results":[
              {"deqar_id":"DEQARINST0382","name_primary":"Fixture University","country":["Germany"],"place":[{"country":"Germany","city":"Example City"}]},
              {"deqar_id":"DEQARINST0383","name_primary":"Fixture Training","country":["Germany"],"other_provider":true},
              {"deqar_id":"DEQARINST0384","name_primary":"Outside","country":["France"]}
            ]}
            """;
        using var handler = new DeqarTransport(json);
        using var http = new HttpClient(handler);
        var reader = new DeqarReader(http);
        Assert.Equal("deqar-credentials-pending",
            (await Assert.ThrowsAsync<BaselineFailure>(() => reader.FetchAsync(1, 0, null, default))).Code);
        Assert.Equal(0, handler.Requests);
        await using var page = await reader.FetchAsync(1, 0, "fixture", default);
        var report = await BaselineReader.ReadAsync(new("deqar", "DE", 2026, "fixture"), page, default);
        Assert.Equal("qa-report-indexed", Assert.Single(report.Candidates).EvidenceStatus);
        Assert.Equal(2, report.Rejections.Values.Sum());
        handler.Redirect = true;
        Assert.Equal("deqar-unavailable",
            (await Assert.ThrowsAsync<BaselineFailure>(() => reader.FetchAsync(1, 50, "fixture", default))).Code);
        Assert.Equal(2, handler.Requests);
    }

    private sealed class DeqarTransport(string json) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool Redirect { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("backend.deqar.eu", request.RequestUri!.Host);
            Assert.Contains("other_provider=false", request.RequestUri.Query);
            Assert.Equal("fixture", request.Headers.Authorization!.Parameter);
            var response = new HttpResponseMessage(Redirect ? HttpStatusCode.Redirect : HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            if (Redirect) response.Headers.Location = new Uri("https://unapproved.example.test");
            return Task.FromResult(response);
        }
    }
}

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task BaselinePersistsImmutableDiffAndReplaysWithoutDuplicates() => WithDatabaseAsync(async (_, connection) =>
    {
        var builder = new DbContextOptionsBuilder<IngestionDb>();
        IngestionDb.Configure(builder, connection);
        var id = Guid.NewGuid();
        var profile = BaselineTests.Ror;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var db = new IngestionDb(builder.Options))
        {
            Assert.False(db.Database.HasPendingModelChanges());
            await db.Database.MigrateAsync();
            var source = Source.Register(id, "ror-gb-fixture", "Synthetic ROR", "Fixture publisher", "GB", null)!;
            source.Revise();
            Assert.True(source.Approve(1, today.AddDays(7), today));
            db.Sources.Add(source);
            db.Revisions.Add(new(id, 1, SourceRuleTests.Terms("bulk-file") with
            {
                Licence = profile.Source.Licence, AllowedUrls = [profile.Source.Landing], Fields = profile.Source.Fields,
                Categories = ["institutions"], Cycles = [2026]
            }, Guid.NewGuid(), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        var first = await BaselineTests.Fixture("ror-a", profile);
        var nextProfile = profile with { Release = "fixture-b" };
        var next = await BaselineTests.Fixture("ror-b", nextProfile);
        await using (var db = new IngestionDb(builder.Options))
        {
            var store = new BaselineStore(db, TimeProvider.System);
            Assert.Equal("source-not-approved", (await Assert.ThrowsAsync<BaselineFailure>(() =>
                store.AuthorizeAsync(Guid.NewGuid(), profile, null, default))).Code);
            Assert.Equal("outside-approved-feed-scope", (await Assert.ThrowsAsync<BaselineFailure>(() =>
                store.AuthorizeAsync(id, profile with { Cycle = 2025 }, null, default))).Code);
            Assert.Equal(new(2, 0, 0, 1), (await store.StageAsync(id, profile, first, default, 1)).Counts);
        }
        await using (var db = new IngestionDb(builder.Options))
        {
            var store = new BaselineStore(db, TimeProvider.System);
            Assert.Equal(new(1, 1, 1, 1), (await store.StageAsync(id, nextProfile, next, default)).Counts);
        }
        await using (var db = new IngestionDb(builder.Options))
        {
            var store = new BaselineStore(db, TimeProvider.System);
            var replay = await store.StageAsync(id, nextProfile, next, default);
            Assert.True(replay.Replay);
            Assert.Equal(new(0, 0, 3, 1), replay.Counts);
            Assert.Equal(3, await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM ingestion."BaselineEntries" """).SingleAsync());
            Assert.Equal(2, await db.Database.SqlQueryRaw<int>("""SELECT count(*)::int AS "Value" FROM ingestion."BaselineBatches" """).SingleAsync());
            var diff = await store.DiffAsync(id, "ror", 2026, next.ManifestHash, default);
            Assert.Contains("withdrawn", diff);
            Assert.Contains("education-candidate", diff);
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                db.Database.ExecuteSqlRawAsync("""UPDATE ingestion."BaselineBatches" SET "StagedAt" = now() """));
            await db.Database.GetService<IMigrator>().MigrateAsync("20261220161426_ExtractionReconciliation");
            Assert.True(await db.Sources.AnyAsync(s => s.Id == id));
        }
    });
}

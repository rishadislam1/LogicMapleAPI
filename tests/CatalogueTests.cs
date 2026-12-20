using System;
using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task CatalogueSeedAndPublishing() => WithDatabaseAsync(async (db, connection) =>
    {
        await db.Database.MigrateAsync();
        await CatalogueStore.SeedAsync(db);
        await CatalogueStore.SeedAsync(db);
        var store = new CatalogueStore(db, TimeProvider.System);
        string? cursor = null;
        var codes = new System.Collections.Generic.HashSet<string>();
        do
        {
            var page = await store.Destinations(null, cursor, false, default);
            foreach (var item in page.Items)
            {
                Assert.True(codes.Add(item.Code));
                Assert.Equal("unverified", item.Coverage);
                Assert.Null(item.Facts);
            }
            cursor = page.Next;
        } while (cursor != null);
        Assert.Equal(51, codes.Count);
        Assert.Contains("XK", codes);

        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection], host => host.UseTestServer());
        app.Use(next => context =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Role", out var role))
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Role, role.ToString()), new Claim("amr", "mfa")], "Test"));
            return next(context);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        const string root = "/v1/catalogue";
        var csrf = await client.GetAsync("/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("Cookie", csrf.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        client.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<Csrf>())!.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "/admin/destinations")).StatusCode);

        void Role(string value)
        {
            client.DefaultRequestHeaders.Remove("X-Test-Role");
            client.DefaultRequestHeaders.Add("X-Test-Role", value);
        }

        var source = new DirectoryEvidence("https://registry.example.test/record", new(2020, 1, 1), "Synthetic evidence");
        var facts = new DestinationFacts([new("bn", "পরীক্ষা")], "Example territory", "Example authority", "Example region",
            [new(new(2000, 1, 1), new(2020, 1, 1), false, false, source), new(new(2020, 1, 1), null, true, true, source)],
            [new("international", "Synthetic category", source)],
            [new("first", [new("en", "First city")]), new("second", [new("bn", "দ্বিতীয় শহর")])], source);
        var destination = new DestinationWrite("ZZ", "Test destination", "ZZ", facts, 0, "draft");
        Role("data-steward");
        (await client.PutAsJsonAsync(root + "/admin/destinations/AL",
            destination with { Code = "AL", Revision = 1, Name = "Draft name" })).EnsureSuccessStatusCode();
        await CatalogueStore.SeedAsync(db);
        var seeded = await client.GetFromJsonAsync<DestinationView>(root + "/destinations/AL");
        Assert.Equal("Albania", seeded!.Name);
        Assert.Null(seeded.Facts);
        (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ", destination)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(root + "/destinations/ZZ")).StatusCode);
        var publish = destination with { Revision = 1, State = "verified" };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ", publish)).StatusCode);
        Role("reviewer");
        (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ", publish)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ", publish)).StatusCode);

        var profile = new InstitutionFacts([new("en", "Test University"), new("bn", "পরীক্ষা বিশ্ববিদ্যালয়")],
            "Public", ["university.example.test"], [new("registry", "TEST-1")],
            [new(Guid.NewGuid(), "ZZ", "first", [new("en", "Main")]), new(Guid.NewGuid(), "ZZ", "second", [new("bn", "দ্বিতীয়")])],
            [new("Test authority", "Recognised", new(2010, 1, 1), null, source)], source);
        var institution = new InstitutionWrite("ZZ", profile, 0, "verified");
        var invalid = institution with { Facts = profile with { Campuses = [profile.Campuses[0] with { CityCode = "absent" }] } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(root + "/admin/institutions", invalid)).StatusCode);
        var response = await client.PostAsJsonAsync(root + "/admin/institutions", institution);
        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<InstitutionView>())!;
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        var publicResult = await client.GetFromJsonAsync<InstitutionView>(root + "/institutions/" + created.Id);
        Assert.Equal(2, publicResult!.Facts.Campuses.Length);
        Assert.Contains(publicResult.Facts.Names, name => name.Language == "bn");
        var searched = await client.GetFromJsonAsync<InstitutionPage>(root + "/institutions?q=" + Uri.EscapeDataString("বিশ্ববিদ্যালয়"));
        Assert.Equal(created.Id, Assert.Single(searched!.Items).Id);
        Role("reviewer");
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ",
            publish with { Revision = 2, Facts = facts with { Cities = [facts.Cities[1]] } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(root + "/admin/destinations/ZZ",
            publish with { Revision = 2, State = "archived" })).StatusCode);
        Assert.Equal(4, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM directory.catalogue_revisions").SingleAsync());
        await CatalogueStore.SeedAsync(db);
        Assert.Equal("verified", (await store.Destination("ZZ", false, default))!.Coverage);
    });
}

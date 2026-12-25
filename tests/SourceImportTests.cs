using System;
using System.IO;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    [PostgreSqlFact]
    public Task SourceFilesLoadOnceAndGrantNothing() => WithDatabaseAsync(async (_, connection) =>
    {
        var root = Directory.CreateTempSubdirectory("lm sources ").FullName;
        try
        {
            var country = Directory.CreateDirectory(Path.Combine(root, "DE")).FullName;
            var inventory = Path.Combine(country, "inventory.v1.json");
            File.WriteAllText(inventory, """
                {"country":"DE","reviewed":"2026-12-20","sources":[
                  {"id":"de-fixture","publisher":"Fixture publisher","category":"fees","language":"de",
                   "url":"https://fixture.example.test/fees","blocker":"Rights unverified","enabled":true},
                  {"id":"Bad Code","publisher":"Skipped","category":"fees"}]}
                """);
            File.WriteAllText(Path.Combine(country, "manual-fees.v1.json"), """{"schemaVersion":1}""");
            await using var app = Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection],
                h => h.UseTestServer());
            await app.StartAsync();
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());

            Assert.Equal(new SourceImportResult(2, 1, 1), await SourceImport.RunAsync(db, root, TimeProvider.System, default));
            Assert.Equal(new SourceImportResult(0, 0, 1), await SourceImport.RunAsync(db, root, TimeProvider.System, default));
            var source = Assert.Single(await db.Sources.AsNoTracking().ToListAsync());
            Assert.False(source.Verified(DateOnly.FromDateTime(DateTime.UtcNow)));
            Assert.Empty(await db.Revisions.ToListAsync());

            var staff = await Person(app, "steward", "administrator");
            var listed = await Read<SourcePage>(staff.Get("v1/sources/?state=pending"));
            Assert.Equal("pending", Assert.Single(listed.Items).State);
            Assert.Empty((await Read<SourcePage>(staff.Get("v1/sources/?state=rejected"))).Items);
            var detail = await Read<SourceDetail>(staff.Get("v1/sources/" + source.Id));
            Assert.Equal("Rights unverified", detail.Lead!.Blocker);
            Assert.Equal(2, (await Read<DocumentRow[]>(staff.Get("v1/sources/documents?country=DE"))).Length);
            Assert.Equal(HttpStatusCode.OK, (await staff.Get("v1/sources/documents/DE/manual-fees.v1.json")).StatusCode);
            var outsider = await Person(app, "outsider");
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.Get("v1/sources/documents")).StatusCode);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    });
}

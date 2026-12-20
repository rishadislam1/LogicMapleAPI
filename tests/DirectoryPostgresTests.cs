using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Security.Claims;
using Npgsql;
using Xunit;

namespace LogicMaple.Tests;

public sealed partial class DirectoryPostgresTests
{
    private sealed class PostgreSqlFact : FactAttribute
    {
        public PostgreSqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DIRECTORY_TEST_POSTGRES")))
                Skip = "Set DIRECTORY_TEST_POSTGRES to a disposable PostgreSQL instance with CREATEDB.";
        }
    }

    private static async Task WithDatabaseAsync(Func<DirectoryDb, string, Task> verify)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DIRECTORY_TEST_POSTGRES"))
        {
            Pooling = false
        };
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
        var name = "directory_test_" + Guid.NewGuid().ToString("N");
        await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database = name;
            var options = new DbContextOptionsBuilder<DirectoryDb>();
            DirectoryDb.Configure(options, settings.ConnectionString);
            await using var db = new DirectoryDb(options.Options);
            await verify(db, settings.ConnectionString);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name}", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgreSqlFact]
    public Task EmptyDatabaseThroughRollback() => WithDatabaseAsync(async (db, connection) =>
    {
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();
        Assert.Equal(4, System.Linq.Enumerable.Count(await db.Database.GetAppliedMigrationsAsync()));
        await ExerciseApi(connection);
        var options = new DbContextOptionsBuilder<DirectoryDb>();
        DirectoryDb.Configure(options, connection);
        await RaceSaves(options.Options);
        Assert.Equal(5, await db.Changes.CountAsync());
        Assert.Equal(5, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM directory.outbox").SingleAsync());
        Assert.Equal("Winner", (await db.Countries.SingleAsync(c => c.Code == "XA")).English);
        await db.Database.GetService<IMigrator>().MigrateAsync("0");
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync());
        Assert.False(await db.Database.SqlQueryRaw<bool>(
            "SELECT EXISTS(SELECT FROM information_schema.tables WHERE table_schema='directory' AND table_name IN ('countries','country_changes')) AS \"Value\"").SingleAsync());
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Countries.ToListAsync());
    });

    private static async Task ExerciseApi(string connection)
    {
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres", connection,
            "--ConnectionStrings:Redis", "127.0.0.1:1"], host =>
            host.UseTestServer());
        app.Use(next => context =>
        {
            if (context.Request.Path.StartsWithSegments("/v1/countries")) context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Role, "data-steward"), new Claim("amr", "mfa")], "Test"));
            return next(context);
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        var csrf = await client.GetAsync("/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("Cookie", System.Linq.Enumerable.First(csrf.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        client.DefaultRequestHeaders.Add("X-CSRF", (await csrf.Content.ReadFromJsonAsync<LogicMaple.Modules.Accounts.Application.Csrf>())!.Token);
        const string url = "/v1/countries";
        var create = new CreateCountry("xa", "Example", "উদাহরণ");
        var publish = new ReviseCountry("Example", "উদাহরণ", "Published", 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "?limit=101")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "?after=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, create with { Code = "123" })).StatusCode);
        (await client.PostAsJsonAsync(url, create)).EnsureSuccessStatusCode();
        Assert.Empty((await client.GetFromJsonAsync<CountryPage>(url))!.Items);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, create with { Code = " XA " })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync(url + "/XB", publish)).StatusCode);
        (await client.PostAsJsonAsync(url, create with { Code = "XB" })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(url + "/XB", publish)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(url + "/XA", publish)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync(url + "/XA", publish)).StatusCode);
        var page = await client.GetFromJsonAsync<CountryPage>(url + "?limit=1");
        Assert.Equal("XA", page!.Next);
        Assert.Equal("উদাহরণ", Assert.Single(page.Items).Bangla);
        var last = await client.GetFromJsonAsync<CountryPage>(url + "?limit=1&after=" + page.Next);
        Assert.Null(last!.Next);
        Assert.Equal("XB", Assert.Single(last.Items).Code);
    }

    private static async Task RaceSaves(DbContextOptions<DirectoryDb> options)
    {
        await using var a = new DirectoryDb(options);
        await using var b = new DirectoryDb(options);
        var first = new CountryStore(a);
        var second = new CountryStore(b);
        var winner = await first.LoadAsync("XA", default);
        var stale = await second.LoadAsync("XA", default);
        winner!.Revise("Winner", "নাম", CountryState.Published, DateTimeOffset.UtcNow);
        stale!.Revise("Loser", "নাম", CountryState.Archived, DateTimeOffset.UtcNow);
        await first.SaveAsync(winner, default);
        var conflict = await Assert.ThrowsAsync<CountryFailure>(() => second.SaveAsync(stale, default));
        Assert.Equal(Failure.Stale, conflict.Reason);

        // Force the event insert to fail after the aggregate UPDATE.
        await a.Database.ExecuteSqlRawAsync("ALTER TABLE directory.country_changes ADD CONSTRAINT reject_four CHECK (\"Revision\" < 4)");
        var edit = await first.LoadAsync("XA", default);
        edit!.Revise("Rolled back", "নাম", CountryState.Published, DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<DbUpdateException>(() => first.SaveAsync(edit, default));
    }
}

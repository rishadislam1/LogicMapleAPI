using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using LogicMaple.Modules.Directory.Domain;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace LogicMaple.Tests;

public sealed class CountryTests
{
    [Fact]
    public async Task ExportDirectoryContract()
    {
        await using var app = Api.Program.CreateApp(["--environment", "Development"], host => host.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        var document = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/openapi/v1.json");
        Assert.NotNull(document);
        var paths = document["paths"]!.AsObject();
        Assert.NotNull(paths["/v1/countries"]?["get"]);
        Assert.NotNull(paths["/v1/countries"]?["post"]);
        Assert.NotNull(paths["/v1/countries/{code}"]?["put"]);
        Assert.NotNull(paths["/v1/notifications"]?["get"]);
        Assert.NotNull(paths["/v1/realtime/jobs"]?["get"]);
        Assert.NotNull(paths["/v1/sources"]?["get"]);
        Assert.NotNull(paths["/v1/sources/coverage"]?["get"]);
        Assert.NotNull(paths["/v1/sources/{id}/decisions"]?["post"]);
        Assert.NotNull(paths["/v1/data-quality"]?["get"]);
        Assert.NotNull(paths["/v1/data-quality/bulk-review"]?["post"]);
        Assert.NotNull(paths["/v1/data-reports"]?["post"]);
        document.Remove("servers");
        if (Environment.GetEnvironmentVariable("DIRECTORY_OPENAPI_OUTPUT") is { Length: > 0 } output)
            await System.IO.File.WriteAllTextAsync(output, document.ToJsonString(
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    [Theory]
    [InlineData("A1", "Name", "নাম")]
    [InlineData("AAA", "Name", "নাম")]
    [InlineData("éx", "Name", "নাম")]
    [InlineData("XA", "  ", "নাম")]
    [InlineData("XA", "Name", "")]
    public void InvalidInput(string code, string english, string bangla) =>
        Assert.Throws<InvalidCountry>(() => Country.Create(code, english, bangla, DateTimeOffset.UnixEpoch));

    [Fact]
    public void StateChangesAreAtomicAndUtc()
    {
        var now = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(6));
        var country = Country.Create(" xa ", "Test", "পরীক্ষা", now);
        Assert.Equal("XA", country.Code);
        Assert.Equal(TimeSpan.Zero, Assert.Single(country.Changes).OccurredUtc.Offset);
        void Edit(CountryState state) => country.Revise("Edit", "নাম", state, now);
        Assert.Throws<InvalidCountry>(() => Edit(CountryState.Archived));
        Assert.Throws<InvalidCountry>(() => country.Revise("Bad", "", CountryState.Published, now));
        Assert.Equal("Test", country.English);
        Edit(CountryState.Published);
        Assert.Throws<InvalidCountry>(() => Edit(CountryState.Draft));
        Edit(CountryState.Archived);
        Assert.Throws<InvalidCountry>(() => Edit(CountryState.Published));
        Assert.Equal(3, country.Revision);
        Assert.Equal(3, country.Changes.Count);
    }

    [Fact]
    public async Task UnconfiguredHostDeniesWritesAndFailsClosed()
    {
        await using var app = Api.Program.CreateApp(["--ConnectionStrings:Postgres="], host => host.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        const string route = "/v1/countries";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync(route)).StatusCode);
        var input = new { code = "XA", english = "Test", bangla = "নাম", revision = 1, state = "Published" };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(route, input)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(route + "/XA", input)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v2/countries")).StatusCode);
    }
}

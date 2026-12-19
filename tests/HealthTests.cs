using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace LogicMaple.Tests;

public sealed class HealthTests
{
    private static async Task Main()
    {
        var tests = new HealthTests();
        await tests.CheckPublicSurface("GET", "/health", HttpStatusCode.OK);
        await tests.CheckPublicSurface("POST", "/health", HttpStatusCode.MethodNotAllowed);
        await tests.CheckPublicSurface("GET", "/Docs/AGENTS.md", HttpStatusCode.NotFound);
        await tests.CheckPublicSurface("GET", "/weatherforecast", HttpStatusCode.NotFound);
        await tests.CheckOpenApi("Production", HttpStatusCode.NotFound);
        await tests.CheckOpenApi("Development", HttpStatusCode.OK);
        await tests.CheckPublicSurface("GET", "/ready", HttpStatusCode.ServiceUnavailable);
        await tests.CheckPublicSurface("POST", "/ready", HttpStatusCode.MethodNotAllowed);
        System.Console.WriteLine("All eight in-memory API checks passed.");
    }

    [Theory]
    [InlineData("Production", HttpStatusCode.NotFound)]
    [InlineData("Development", HttpStatusCode.OK)]
    public async Task CheckOpenApi(string environment, HttpStatusCode expected)
    {
        await using var app = LogicMaple.Api.Program.CreateApp(
            ["--environment", environment], host => host.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
            Assert.Contains("\"openapi\"", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("GET", "/health", HttpStatusCode.OK)]
    [InlineData("GET", "/ready", HttpStatusCode.ServiceUnavailable)]
    [InlineData("POST", "/ready", HttpStatusCode.MethodNotAllowed)]
    [InlineData("POST", "/health", HttpStatusCode.MethodNotAllowed)]
    [InlineData("GET", "/Docs/AGENTS.md", HttpStatusCode.NotFound)]
    [InlineData("GET", "/weatherforecast", HttpStatusCode.NotFound)]
    public async Task CheckPublicSurface(string method, string path, HttpStatusCode expected)
    {
        await using var app = LogicMaple.Api.Program.CreateApp(
            ["--ConnectionStrings:Postgres="], host => host.UseTestServer());
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.ServiceUnavailable)
            Assert.Equal("Unhealthy", await response.Content.ReadAsStringAsync());
        if (expected == HttpStatusCode.OK)
            Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }
}

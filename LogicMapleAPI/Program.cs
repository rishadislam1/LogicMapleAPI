using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;

namespace LogicMaple.Api;

public static class Program
{
    public static Task Main(string[] args) => CreateApp(args).RunAsync();

    public static WebApplication CreateApp(string[] args, Action<IWebHostBuilder>? configureHost = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureHost?.Invoke(builder.WebHost);
        var connection = builder.Configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(connection))
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        builder.Services.AddHealthChecks()
            .AddCheck<PostgresReadiness>("postgres", timeout: TimeSpan.FromSeconds(4));
        builder.Services.AddOpenApi();
        var app = builder.Build();
        if (app.Environment.IsDevelopment())
            app.MapOpenApi();
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false })
            .WithMetadata(new HttpMethodMetadata(["GET"]));
        app.MapHealthChecks("/ready").WithMetadata(new HttpMethodMetadata(["GET"]));
        return app;
    }
}

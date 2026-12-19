using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

public static class Program
{
    public static async Task Main(string[] args)
    {
        if (args is ["--migrate-directory"])
        {
            await using var host = CreateApp([]);
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DirectoryDb>();
            await db.Database.MigrateAsync();
            return;
        }
        await CreateApp(args).RunAsync();
    }

    public static WebApplication CreateApp(string[] args, Action<IWebHostBuilder>? configureHost = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        configureHost?.Invoke(builder.WebHost);
        var connection = builder.Configuration.GetConnectionString("Postgres");
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<ICountryAccess, CountryAccess>();
        builder.Services.AddScoped<ICountryStore, CountryStore>();
        builder.Services.AddSingleton(_ => new PageRedis(builder.Configuration.GetConnectionString("Redis")));
        builder.Services.AddScoped<ICountryPageCache, CountryPageCache>();
        builder.Services.AddScoped<Countries>();
        builder.Services.AddDbContext<DirectoryDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection))
                DirectoryDb.Configure(options, connection);
        });
        if (!string.IsNullOrWhiteSpace(connection))
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
        builder.Services.AddHealthChecks()
            .AddCheck<PostgresReadiness>("postgres", timeout: TimeSpan.FromSeconds(4));
        builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "LogicMaple API";
            document.Info.Version = "v1";
            return Task.CompletedTask;
        }));
        var app = builder.Build();
        app.MapCountries(!string.IsNullOrWhiteSpace(connection));
        if (app.Environment.IsDevelopment())
            app.MapOpenApi();
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false })
            .WithMetadata(new HttpMethodMetadata(["GET"]));
        app.MapHealthChecks("/ready").WithMetadata(new HttpMethodMetadata(["GET"]));
        return app;
    }
}

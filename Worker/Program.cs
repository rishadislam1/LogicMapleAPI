using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace LogicMaple.Worker;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        var command = args.FirstOrDefault() is "replay" or "schedule-invalidation";
        var builder = Host.CreateApplicationBuilder(command ? [] : args);
        var connection = builder.Configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(connection))
        {
            builder.Services.AddDbContext<DirectoryDb>(options => DirectoryDb.Configure(options, connection));
            builder.Services.AddScoped<CountryJobs>();
            builder.Services.AddScoped<IJobProcessor, JobProcessor>();
            builder.Services.AddSingleton(new DispatchSettings(
                builder.Configuration.GetValue("Jobs:Parallelism", 4),
                TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(12)));
            builder.Services.AddHostedService<JobPump>();
            if (!command) RefreshPump.Configure(builder, connection);
        }
        builder.Services.AddHostedService<Heartbeat>();
        // Metrics and traces leave the process only when an OTLP collector is named.
        if (!command && !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            builder.Services.AddOpenTelemetry()
                .ConfigureResource(resource => resource.AddService("logicmaple-worker"))
                .WithMetrics(metrics => metrics.AddMeter("System.Runtime", "Npgsql"))
                .WithTracing(tracing => tracing.AddSource("Npgsql"))
                .UseOtlpExporter();
        using var host = builder.Build();
        if (command)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<CountryJobs>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var changed = args switch
            {
                ["replay", var key] => await jobs.ReplayAsync(key, timeout.Token),
                ["schedule-invalidation", var key, var when] when DateTimeOffset.TryParseExact(
                    when, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var due)
                    => await jobs.ScheduleInvalidationAsync(key, due, timeout.Token),
                _ => throw new ArgumentException("Expected replay KEY or schedule-invalidation KEY yyyy-MM-ddTHH:mm:ssZ")
            };
            Console.WriteLine(changed ? "Accepted" : "No change");
            return;
        }
        await host.RunAsync();
    }
}

internal sealed class Heartbeat(ILogger<Heartbeat> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            logger.LogInformation("LogicMaple heartbeat {UtcTime:O}", DateTimeOffset.UtcNow);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

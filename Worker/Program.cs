using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LogicMaple.Worker;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddHostedService<Heartbeat>();
        using var host = builder.Build();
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

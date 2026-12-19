using System.Threading.Channels;
using LogicMaple.Modules.Directory.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LogicMaple.Worker;

public sealed record DispatchSettings(int Parallelism, TimeSpan Lease, TimeSpan Drain);

public interface IJobProcessor
{
    Task ProcessAsync(JobLease lease, CancellationToken token);
}

public sealed class JobProcessor(CountryJobs jobs) : IJobProcessor
{
    public async Task ProcessAsync(JobLease lease, CancellationToken token)
    {
        await jobs.ApplyAsync(lease, token);
        await jobs.AcknowledgeAsync(lease, token);
    }
}

public sealed class JobPump(IServiceScopeFactory scopes, DispatchSettings settings, ILogger<JobPump> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cap = settings.Parallelism;
        if (cap is < 1 or > 32 || settings.Lease <= TimeSpan.Zero || settings.Drain < TimeSpan.Zero)
            throw new InvalidOperationException("Invalid job dispatch settings.");

        var queue = Channel.CreateBounded<JobLease>(new BoundedChannelOptions(cap)
        {
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        using var slots = new SemaphoreSlim(cap, cap);
        using var drain = new CancellationTokenSource();
        using var onStop = stoppingToken.Register(() => drain.CancelAfter(settings.Drain));
        var consumers = Enumerable.Range(0, cap).Select(_ => ConsumeAsync()).ToArray();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Reserve capacity before claiming so a lease never waits behind a full worker pool.
                await slots.WaitAsync(stoppingToken);
                var handedOff = false;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var jobs = scope.ServiceProvider.GetRequiredService<CountryJobs>();
                    var lease = await jobs.ClaimAsync(settings.Lease, stoppingToken);
                    if (lease is not null)
                    {
                        await queue.Writer.WriteAsync(lease, stoppingToken);
                        handedOff = true;
                    }
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    Warn("claim", error);
                }
                finally
                {
                    if (!handedOff)
                        slots.Release();
                }
                if (!handedOff)
                    await Task.Delay(400 + Random.Shared.Next(200), stoppingToken);
            }
        }
        finally
        {
            queue.Writer.TryComplete();
            await Task.WhenAll(consumers);
        }

        async Task ConsumeAsync()
        {
            await foreach (var lease in queue.Reader.ReadAllAsync())
            {
                DirectoryMetrics.Active.Add(1);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    using var budget = CancellationTokenSource.CreateLinkedTokenSource(drain.Token);
                    budget.CancelAfter(settings.Lease * 0.8);
                    var processor = scope.ServiceProvider.GetRequiredService<IJobProcessor>();
                    await processor.ProcessAsync(lease, budget.Token);
                }
                catch (Exception error)
                {
                    if (!drain.IsCancellationRequested)
                        await DeferAsync(lease, error, drain.Token);
                    else
                        DirectoryMetrics.Count(DirectoryMetrics.Jobs, "abandoned");
                }
                finally
                {
                    DirectoryMetrics.Active.Add(-1);
                    slots.Release();
                }
            }
        }
    }

    private async Task DeferAsync(JobLease lease, Exception failure, CancellationToken token)
    {
        Warn("process", failure);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<CountryJobs>();
            await jobs.FailAsync(lease, failure.GetType().Name, token);
        }
        catch (Exception error)
        {
            // If PostgreSQL is unreachable the lease deadline is the recovery path.
            Warn("defer", error);
        }
    }

    private void Warn(string phase, Exception error)
    {
        DirectoryMetrics.Count(DirectoryMetrics.Jobs, "error");
        logger.LogWarning("Job {Phase} failed with {ErrorType}", phase, error.GetType().Name);
    }
}

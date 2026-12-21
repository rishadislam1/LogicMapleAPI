using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LogicMaple.Worker;

internal sealed class RefreshPump(IServiceScopeFactory scopes, RefreshProfile[] profiles, ILogger<RefreshPump> logger) : BackgroundService
{
    public static void Configure(HostApplicationBuilder builder, string connection)
    {
        if (!builder.Configuration.GetValue<bool>("Refresh:Enabled")) return;
        var ordinary = builder.Configuration.GetSection("Refresh:Profiles").Get<RefreshProfile[]>() ?? [];
        var scholarships = builder.Configuration.GetSection("Refresh:Scholarships").Get<ScholarshipFeed[]>() ?? [];
        var profiles = ordinary.Concat(scholarships.Select(feed => feed.Profile())).ToArray();
        if (profiles.Length is < 1 or > 100 || profiles.Any(x => !ScheduledRefresh.Valid(x)) ||
            profiles.Select(x => (x.Connector.Source, x.Connector.Category, x.Connector.Cycle)).Distinct().Count() != profiles.Length)
            throw new InvalidOperationException("Refresh requires 1 to 100 distinct and valid source/category/cycle profiles.");

        var services = builder.Services;
        services.AddSingleton(profiles);
        services.AddSingleton(TimeProvider.System);
        services.AddDbContext<IngestionDb>(options => IngestionDb.Configure(options, connection));
        services.AddSingleton(new ExpansionCountries(new Dictionary<string, string[]>()));
        services.AddSingleton(_ => AcquisitionHttp.CreateClient());
        services.AddScoped<CountryExpansion>();
        services.AddScoped<ReconciliationStore>();
        services.AddScoped<ScheduledRefresh>();
        services.AddScoped(sp => new SnapshotExtractor(new TesseractText(null, "eng"),
            new LocalSchemaExtraction(sp.GetRequiredService<HttpClient>(), null)));
        services.AddScoped(sp =>
        {
            var db = sp.GetRequiredService<IngestionDb>();
            var clock = sp.GetRequiredService<TimeProvider>();
            var gate = new AcquisitionGate(db, clock);
            var state = new AcquisitionStore(db, clock);
            var transport = new AcquisitionHttp(sp.GetRequiredService<HttpClient>(), gate,
                new HostBudget(clock, state.ReserveHost, state.DeferHost), clock);
            return new AcquisitionRunner(gate, transport, state, new OfflineChromium(false, null), clock);
        });
        services.AddHostedService<RefreshPump>();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            foreach (var profile in profiles)
            {
                stoppingToken.ThrowIfCancellationRequested();
                await using var scope = scopes.CreateAsyncScope();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                try { await scope.ServiceProvider.GetRequiredService<ScheduledRefresh>().RunAsync(profile, timeout.Token); }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested && error is
                    OperationCanceledException or Npgsql.NpgsqlException or Microsoft.EntityFrameworkCore.DbUpdateException)
                {
                    logger.LogWarning("Refresh for source {SourceId} will retry after {ErrorType}",
                        profile.Connector.Source, error.GetType().Name);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

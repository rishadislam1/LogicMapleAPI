using Microsoft.AspNetCore.DataProtection;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using LogicMaple.Modules.StudioProjects.Application;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Commerce.Application;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Learning.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Accounts.Infrastructure;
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
        if (args.FirstOrDefault() == "--country")
        {
            Environment.ExitCode = await CountryConnectorCommand.RunAsync(args[1..]);
            return;
        }
        if (args.FirstOrDefault() == "--baseline")
        {
            Environment.ExitCode = await BaselineCommand.RunAsync(args[1..]);
            return;
        }
        if (args.FirstOrDefault() == "--acquire")
        {
            await using var host = CreateApp([]);
            Environment.ExitCode = await AcquisitionCommand.RunAsync(host, args[1..]);
            return;
        }
        if (args is ["--migrate-directory"])
        {
            await using var host = CreateApp([]);
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DirectoryDb>();
            await db.Database.MigrateAsync();
            await CatalogueStore.SeedAsync(db);
            await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<MediaDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<IngestionDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<AdmissionsDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<CommerceDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<LearningDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<PublishingDb>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<StudioDb>().Database.MigrateAsync();
            return;
        }
        if (args is ["--import-sources", var folder])
        {
            await using var host = CreateApp([]);
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IngestionDb>();
            var result = await SourceImport.RunAsync(db, folder, TimeProvider.System, CancellationToken.None);
            Console.WriteLine($"Imported documents: {result.Documents}, new sources: {result.Sources}, skipped: {result.Skipped}");
            return;
        }
        if (args is ["--video-worker"])
        {
            await using var app = CreateApp([]);
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    if (!await scope.ServiceProvider.GetRequiredService<VideoJob>().Run(stop.Token))
                        await Task.Delay(TimeSpan.FromSeconds(3), stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            return;
        }
        if (args is ["--cleanup-media"])
        {
            await using var app = CreateApp([]);
            await using var scope = app.Services.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<AssetLibrary>().Cleanup(CancellationToken.None);
            app.Logger.LogInformation("Removed {Count} orphan uploads", count);
            return;
        }
        if (args is ["--bootstrap-owner"])
        {
            await using var app = CreateApp([]);
            var host = new NpgsqlConnectionStringBuilder(app.Configuration.GetConnectionString("Postgres")).Host;
            if (!app.Environment.IsDevelopment() || host is not ("localhost" or "127.0.0.1" or "::1" or "postgres"))
                throw new InvalidOperationException("Local development only");
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AccountService>().Bootstrap(app.Configuration["Bootstrap:Email"] ?? throw new InvalidOperationException());
            return;
        }
        await CreateApp(args).RunAsync();
    }

    public static WebApplication CreateApp(string[] args, Action<IWebHostBuilder>? configureHost = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        Telemetry.Add(builder);

        var connection = builder.Configuration.GetConnectionString("Postgres");
        builder.Services.AddAccounts(connection);
        builder.Services.AddAdmissions(connection);
        builder.Services.AddDbContext<PublishingDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection)) PublishingDb.Configure(options, connection);
        });
        builder.Services.AddDbContext<StudioDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection)) StudioDb.Configure(options, connection);
        });
        builder.Services.AddScoped<IStudioScanner, StudioScanner>();
        builder.Services.AddScoped<StudioStore>();
        builder.Services.AddScoped<QuoteStore>();
        builder.Services.AddScoped<WorkspaceStore>();
        builder.Services.AddScoped<BillingStore>();
        // Saved transcripts, plans and shortlists are encrypted with these keys: keep them outside the release folder and back them up.
        if (builder.Configuration["DataProtection:KeyDirectory"] is { Length: > 0 } keyDirectory)
            builder.Services.AddDataProtection().SetApplicationName("LogicMaple").PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        builder.Services.AddScoped<LogicMaple.Modules.Admissions.Infrastructure.AdmissionsPersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.Commerce.Infrastructure.CommercePersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.Learning.Infrastructure.LearningPersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.Publishing.Infrastructure.PublishingPersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.StudioProjects.Infrastructure.StudioProjectsPersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.Notifications.Infrastructure.NotificationsPersonalData>();
        builder.Services.AddScoped<LogicMaple.Modules.Media.Infrastructure.MediaPersonalData>();
        if (!string.IsNullOrWhiteSpace(connection) && !builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService(s => ActivatorUtilities.CreateInstance<PrivacyCleanup>(s,
                Math.Max(1, builder.Configuration.GetValue("Privacy:SearchGapDays", 90))));
        builder.Services.AddScoped<LogicMaple.Modules.StudioProjects.Infrastructure.StudioReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Commerce.Infrastructure.CommerceReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Learning.Infrastructure.LearningReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Publishing.Infrastructure.PublishingReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Ingestion.Infrastructure.IngestionReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Admissions.Infrastructure.AdmissionsReporting>();
        builder.Services.AddScoped<LogicMaple.Modules.Directory.Infrastructure.DirectoryReporting>();
        builder.Services.AddScoped<IStudioPayments, StudioPayments>();
        if (!string.IsNullOrWhiteSpace(connection) && !builder.Environment.IsEnvironment("Testing") &&
            builder.Configuration.GetValue<int?>("Studio:RetentionDays") is int retention && retention >= 30)
            builder.Services.AddHostedService(s => ActivatorUtilities.CreateInstance<StudioRetention>(s, retention));
        builder.Services.AddScoped<ProjectSignals>();
        builder.Services.AddDbContext<LearningDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection)) LearningDb.Configure(options, connection);
        });
        builder.Services.AddDbContext<CommerceDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection)) CommerceDb.Configure(options, connection);
        });
        builder.Services.AddScoped<IRetailSource, AcademyProducts>();
        builder.Services.AddScoped<AutomationStore>();
        builder.Services.AddScoped<LicensingStore>();
        builder.Services.AddScoped<IBuildScanner, BuildScanner>();
        builder.Services.AddScoped<BuildStore>();
        builder.Services.AddScoped<IToolTutorials, FreeTutorials>();
        builder.Services.AddScoped<CheckoutStore>();
        builder.AddRetailPayments(connection);
        builder.Services.AddSingleton(new RetailPolicy(builder.Configuration.GetValue<decimal?>("Commerce:TaxPercent")));
        builder.Services.AddScoped<AcademyStore>();
        builder.Services.AddScoped<StudyReminders>();
        if (!string.IsNullOrWhiteSpace(connection) && !builder.Environment.IsEnvironment("Testing"))
            builder.Services.AddHostedService<StudyWorker>();
        builder.Services.AddScoped<AcademyMedia>();
        builder.Services.AddScoped<ICourseMedia, CourseMedia>();
        builder.Services.AddScoped<HubStore>();
        builder.Services.AddScoped<PublicPlayback>();
        builder.Services.AddScoped<ArticleStore>();
        builder.Services.AddScoped<LogicMaple.Modules.Publishing.Application.ICommunityCourses, CommunityCourses>();
        builder.Services.AddScoped<CommunityStore>();
        builder.Services.AddScoped<SupportStore>();
        builder.Services.AddScoped<LogicMaple.Modules.Publishing.Application.ISupportCipher,SupportCipher>();
        builder.Services.AddScoped<TutorialStore>();
        builder.Services.AddScoped<ReadingStore>();
        builder.Services.AddMedia(connection);
        builder.Services.AddScoped<VideoStore>();
        builder.Services.AddScoped<VideoJob>();
        builder.Services.AddSingleton<LogicMaple.Modules.Media.Application.IVideoEncoder, VideoEncoder>();
        builder.Services.AddSources(connection);
        builder.Services.AddReconciliation(builder.Configuration);
        builder.Services.AddCountryExpansion(builder.Configuration);
        builder.Services.AddScoped<DataQualityStore>();
        builder.Services.AddRealtime(builder.Configuration, connection);
        builder.AddCommunication(connection);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddScoped<ICountryAccess, CountryAccess>();
        builder.Services.AddScoped<ICountryStore, CountryStore>();
        builder.Services.AddSingleton(_ => new PageRedis(builder.Configuration.GetConnectionString("Redis")));
        builder.Services.AddScoped<ICountryPageCache, CountryPageCache>();
        builder.Services.AddScoped<Countries>();
        builder.Services.AddScoped<CatalogueStore>();
        builder.Services.AddDbContext<DirectoryDb>(options =>
        {
            if (!string.IsNullOrWhiteSpace(connection))
                DirectoryDb.Configure(options, connection);
        });
        if (!string.IsNullOrWhiteSpace(connection))
        {
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
            builder.Services.AddScoped<PublicSearch>();
        }
        builder.Services.AddHealthChecks()
            .AddCheck<PostgresReadiness>("postgres", timeout: TimeSpan.FromSeconds(4));
        builder.Services.AddOpenApi("v1", options => options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "LogicMaple API";
            document.Info.Version = "v1";
            return Task.CompletedTask;
        }));
        configureHost?.Invoke(builder.WebHost);
        var app = builder.Build();
        app.MapAccounts();
        app.MapMedia();
        app.MapVideos();
        app.MapSources();
        app.MapReconciliation();
        app.MapCountryExpansion();
        app.MapDataQuality();
        app.MapRealtime();
        app.MapCommunication();
        app.MapCountries(!string.IsNullOrWhiteSpace(connection));
        app.MapCatalogue(!string.IsNullOrWhiteSpace(connection));
        app.MapAdmissions(!string.IsNullOrWhiteSpace(connection));
        app.MapPaymentCallbacks();
        app.MapRetail(!string.IsNullOrWhiteSpace(connection));
        app.MapAutomation(!string.IsNullOrWhiteSpace(connection));
        app.MapLicensing(!string.IsNullOrWhiteSpace(connection));
        app.MapDownloads(!string.IsNullOrWhiteSpace(connection));
        app.MapStudio(!string.IsNullOrWhiteSpace(connection));
        app.MapAcademy(!string.IsNullOrWhiteSpace(connection));
        app.MapPublishing(!string.IsNullOrWhiteSpace(connection));
        app.MapPublicSearch(!string.IsNullOrWhiteSpace(connection));
        app.MapOperations(!string.IsNullOrWhiteSpace(connection));
        app.MapPrivacy(!string.IsNullOrWhiteSpace(connection));
        if (app.Environment.IsDevelopment())
            app.MapOpenApi();
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false })
            .WithMetadata(new HttpMethodMetadata(["GET"]));
        app.MapHealthChecks("/ready").WithMetadata(new HttpMethodMetadata(["GET"]));
        return app;
    }
}

using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Media.Application;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal static class AcquisitionCommand
{
    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Postgres")))
        {
            Console.Error.WriteLine("postgres-required");
            return 2;
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        var ct = stop.Token;
        try
        {
            await using var scope = app.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<IngestionDb>();
            var clock = services.GetRequiredService<TimeProvider>();
            var gate = new AcquisitionGate(db, clock);
            var state = new AcquisitionStore(db, clock);
            using var http = AcquisitionHttp.CreateClient();
            var transport = new AcquisitionHttp(http, gate, new HostBudget(clock, state.ReserveHost, state.DeferHost), clock);
            var renderer = new OfflineChromium(app.Configuration.GetValue<bool>("Acquisition:EnableBrowser"),
                app.Configuration["Acquisition:BrowserChannel"]);
            var runner = new AcquisitionRunner(gate, transport, state, renderer, clock);
            if (args is ["status", var value] && Guid.TryParse(value, out var runId))
            {
                var status = await state.ReadAsync(runId, ct) ?? throw new AcquisitionFailure("run-not-found");
                Print(new(status.Id, status.Status, status.Position, status.RetryAt));
                return 0;
            }
            if (args.Length < 2 || args[0] is not ("start" or "resume" or "upload" or "verify"))
                throw new AcquisitionFailure("usage: --acquire start SOURCE FORMAT URL [render] | resume RUN | status RUN | upload SOURCE FORMAT URL FILE | verify SOURCE FORMAT URL [render]");

            await db.Database.OpenConnectionAsync(ct);
            await using var lease = db.Database.GetDbConnection().CreateCommand();
            lease.CommandText = "SELECT pg_try_advisory_lock(130013)";
            if (await lease.ExecuteScalarAsync(ct) is not true) throw new AcquisitionFailure("acquisition-busy", true);

            AcquisitionResult result;
            if (args is ["resume", var checkpoint] && Guid.TryParse(checkpoint, out var id))
                result = await runner.ResumeAsync(id, ct);
            else
            {
                if (args.Length is < 4 or > 5 || !Guid.TryParse(args[1], out var source) ||
                    !Enum.TryParse<FeedFormat>(args[2], true, out var format) || !Enum.IsDefined(format) ||
                    !Uri.TryCreate(args[3], UriKind.Absolute, out var uri) ||
                    (args.Length == 5 && args[0] != "upload" && args[4] != "render"))
                    throw new AcquisitionFailure("invalid-command");
                var plan = new AcquisitionPlan(source, uri, format, args.Length == 5 && args[0] != "upload");
                if (args[0] == "verify")
                {
                    await gate.RequireAsync(plan, uri, null, false, ct);
                    Console.WriteLine("Scope approved");
                    return 0;
                }
                if (args[0] == "upload" && args.Length == 5)
                {
                    await using var input = File.OpenRead(args[4]);
                    var scanner = services.GetRequiredService<IMalwareScanner>();
                    result = await runner.UploadAsync(plan, input, scanner.CleanAsync, ct);
                }
                else if (args[0] == "start")
                    result = await runner.StartAsync(plan, ct, run => Console.WriteLine($"Run {run}"));
                else throw new AcquisitionFailure("invalid-command");
            }
            Print(result);
            return result.Status == "complete" ? 0 : 2;
        }
        catch (AcquisitionFailure error) { Console.Error.WriteLine(error.Code); return 2; }
        catch (OperationCanceledException) { Console.Error.WriteLine("cancelled"); return 3; }
        catch (Exception error) when (error is IOException or NpgsqlException or DbUpdateException or UnauthorizedAccessException)
        { Console.Error.WriteLine("acquisition-unavailable"); return 3; }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static void Print(AcquisitionResult result)
    {
        Console.WriteLine($"{result.Run} {result.Status} {result.Pages}");
        if (result.RetryAt is { } due) Console.WriteLine($"Retry after {due:O}");
    }
}

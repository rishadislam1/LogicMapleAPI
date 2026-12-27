using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Infrastructure;
using Npgsql;

namespace LogicMaple.Api;

internal static class CountryConnectorCommand
{
    private static readonly JsonSerializerOptions ConfigJson = new(JsonSerializerOptions.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args is ["help"] or ["--help"])
        {
            Console.WriteLine("""
                --country coverage [COUNTRY]
                --country coverage AD --local
                --country coverage AL --local
                --country coverage AM --local
                --country coverage AZ --local
                --country coverage BY --local
                --country coverage BA --local
                --country coverage GE --local
                --country coverage KZ --local
                --country coverage XK --local
                --country coverage MD --local
                --country coverage MC --local
                --country coverage ME --local
                --country coverage MK --local
                --country coverage RU --local
                --country coverage SM --local
                --country coverage RS --local
                --country coverage TR --local
                --country coverage UA --local
                --country coverage VA --local
                --country coverage PT --local
                --country coverage CH --local
                --country coverage EE --local
                --country coverage LV --local
                --country coverage LT --local
                --country coverage IS --local
                --country coverage MT --local
                --country coverage LI --local
                --country coverage LU --local
                --country coverage DE --local
                --country coverage BG --local
                --country coverage RO --local
                --country coverage SK --local
                --country coverage SI --local
                --country coverage HR --local
                --country coverage GR --local
                --country coverage CY --local
                --country coverage DK --local
                --country coverage NO --local
                --country coverage ES --local
                --country coverage IE --local
                --country coverage BE --local
                --country coverage CZ --local
                --country coverage SE --local
                --country coverage FI --local
                --country coverage PL --local
                --country coverage NL --local
                --country coverage GB --local
                --country coverage FR --local
                --country coverage HU --local
                --country coverage AT --local
                --country coverage IT --local
                --country verify CONFIG
                --country dry-run CONFIG RUN PAGE [LIMIT]
                --country stage|replay CONFIG RUN PAGE
                --country diff REVIEW
                --country merge REVIEW VERSION TARGET REASON
                --country split REVIEW VERSION REASON
                --country approve REVIEW VERSION TARGET_VERSION_OR_DASH REASON [--accept-conflicts]
                --country schedule CONFIG
                --country pause SOURCE REASON
                Set LOGICMAPLE_COUNTRY_ORIGIN to the HTTPS API origin. See infra/country-expansion.md.
                """);
            return 0;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            if (args is ["coverage", "AD" or "AL" or "AM" or "AZ" or "BY" or "BA" or "GE" or "KZ" or "XK" or "MD" or "MC" or "ME" or "MK" or "RU" or "SM" or "RS" or "TR" or "UA" or "VA" or "DE" or "BG" or "RO" or "SK" or "SI" or "HR" or "GR" or "CY" or "CH" or "PT" or "IT" or "AT" or "HU" or "FR" or "GB" or "NL" or "PL" or "FI" or "SE" or "DK" or "NO" or "MT" or "LI" or "LU" or "IS" or "LT" or "LV" or "EE" or "CZ" or "BE" or "IE" or "ES", "--local"])
            {
                await using var app = Program.CreateApp([]);
                var connection = app.Configuration.GetConnectionString("Postgres");
                if (!app.Environment.IsDevelopment() || string.IsNullOrWhiteSpace(connection) ||
                    new NpgsqlConnectionStringBuilder(connection).Host is not ("localhost" or "127.0.0.1" or "::1"))
                    throw new ReconciliationFailure("local-development-postgres-required");
                await using var scope = app.Services.CreateAsyncScope();
                var expansion = scope.ServiceProvider.GetRequiredService<CountryExpansion>();
                Console.WriteLine(CountryCoverage(await expansion.QueueAsync(timeout.Token), args[1]));
                return 0;
            }
            var command = await Build(args, timeout.Token);
            if (!Uri.TryCreate(Environment.GetEnvironmentVariable("LOGICMAPLE_COUNTRY_ORIGIN"), UriKind.Absolute, out var origin) ||
                origin.Scheme != Uri.UriSchemeHttps || origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 ||
                origin.Query.Length != 0 || origin.Fragment.Length != 0)
                throw new ReconciliationFailure("https-api-origin-required");
            using var transport = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            using var client = new HttpClient(transport) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(90) };

            Console.Error.Write("Staff email: ");
            var email = Console.ReadLine()?.Trim();
            if (string.IsNullOrEmpty(email) || Console.IsInputRedirected)
                throw new ReconciliationFailure("interactive-staff-sign-in-required");
            var password = ReadSecret("Password: ");
            var mfa = ReadSecret("Authenticator code: ");
            await Post(client, "v1/auth/login", new Login(email, password, mfa), timeout.Token);
            if (!transport.CookieContainer.GetCookies(origin).Any(c => c.Name == "__Host-account"))
                throw new ReconciliationFailure("staff-sign-in-failed", 401);
            try
            {
                var output = await command(client, timeout.Token);
                if (output.Length > 0) Console.WriteLine(output);
                return 0;
            }
            finally
            {
                using var logoutDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await Post(client, "v1/auth/logout", new { }, logoutDeadline.Token); }
                catch (Exception error) when (error is ReconciliationFailure or HttpRequestException or OperationCanceledException)
                { Console.Error.WriteLine("session-close-unconfirmed"); }
            }
        }
        catch (ReconciliationFailure error) { Console.Error.WriteLine(error.Code); return 2; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or HttpRequestException or
            OperationCanceledException or NpgsqlException or ArgumentException)
        { Console.Error.WriteLine("country-connector-io-unavailable"); return 3; }
    }

    private static async Task<Func<HttpClient, CancellationToken, Task<string>>> Build(string[] args, CancellationToken ct)
    {
        const string connectors = "v1/country-connectors/";
        if (args is ["coverage"]) return (client, token) => Get(client, connectors + "coverage", token);
        if (args is ["coverage", var country])
        {
            if (country.Length != 2 || !country.All(char.IsAsciiLetterUpper))
                throw new ReconciliationFailure("invalid-country");
            return async (client, token) => CountryCoverage(
                JsonSerializer.Deserialize<ExpansionQueue>(await Get(client, connectors + "coverage", token), JsonSerializerOptions.Web)!,
                country);
        }
        if (args is ["diff", var id])
        {
            var path = ReviewPath(id);
            return (client, token) => Get(client, path, token);
        }
        if (args is ["verify", var file])
        {
            var connector = await Config(file, ct);
            return (client, token) => Post(client, connectors + "verify", connector, token);
        }
        if (args is [var action, var profile, var run, var page, .. var tail] &&
            (action == "dry-run" ? tail.Length <= 1 : action is "stage" or "replay" && tail.Length == 0))
        {
            var request = new CountryImport(await Config(profile, ct), Id(run), Number(page),
                tail.Length == 0 ? 20 : Number(tail[0]));
            return (client, token) => Post(client, connectors + (action == "dry-run" ? action : "stage"), request, token);
        }
        if (args is ["schedule", var scheduleFile])
        {
            var config = await Config(scheduleFile, ct);
            return async (client, token) =>
            {
                var json = await Post(client, connectors + "verify", config, token);
                var scope = JsonSerializer.Deserialize<ConnectorScope>(json, JsonSerializerOptions.Web)!;
                if (!scope.CanSchedule) throw new ReconciliationFailure("manual-only", 409);
                return await Post(client, $"v1/sources/{scope.Source}/schedule", new ScheduleRequest(scope.SourceVersion, true), token);
            };
        }
        if (args is ["pause", var sourceId, var pauseReason])
        {
            var path = $"v1/sources/{Id(sourceId)}";
            return async (client, token) =>
            {
                var json = await Get(client, path, token);
                var source = JsonSerializer.Deserialize<SourceDetail>(json, JsonSerializerOptions.Web)!.Source;
                return await Post(client, path + "/decisions",
                    new Decision(source.Version, "pause", source.LatestRevision, null, pauseReason), token);
            };
        }
        ReviewDecision decision;
        string review;
        if (args is ["merge", var mergeReview, var mergeVersion, var target, var mergeNote])
            (review, decision) = (mergeReview, new(Number(mergeVersion), "merge", Id(target), null, null, mergeNote));
        else if (args is ["split", var splitReview, var splitVersion, var splitNote])
            (review, decision) = (splitReview, new(Number(splitVersion), "split", null, null, null, splitNote));
        else if (args is ["approve", var approveReview, var approveVersion, var targetVersion, var approveNote, .. var flags] &&
            (flags.Length == 0 || flags is ["--accept-conflicts"]))
            (review, decision) = (approveReview, new(Number(approveVersion), "approve", null, null, null, approveNote,
                TargetVersion: targetVersion == "-" ? null : Number(targetVersion), AcceptConflicts: flags.Length != 0));
        else throw new ReconciliationFailure("invalid-command-use-country-help");
        var decisionPath = ReviewPath(review) + "/decisions";
        return (client, token) => Post(client, decisionPath, decision, token);
    }

    private static async Task<CountryConnector> Config(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        if (input.Length is 0 or > 24_576) throw new ReconciliationFailure("invalid-config-size");
        return await JsonSerializer.DeserializeAsync<CountryConnector>(input, ConfigJson, ct)
            ?? throw new ReconciliationFailure("invalid-connector");
    }

    private static string ReviewPath(string review) => $"v1/extraction/reviews/{Id(review)}";
    private static string CountryCoverage(ExpansionQueue queue, string code) => JsonSerializer.Serialize(
        queue.Countries.SingleOrDefault(row => row.Code == code) ?? throw new ReconciliationFailure("unknown-country", 404),
        JsonSerializerOptions.Web);
    private static Guid Id(string raw) => Guid.TryParse(raw, out var id) && id != Guid.Empty
        ? id : throw new ReconciliationFailure("invalid-id");
    private static int Number(string raw) => int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number : throw new ReconciliationFailure("invalid-number");

    private static async Task<string> Post(HttpClient client, string path, object body, CancellationToken ct)
    {
        var csrf = await client.GetFromJsonAsync<Csrf>("v1/auth/csrf", ct) ?? throw new ReconciliationFailure("csrf-unavailable");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF", csrf.Token);
        using var response = await client.SendAsync(request, ct);
        return await Read(response, ct);
    }

    private static async Task<string> Get(HttpClient client, string path, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        return await Read(response, ct);
    }

    private static async Task<string> Read(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync(ct);
        var reason = $"request-refused-{(int)response.StatusCode}";
        if (response.Content.Headers.ContentType?.MediaType == "application/json")
        {
            using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (data.RootElement.TryGetProperty("reason", out var code) && code.GetString() is { Length: > 0 and <= 80 } value &&
                value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) reason = value;
        }
        throw new ReconciliationFailure(reason, (int)response.StatusCode);
    }

    private static string ReadSecret(string prompt)
    {
        Console.Error.Write(prompt);
        var secret = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace && secret.Length > 0) secret.Length--;
            if (!char.IsControl(key.KeyChar) && secret.Length < 1024) secret.Append(key.KeyChar);
        }
        Console.Error.WriteLine();
        return secret.ToString();
    }
}

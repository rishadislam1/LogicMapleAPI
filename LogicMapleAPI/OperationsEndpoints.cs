using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Ingestion.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

internal sealed record Measure(string Area, string Metric, string Detail, decimal Value);
internal sealed record AreaInfo(string Area, string? Link);
internal sealed record OperationsReport(DateOnly From, DateOnly To, AreaInfo[] Areas, Measure[] Rows);
internal sealed record SystemSetting(string Name, string Value);
internal sealed record ExportEntry(Guid Member, string Action, DateTimeOffset At);
internal sealed record DataRequestInput(string Kind);
internal sealed record DataRequestDecision(string State, string Note);
internal sealed record DataRequestView(Guid Id, Guid Member, string? Email, string Kind, string State, DateTimeOffset Created,
    DateTimeOffset? Resolved, string? Note);

internal static partial class OperationsEndpoints
{
    // Every area a role may read. Owners and administrators read all of them.
    private static readonly (string Area, string? Link, string[] Roles)[] Areas =
    [
        ("sales", "/admin/commerce", ["finance"]),
        ("course-sales", "/admin/commerce", ["finance"]),
        ("bundle-sales", "/admin/commerce", ["finance"]),
        ("tool-sales", "/admin/commerce", ["finance"]),
        ("conversion", "/admin/commerce", ["finance"]),
        ("studio-money", "/admin/studio/finance", ["finance"]),
        ("studio-pipeline", "/admin/studio", ["finance"]),
        ("downloads", "/admin/licences", ["finance", "support"]),
        ("support", "/admin/support", ["support"]),
        ("moderation", "/admin/community", ["moderator"]),
        ("engagement", null, ["moderator"]),
        ("completion", null, []),
        ("content", "/admin/admissions/programmes", ["reviewer", "data-steward"]),
        ("coverage", "/admin/data/coverage", ["reviewer", "data-steward"]),
        ("imports", "/admin/data/quality", ["reviewer", "data-steward"]),
        ("errors", "/admin/data/quality", ["reviewer", "data-steward"]),
        ("search-gaps", null, ["reviewer", "data-steward"]),
        ("consent", "/admin/access/users", [])
    ];

    private static Guid Who(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static bool Admin(ClaimsPrincipal user) => Access.HasRole(user, "owner") || Access.HasRole(user, "administrator");
    private static AreaInfo[] Allowed(ClaimsPrincipal user) => Areas
        .Where(x => Admin(user) || x.Roles.Any(role => Access.HasRole(user, role))).Select(x => new AreaInfo(x.Area, x.Link)).ToArray();

    [GeneratedRegex(@"^[\p{L}\p{M}][\p{L}\p{M} '-]{1,59}$")]
    private static partial Regex Plain();

    /// <summary>Kept only for members who allowed analytics, and only for plain words.</summary>
    public static async Task RecordGap(HttpContext context, string? query, CancellationToken ct)
    {
        var text = query?.Trim().ToLowerInvariant();
        if (text == null || !Plain().IsMatch(text) || context.User.Identity?.IsAuthenticated != true) return;
        var db = context.RequestServices.GetRequiredService<AccountsDb>();
        var member = Who(context.User);
        if (!await db.Users.AnyAsync(x => x.Id == member && x.Analytics, ct)) return;
        var day = DateOnly.FromDateTime(DateTime.UtcNow);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO accounts.search_gaps ("Day", "Query", "Count") VALUES ({day}, {text}, 1)
            ON CONFLICT ("Day", "Query") DO UPDATE SET "Count" = accounts.search_gaps."Count" + 1
            """, ct);
    }

    private static async Task<OperationsReport> Build(AreaInfo[] allowed, DateOnly? start, DateOnly? end, string? area,
        IServiceProvider services, CancellationToken ct)
    {
        var last = end ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var first = start ?? last.AddDays(-29);
        if (first > last || last.DayNumber - first.DayNumber > 366) throw new ArgumentException("Choose a range of up to one year.");
        if (area != null && allowed.All(x => x.Area != area)) throw new UnauthorizedAccessException();
        var names = allowed.Select(x => x.Area).Where(x => area == null || x == area).ToHashSet();
        var from = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        T Get<T>() where T : notnull => services.GetRequiredService<T>();
        bool Any(params string[] wanted) => wanted.Any(names.Contains);

        var rows = new List<(string Area, string Metric, string Detail, decimal Value)>();
        if (Any("sales", "course-sales", "bundle-sales", "tool-sales", "conversion", "downloads"))
            rows.AddRange(await Get<CommerceReporting>().Report(from, to, ct));
        if (Any("completion", "engagement")) rows.AddRange(await Get<LearningReporting>().Report(from, to, ct));
        if (Any("studio-money", "studio-pipeline")) rows.AddRange(await Get<StudioReporting>().Report(from, to, ct));
        if (Any("support", "moderation", "engagement")) rows.AddRange(await Get<PublishingReporting>().Report(from, to, ct));
        if (Any("coverage", "imports", "errors")) rows.AddRange(await Get<IngestionReporting>().Report(from, to, ct));
        if (Any("coverage")) rows.AddRange(await Get<DirectoryReporting>().Report(ct));
        if (Any("content")) rows.AddRange(await Get<AdmissionsReporting>().Report(ct));
        var accounts = Get<AccountsDb>();
        if (Any("search-gaps"))
        {
            var (since, until) = (first, last);
            var gaps = await accounts.SearchGaps.AsNoTracking().Where(x => x.Day >= since && x.Day <= until).GroupBy(x => x.Query)
                .Select(g => new { g.Key, Count = g.Sum(x => x.Count) }).OrderByDescending(x => x.Count).ThenBy(x => x.Key).Take(50).ToArrayAsync(ct);
            rows.AddRange(gaps.Select(x => ("search-gaps", "searches-without-results", x.Key, (decimal)x.Count)));
        }
        if (Any("consent"))
        {
            rows.Add(("consent", "members", "all", await accounts.Users.CountAsync(ct)));
            rows.Add(("consent", "analytics-allowed", "members", await accounts.Users.CountAsync(x => x.Analytics, ct)));
            rows.Add(("consent", "external-ai-allowed", "members", await accounts.Users.CountAsync(x => x.Ai, ct)));
        }
        return new(first, last, allowed, rows.Where(x => names.Contains(x.Area))
            .OrderBy(x => x.Area, StringComparer.Ordinal).ThenBy(x => x.Metric, StringComparer.Ordinal).ThenBy(x => x.Detail, StringComparer.Ordinal)
            .Select(x => new Measure(x.Area, x.Metric, x.Detail, x.Value)).ToArray());
    }

    private static byte[] Csv(OperationsReport report)
    {
        static string Cell(string text)
        {
            var safe = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            if (safe.TrimStart() is ['=' or '+' or '-' or '@', ..]) safe = "'" + safe;
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
        var lines = report.Rows.Select(x => string.Join(",", Cell(x.Area), Cell(x.Metric), Cell(x.Detail),
            x.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return Encoding.UTF8.GetBytes($"Area,Metric,Detail,Value\r\n{string.Join("\r\n", lines)}\r\n");
    }

    public static void MapOperations(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/operations").WithTags("Operations").RequireAuthorization().RequireRateLimiting("public-search");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            if (!configured) return Results.Problem(statusCode: 503);
            try { return await next(context); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: ex.Message); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" }) { return Results.Conflict(); }
        });

        group.MapGet("/report", async (DateOnly? from, DateOnly? to, string? area, ClaimsPrincipal user, HttpContext context, CancellationToken ct) =>
        {
            var allowed = Allowed(user);
            return allowed.Length == 0 ? Results.Forbid() : Results.Ok(await Build(allowed, from, to, area, context.RequestServices, ct));
        }).Produces<OperationsReport>();
        group.MapGet("/export", async (DateOnly? from, DateOnly? to, string area, ClaimsPrincipal user, HttpContext context, AccountsDb db, CancellationToken ct) =>
        {
            var report = await Build(Allowed(user), from, to, area, context.RequestServices, ct);
            db.AuditTrail.Add(new(Guid.NewGuid(), Who(user), $"export:{area}:{report.From:yyyy-MM-dd}:{report.To:yyyy-MM-dd}", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
            return Results.File(Csv(report), "text/csv", $"{area}-{report.From:yyyy-MM-dd}-{report.To:yyyy-MM-dd}.csv");
        });

        group.MapGet("/requests/mine", (ClaimsPrincipal user, AccountsDb db, CancellationToken ct) =>
        {
            var member = Who(user);
            return db.DataRequests.AsNoTracking().Where(x => x.Member == member).OrderByDescending(x => x.Created).Take(20)
                .Select(x => new DataRequestView(x.Id, x.Member, null, x.Kind, x.State, x.Created, x.Resolved, x.Note)).ToArrayAsync(ct);
        });
        group.MapPost("/requests", async (DataRequestInput input, ClaimsPrincipal user, AccountsDb db, CancellationToken ct) =>
        {
            if (input.Kind is not ("export" or "deletion")) throw new ArgumentException("Choose a copy of your data or deletion.");
            var member = Who(user);
            db.DataRequests.Add(new() { Id = Guid.NewGuid(), Member = member, Kind = input.Kind, Created = DateTimeOffset.UtcNow });
            db.AuditTrail.Add(new(Guid.NewGuid(), member, "data-request:" + input.Kind, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        var admin = group.MapGroup("/admin");
        admin.AddEndpointFilter(async (context, next) => Admin(context.HttpContext.User) ? await next(context) : Results.Forbid());
        admin.MapGet("/requests", (string? state, int? page, AccountsDb db, CancellationToken ct) =>
        {
            if (page is < 0 or > 1000 || state is not (null or "open" or "completed" or "declined"))
                throw new ArgumentException("Invalid filter.");
            return (from x in db.DataRequests.AsNoTracking()
                    join m in db.Users.AsNoTracking() on x.Member equals m.Id
                    where state == null || x.State == state
                    orderby x.Created descending, x.Id
                    select new DataRequestView(x.Id, x.Member, m.Email, x.Kind, x.State, x.Created, x.Resolved, x.Note))
                .Skip((page ?? 0) * 25).Take(25).ToArrayAsync(ct);
        });
        admin.MapPost("/requests/{id:guid}", async (Guid id, DataRequestDecision input, ClaimsPrincipal user, AccountsDb db, CancellationToken ct) =>
        {
            var note = input.Note?.Trim() ?? "";
            if (input.State is not ("completed" or "declined") || note.Length is < 1 or > 500)
                throw new ArgumentException("Choose an outcome and say what was done.");
            var row = await db.DataRequests.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new KeyNotFoundException();
            if (row.State != "open") return Results.Conflict();
            (row.State, row.Note, row.Resolved, row.Actor) = (input.State, note, DateTimeOffset.UtcNow, Who(user));
            db.AuditTrail.Add(new(Guid.NewGuid(), Who(user), $"data-request-{input.State}:{id}", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        admin.MapGet("/exports", (AccountsDb db, CancellationToken ct) =>
            db.AuditTrail.AsNoTracking().Where(x => x.Action.StartsWith("export:")).OrderByDescending(x => x.At).Take(100)
                .Select(x => new ExportEntry(x.MemberId, x.Action, x.At)).ToArrayAsync(ct));
        // Names and states only. Secrets and connection values are never returned.
        admin.MapGet("/system", async (IConfiguration config, AccountsDb db, CancellationToken ct) =>
        {
            string Set(string key) => string.IsNullOrWhiteSpace(config[key]) ? "not configured" : "configured";
            return new SystemSetting[]
            {
                new("database", await db.Database.CanConnectAsync(ct) ? "reachable" : "unreachable"),
                new("accounts-migrations-pending", (await db.Database.GetPendingMigrationsAsync(ct)).Count().ToString()),
                new("redis", Set("ConnectionStrings:Redis")),
                new("payments-mode", config["Payments:Mode"] ?? "not set"),
                new("tax-percent", config["Commerce:TaxPercent"] ?? "not set"),
                new("studio-retention-days", config["Studio:RetentionDays"] ?? "not set"),
                new("scheduled-source-refresh", config.GetValue<bool>("Refresh:Enabled") ? "on" : "off"),
                new("backups", "no backup job in this application")
            };
        });
    }
}

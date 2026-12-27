using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Commerce.Infrastructure;
using LogicMaple.Modules.Learning.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using LogicMaple.Modules.StudioProjects.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Api;

internal sealed record ConsentEntry(string Change, DateTimeOffset At);
internal sealed record DeleteAccount(string Password, string? Code, string Confirm);

internal static class PrivacyEndpoints
{
    private static Guid Who(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void MapPrivacy(this WebApplication app, bool configured)
    {
        var group = app.MapGroup("/v1/privacy").WithTags("Privacy").RequireAuthorization().RequireRateLimiting("account");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return configured ? await next(context) : Results.Problem(statusCode: 503);
        });

        group.MapGet("/consent", (ClaimsPrincipal user, AccountsDb db, CancellationToken ct) =>
        {
            var member = Who(user);
            return db.AuditTrail.AsNoTracking().Where(x => x.MemberId == member && x.Action.StartsWith("analytics="))
                .OrderByDescending(x => x.At).Take(100).Select(x => new ConsentEntry(x.Action, x.At)).ToArrayAsync(ct);
        });

        group.MapGet("/export", async (ClaimsPrincipal user, IServiceProvider services, CancellationToken ct) =>
        {
            var member = Who(user);
            T Get<T>() where T : notnull => services.GetRequiredService<T>();
            var accounts = Get<AccountsDb>();
            var account = await accounts.Users.AsNoTracking().Where(x => x.Id == member)
                .Select(x => new { x.Email, x.DisplayName, x.Analytics, x.Ai }).SingleAsync(ct);
            var activity = await accounts.AuditTrail.AsNoTracking().Where(x => x.MemberId == member).OrderBy(x => x.At)
                .Select(x => new { x.Action, x.At }).ToArrayAsync(ct);
            var requests = await accounts.DataRequests.AsNoTracking().Where(x => x.Member == member)
                .Select(x => new { x.Kind, x.State, x.Created, x.Resolved }).ToArrayAsync(ct);
            var tickets = new List<object>();
            var support = Get<SupportStore>();
            for (var page = 0; page < 100; page++)
            {
                var found = await support.List(member, false, page, null, ct);
                var json = JsonSerializer.SerializeToNode(found, JsonSerializerOptions.Web)!;
                var items = json as JsonArray ?? json["items"]!.AsArray();
                if (items.Count == 0) break;
                tickets.AddRange(items.Select(x => (object)x!.DeepClone()));
                if (json is JsonArray || json["more"]?.GetValue<bool>() != true) break;
            }
            JsonNode Node(string json) => JsonNode.Parse(json)!;
            var document = new
            {
                exported = DateTimeOffset.UtcNow,
                account,
                activity,
                requests,
                support = tickets,
                purchases = Node(await Get<CommercePersonalData>().Export(member, ct)),
                learning = Node(await Get<LearningPersonalData>().Export(member, ct)),
                planning = Node(await Get<AdmissionsPersonalData>().Export(member, ct)),
                community = Node(await Get<PublishingPersonalData>().Export(member, ct)),
                studio = Node(await Get<StudioProjectsPersonalData>().Export(member, ct)),
                notifications = Node(await Get<NotificationsPersonalData>().Export(member, ct)),
                media = Node(await Get<MediaPersonalData>().Export(member, ct)),
                notIncluded = "Transcript files, saved shortlists and uploaded project files are encrypted or binary; download them from their own pages before deleting your account."
            };
            accounts.AuditTrail.Add(new(Guid.NewGuid(), member, "data-export", DateTimeOffset.UtcNow));
            await accounts.SaveChangesAsync(ct);
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(document, JsonSerializerOptions.Web), "application/json", "logicmaple-my-data.json");
        });

        group.MapPost("/delete", async (DeleteAccount input, ClaimsPrincipal user, HttpContext http, UserManager<Member> users,
            IServiceProvider services, RealtimeSignals signals, CancellationToken ct) =>
        {
            if (input.Confirm != "DELETE") return Results.Problem(statusCode: 400, title: "Type DELETE to confirm.");
            var member = (await users.GetUserAsync(user))!;
            var id = member.Id;
            if (await users.IsLockedOutAsync(member) || input.Password is null || !await users.CheckPasswordAsync(member, input.Password) ||
                member.TwoFactorEnabled && !await users.VerifyTwoFactorTokenAsync(member, users.Options.Tokens.AuthenticatorTokenProvider, input.Code ?? ""))
            {
                await users.AccessFailedAsync(member);
                return Results.Problem(statusCode: 400, title: "The password or code is not correct.");
            }
            if ((await users.GetRolesAsync(member)).Any(Access.Staff.Contains))
                return Results.Problem(statusCode: 409, title: "Staff accounts are removed by an administrator after their access is handed over.");
            T Get<T>() where T : notnull => services.GetRequiredService<T>();
            var open = await Get<StudioDb>().Database.SqlQuery<int>(
                $"""SELECT count(*)::int AS "Value" FROM studio.projects WHERE "Client" = {id} AND "Closed" IS NULL""").SingleAsync(ct);
            if (open > 0) return Results.Problem(statusCode: 409, title: "Close your open Studio projects first.");

            // Each step can safely run again, so a failure part way is finished by repeating the request.
            await Get<CommercePersonalData>().Erase(id, ct);
            await Get<LearningPersonalData>().Erase(id, ct);
            await Get<AdmissionsPersonalData>().Erase(id, ct);
            await Get<PublishingPersonalData>().Erase(id, ct);
            await Get<StudioProjectsPersonalData>().Erase(id, ct);
            await Get<NotificationsPersonalData>().Erase(id, ct);
            await Get<MediaPersonalData>().Erase(id, ct);

            var db = Get<AccountsDb>();
            await db.Sessions.Where(x => x.MemberId == id).ExecuteDeleteAsync(ct);
            await db.Grants.Where(x => x.MemberId == id).ExecuteDeleteAsync(ct);
            await db.Database.ExecuteSqlAsync($"""DELETE FROM accounts."Events" WHERE "MemberId" = {id}""", ct);
            await db.Database.ExecuteSqlAsync($"""DELETE FROM accounts."AspNetUserClaims" WHERE "UserId" = {id}""", ct);
            await db.Database.ExecuteSqlAsync($"""DELETE FROM accounts."AspNetUserLogins" WHERE "UserId" = {id}""", ct);
            await db.Database.ExecuteSqlAsync($"""DELETE FROM accounts."AspNetUserTokens" WHERE "UserId" = {id}""", ct);
            await db.Database.ExecuteSqlAsync($"""DELETE FROM accounts."AspNetUserRoles" WHERE "UserId" = {id}""", ct);
            var gone = $"deleted-{id:N}@deleted.invalid";
            (member.Email, member.UserName, member.NormalizedEmail, member.NormalizedUserName) = (gone, gone, gone.ToUpperInvariant(), gone.ToUpperInvariant());
            (member.PasswordHash, member.PhoneNumber, member.DisplayName) = (null, null, "Deleted account");
            (member.Analytics, member.Ai, member.TwoFactorEnabled, member.EmailConfirmed) = (false, false, false, false);
            (member.LockoutEnabled, member.LockoutEnd, member.SecurityStamp) = (true, DateTimeOffset.MaxValue, Guid.NewGuid().ToString("N"));
            db.DataRequests.Add(new()
            {
                Id = Guid.NewGuid(), Member = id, Kind = "deletion", State = "completed", Created = DateTimeOffset.UtcNow,
                Resolved = DateTimeOffset.UtcNow, Actor = id, Note = "Removed by the member."
            });
            db.AuditTrail.Add(new(Guid.NewGuid(), id, "account-deleted", DateTimeOffset.UtcNow));
            await db.DataRequests.Where(x => x.Member == id && x.State == "open")
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.State, "completed").SetProperty(r => r.Resolved, DateTimeOffset.UtcNow), ct);
            await db.SaveChangesAsync(ct);
            await signals.RevokeAsync(new(id, null));
            await http.SignOutAsync("account");
            return Results.NoContent();
        });
    }
}

/// <summary>Removes short-lived records daily. Business records and audit history are never touched here.</summary>
public sealed class PrivacyCleanup(IServiceScopeFactory scopes, int searchGapDays, ILogger<PrivacyCleanup> log) : BackgroundService
{
    public static async Task<int> Run(IServiceProvider services, int searchGapDays, CancellationToken ct)
    {
        var accounts = services.GetRequiredService<AccountsDb>();
        var now = DateTimeOffset.UtcNow;
        var before = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-searchGapDays);
        var removed = await accounts.Sessions.Where(x => x.Expires < now).ExecuteDeleteAsync(ct);
        removed += await accounts.SearchGaps.Where(x => x.Day < before).ExecuteDeleteAsync(ct);
        removed += await services.GetRequiredService<CommerceDb>().Database.ExecuteSqlAsync($"""
            DELETE FROM commerce.activation_codes WHERE "Expires" < {now};
            """, ct);
        removed += await services.GetRequiredService<CommerceDb>().Database.ExecuteSqlAsync($"""
            DELETE FROM commerce.quotes q WHERE q."Expires" < {now.AddDays(-1)} AND NOT EXISTS (SELECT 1 FROM commerce.orders o WHERE o."Id" = q."Id")
            """, ct);
        return removed;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await Run(scope.ServiceProvider, searchGapDays, stoppingToken);
                if (removed > 0) log.LogInformation("Privacy cleanup removed {Count} expired records", removed);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Privacy cleanup deferred ({Type})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromHours(23), stoppingToken);
        }
    }
}

using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Accounts.Infrastructure;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LogicMaple.Api;

// Origin is the public web address used in links. A missing webhook secret rejects every provider event.
public sealed record MailSettings(string Mode, Uri Origin, string? WebhookSecret);

internal sealed class DisabledMail : IMailTransport
{
    public bool Enabled => false;
    public Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken token) =>
        Task.FromResult(new MailResult(MailOutcome.Retry, "disabled"));
}

// Captures mail in the local Mailpit container. It is registered only in Development and Testing.
public sealed class MailpitMail(IConfiguration config) : IMailTransport
{
    public bool Enabled => true;

    public static MailMessage Compose(OutgoingMail mail)
    {
        var message = new MailMessage("updates@logicmaple.test", mail.Address)
        {
            Subject = mail.Content.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = mail.Content.Text,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        // Plain text comes first, so clients without HTML still show the whole message.
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(mail.Content.Html, Encoding.UTF8, "text/html"));
        message.Headers.Add("Message-ID", $"<{mail.Id:N}@logicmaple.test>");
        message.Headers.Add("List-Unsubscribe", $"<{mail.OneClick}>");
        message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        return message;
    }

    public async Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken token)
    {
        try
        {
            using var smtp = new SmtpClient(config["Notifications:Mail:Host"] ?? "mail", config.GetValue("Notifications:Mail:Port", 1025));
            using var message = Compose(mail);
            await smtp.SendMailAsync(message, token);
            return new(MailOutcome.Sent);
        }
        catch (SmtpFailedRecipientException error) { return Classify(error.StatusCode); }
        catch (SmtpException error) { return new(MailOutcome.Retry, error.StatusCode.ToString()); }
    }

    public static MailResult Classify(SmtpStatusCode code) =>
        code is SmtpStatusCode.MailboxUnavailable or SmtpStatusCode.MailboxNameNotAllowed or SmtpStatusCode.UserNotLocalTryAlternatePath
            ? new(MailOutcome.HardBounce, "bounce") : new(MailOutcome.Retry, code.ToString());
}

internal sealed class AccountAddresses(AccountsDb db) : IMailDirectory
{
    public Task<string?> AddressAsync(Guid member, CancellationToken token) =>
        db.Users.Where(m => m.Id == member && m.EmailConfirmed).Select(m => m.Email).SingleOrDefaultAsync(token);
}

internal sealed class MailLinks(MailSettings settings) : IMailLinks
{
    public string Page(string path) => new Uri(settings.Origin, path).AbsoluteUri;
    // The page token sits in the fragment, so it never reaches a server log. Opening the link changes nothing.
    public string Unsubscribe(string token) => Page("/unsubscribe") + "#" + token;
    public string OneClick(string token) => Page("/api/mail/unsubscribe/" + token);
}

// Records a durable notice, then signals open sockets with identifiers only.
public sealed class NoticePublisher(INoticeStore store, RealtimeSignals signals)
{
    public async Task<bool> PublishAsync(NoticeDraft draft, CancellationToken ct)
    {
        var result = await store.AnnounceAsync(draft, ct);
        if (result is { Fresh: true, Visible: true })
            await signals.NoticeAsync(draft.Member, new(1, result.Notice.Seq, result.Notice.Id, result.Notice.Kind));
        return result != null;
    }
}

public sealed class AlertFeeds(AdmissionAlerts admissions, ContentAlerts content, ProcessingAlerts processing, Newsroom news,
    FeedCursors cursors, NoticePublisher publisher, ILogger<AlertFeeds> logger)
{
    private static Guid Key(string change, Guid member) => ChangeKey.From($"{change}:{member:N}");

    private Task Admission(LogicMaple.Modules.Admissions.Application.AdmissionAlert a, CancellationToken ct) =>
        publisher.PublishAsync(new(a.Member, a.Kind, a.Detail.ToString(), Key(a.Change, a.Member), a.Title, a.Changes), ct);

    public IReadOnlyList<(string Name, Func<CancellationToken, Task> Run)> All =>
    [
        ("programmes", ct => cursors.RunAsync("programmes", async (since, token) =>
        {
            var skipped = await admissions.Programmes(since, Admission, token);
            if (skipped > 0) logger.LogWarning("{Count} shortlists could not be read for change alerts", skipped);
        }, ct)),
        ("deadlines", ct => cursors.RunAsync("deadlines", (since, token) => admissions.Deadlines(since, Admission, token), ct)),
        ("alarms", ct => admissions.Alarms(Admission, ct)),
        ("processing", ct => cursors.RunAsync("processing", (since, token) => processing.Read(since, (a, stop) =>
            publisher.PublishAsync(new(a.Owner, "processing-finished", a.Video.ToString(), Key(a.Change, a.Owner), a.Title, a.State), stop), token), ct)),
        ("content", async ct =>
        {
            await content.DiscoverVideos(ct);
            while (await content.SendNext((a, stop) => publisher.PublishAsync(new(a.Member, a.Kind + "-added", a.Detail.ToString(),
                Key(a.Change, a.Member), a.Title), stop), ct)) { }
        }),
        ("news", async ct => { while (await news.RunAsync(publisher.PublishAsync, ct)) { } })
    ];
}

// Each feed runs in its own scope, so one failing source never blocks the others.
internal sealed class AlertWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<AlertWorker> logger) : BackgroundService
{
    private static readonly string[] Feeds = ["programmes", "deadlines", "alarms", "processing", "content", "news"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Notifications:PollSeconds", 20), 1, 3600)));
        do
        {
            foreach (var name in Feeds)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<AlertFeeds>().All.Single(f => f.Name == name).Run(stoppingToken);
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Alert feed {Feed} deferred ({Type})", name, error.GetType().Name);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

internal sealed class MailWorker(IServiceScopeFactory scopes, ILogger<MailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<MailQueue>().SendNextAsync(stoppingToken)) continue;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Mail delivery deferred ({Type})", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}

public sealed record UnsubscribeRequest(string Token);
public sealed record MailTemplate(string Kind, string Topic);

internal static class CommunicationEndpoints
{
    public static void AddCommunication(this WebApplicationBuilder builder, string? connection)
    {
        var services = builder.Services;
        var local = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
        var section = builder.Configuration.GetSection("Notifications");
        var valid = Uri.TryCreate(section["PublicOrigin"], UriKind.Absolute, out var origin) && origin.UserInfo.Length == 0 &&
            origin.PathAndQuery == "/" && (origin.Scheme == "https" || local && origin.Scheme == "http");
        // No production provider is integrated. Every other mode, and any mode without a valid origin, stays off.
        var enabled = local && valid && section["Mail:Mode"] == "mailpit";
        services.AddSingleton(new MailSettings(enabled ? "mailpit" : "disabled", valid ? origin! : new Uri("https://localhost"),
            section["Mail:WebhookSecret"]));
        if (enabled) services.AddSingleton<IMailTransport, MailpitMail>();
        else services.AddSingleton<IMailTransport, DisabledMail>();
        services.AddSingleton<IMailLinks, MailLinks>();
        services.AddScoped<IMailDirectory, AccountAddresses>();
        services.AddScoped<ContactStore>();
        services.AddScoped<MailQueue>();
        services.AddScoped<Newsroom>();
        services.AddScoped<FeedCursors>();
        services.AddScoped<NoticePublisher>();
        services.AddScoped<AdmissionAlerts>();
        services.AddScoped<ContentAlerts>();
        services.AddScoped<ProcessingAlerts>();
        services.AddScoped<AlertFeeds>();
        if (string.IsNullOrWhiteSpace(connection) || builder.Environment.IsEnvironment("Testing")) return;
        services.AddHostedService<AlertWorker>();
        services.AddHostedService<MailWorker>();
    }

    private static Guid Me(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return await next(context); }
        catch (ArgumentException error) { return Results.Problem(statusCode: 400, title: error.Message); }
        catch (DbUpdateException) { return Results.Problem(statusCode: 409, title: "Reload the latest version before saving."); }
        catch (NpgsqlException) { return Results.Problem(statusCode: 503); }
    }

    public static void MapCommunication(this WebApplication app)
    {
        var self = app.MapGroup("/v1/notifications").RequireAuthorization().RequireRateLimiting("realtime")
            .WithMetadata(new RequestSizeLimitAttribute(8192));
        self.AddEndpointFilter(Guard);
        self.MapGet("/preferences", (ClaimsPrincipal user, ContactStore store, CancellationToken ct) => store.LoadAsync(Me(user), ct));
        self.MapPut("/preferences", (SaveContact input, ClaimsPrincipal user, ContactStore store, CancellationToken ct) =>
            store.SaveAsync(Me(user), input, ct));
        self.MapPost("/resume", async (ClaimsPrincipal user, ContactStore store, CancellationToken ct) =>
        {
            await store.ResumeAsync(Me(user), ct);
            return await store.LoadAsync(Me(user), ct);
        });
        self.MapGet("/deliveries", (int? page, ClaimsPrincipal user, ContactStore store, CancellationToken ct) =>
            store.HistoryAsync(Me(user), page ?? 0, ct));

        // The reply is the same for a valid and an unknown token.
        app.MapPost("/v1/notifications/unsubscribe", async (UnsubscribeRequest input, ContactStore store, CancellationToken ct) =>
        {
            await store.UnsubscribeAsync(input.Token, ct);
            return Results.NoContent();
        }).AddEndpointFilter(Guard).RequireRateLimiting("public-search").WithMetadata(new RequestSizeLimitAttribute(1024));

        // RFC 8058 one-click request from a mail provider. It has no cookie, and only POST has an effect.
        app.MapPost("/mail/unsubscribe/{token}", async (string token, ContactStore store, CancellationToken ct) =>
        {
            await store.UnsubscribeAsync(token, ct);
            return Results.Ok();
        }).AddEndpointFilter(Guard).RequireRateLimiting("public-search").WithMetadata(new RequestSizeLimitAttribute(1024)).ExcludeFromDescription();
        app.MapPost("/mail/events", Feedback).AddEndpointFilter(Guard).RequireRateLimiting("public-search")
            .WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();

        var admin = app.MapGroup("/v1/notifications/admin").RequireAuthorization().RequireRateLimiting("realtime")
            .WithMetadata(new RequestSizeLimitAttribute(8192));
        admin.AddEndpointFilter(async (context, next) =>
            Access.HasRole(context.HttpContext.User, "administrator") || Access.HasRole(context.HttpContext.User, "owner")
                ? await next(context) : Results.Forbid());
        admin.AddEndpointFilter(Guard);
        admin.MapGet("/log", (string? state, int? page, MailQueue queue, CancellationToken ct) => queue.LogAsync(state, page ?? 0, ct));
        admin.MapGet("/templates", () => NoticeKinds.All.Select(k => new MailTemplate(k, Topics.Of(k))).ToArray());
        admin.MapGet("/templates/{kind}", (string kind, string? language, IMailLinks links) =>
            NoticeKinds.All.Contains(kind) && language is null or "en" or "bn"
                ? Results.Ok(MailTemplates.Sample(kind, language ?? "en", links.Page)) : Results.NotFound()).Produces<MailPreview>();
        admin.MapGet("/news", (Newsroom news, CancellationToken ct) => news.RecentAsync(ct));
        admin.MapPost("/news/preview", (NewsDraft input, Newsroom news, CancellationToken ct) => news.PreviewAsync(input, ct));
        admin.MapPost("/news", async (NewsDraft input, ClaimsPrincipal user, Newsroom news, AccountsDb audit, CancellationToken ct) =>
        {
            if (await news.QueueAsync(input, Me(user), ct))
            {
                audit.Changes.Add(new(Guid.NewGuid(), Me(user), input.Id, "queue-news", "draft", input.English[..Math.Min(input.English.Length, 120)], DateTimeOffset.UtcNow));
                await audit.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Feedback(HttpRequest request, MailSettings settings, MailQueue queue, TimeProvider clock, CancellationToken ct)
    {
        if (settings.WebhookSecret is not { Length: >= 32 } secret) return Results.NotFound();
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ct);
        var stamp = request.Headers["X-Mail-Timestamp"].ToString();
        if (!long.TryParse(stamp, out var seconds) || Math.Abs(clock.GetUtcNow().ToUnixTimeSeconds() - seconds) > 300) return Results.Unauthorized();
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(stamp + "." + body));
        var given = new byte[32];
        if (Convert.FromHexString(request.Headers["X-Mail-Signature"].ToString(), given, out _, out var written) != System.Buffers.OperationStatus.Done ||
            written != 32 || !CryptographicOperations.FixedTimeEquals(expected, given)) return Results.Unauthorized();
        try
        {
            var input = JsonSerializer.Deserialize<MailFeedback>(body, JsonSerializerOptions.Web) ?? throw new ArgumentException("Missing mail event.");
            return await queue.FeedbackAsync(input, ct) ? Results.Ok() : Results.NotFound();
        }
        catch (JsonException) { return Results.BadRequest(); }
    }
}

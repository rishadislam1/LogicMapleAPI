using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LogicMaple.Api;
using LogicMaple.Modules.Admissions.Application;
using LogicMaple.Modules.Admissions.Domain;
using LogicMaple.Modules.Admissions.Infrastructure;
using LogicMaple.Modules.Directory.Application;
using LogicMaple.Modules.Directory.Domain;
using LogicMaple.Modules.Directory.Infrastructure;
using LogicMaple.Modules.Media.Application;
using LogicMaple.Modules.Media.Infrastructure;
using LogicMaple.Modules.Notifications.Application;
using LogicMaple.Modules.Notifications.Infrastructure;
using LogicMaple.Modules.Publishing.Application;
using LogicMaple.Modules.Publishing.Domain;
using LogicMaple.Modules.Publishing.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LogicMaple.Tests;

public sealed class CommunicationRules
{
    static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    static readonly ContactChoices Night = ContactChoices.Default with { Zone = "Asia/Dhaka", QuietFrom = new(22, 0), QuietTo = new(7, 0) };

    [Fact]
    public void QuietHoursFollowTheMembersZone()
    {
        // 23:30 in Dhaka is 17:30 UTC.
        Assert.Equal(At("2026-12-24T01:00Z"), MailSchedule.Next(Night, "programme-changed", At("2026-12-23T17:30Z")));
        Assert.Equal(At("2026-12-23T01:00Z"), MailSchedule.Next(Night, "programme-changed", At("2026-12-23T00:59Z")));
        Assert.Equal(At("2026-12-23T01:00Z"), MailSchedule.Next(Night, "programme-changed", At("2026-12-23T01:00Z")));
        Assert.Equal(At("2026-12-23T17:30Z"), MailSchedule.Next(Night with { Zone = "UTC" }, "programme-changed", At("2026-12-23T17:30Z")));
        var noon = Night with { QuietFrom = new(12, 0), QuietTo = new(14, 0) };
        Assert.Equal(At("2026-12-23T08:00Z"), MailSchedule.Next(noon, "deadline-alarm", At("2026-12-23T06:00Z")));
    }

    [Fact]
    public void ClockChangesKeepOneSensibleSendTime()
    {
        // Berlin skips 02:00-03:00 on 2026-03-29 and repeats it on 2026-10-25.
        var berlin = ContactChoices.Default with { Zone = "Europe/Berlin", QuietFrom = new(22, 0), QuietTo = new(2, 30) };
        Assert.Equal(At("2026-03-29T01:00Z"), MailSchedule.Next(berlin, "video-added", At("2026-03-29T00:30Z")));
        Assert.Equal(At("2026-10-25T00:30Z"), MailSchedule.Next(berlin, "video-added", At("2026-10-25T00:10Z")));
        Assert.Equal(At("2026-10-25T01:30Z"), MailSchedule.Next(berlin, "video-added", At("2026-10-25T01:10Z")));
        var daily = berlin with { QuietFrom = null, QuietTo = null, Cadence = "daily", DigestHour = 9 };
        Assert.Equal(At("2026-03-28T08:00Z"), MailSchedule.Next(daily, "video-added", At("2026-03-27T12:00Z")));
        Assert.Equal(At("2026-03-29T07:00Z"), MailSchedule.Next(daily, "video-added", At("2026-03-28T12:00Z")));
    }

    [Fact]
    public void DigestsUseLocalSlotsAndAlarmsSkipThem()
    {
        var weekly = ContactChoices.Default with { Zone = "Asia/Dhaka", Cadence = "weekly", DigestHour = 8 };
        // 2026-12-23 is a Wednesday. The next Monday is 2026-12-28.
        Assert.Equal(At("2026-12-28T02:00Z"), MailSchedule.Next(weekly, "programme-changed", At("2026-12-23T10:00Z")));
        Assert.Equal(At("2027-01-04T02:00Z"), MailSchedule.Next(weekly, "programme-changed", At("2026-12-28T02:00Z")));
        Assert.Equal(At("2026-12-23T10:00Z"), MailSchedule.Next(weekly, "deadline-alarm", At("2026-12-23T10:00Z")));
        var inside = Night with { Cadence = "daily", DigestHour = 23 };
        Assert.Equal(At("2026-12-24T01:00Z"), MailSchedule.Next(inside, "programme-changed", At("2026-12-23T10:00Z")));
    }

    [Fact]
    public void ChoicesRejectUnsafeValues()
    {
        ContactChoices.Default.Validate();
        foreach (var bad in new[]
        {
            Night with { Zone = "Mars/Base" }, Night with { QuietTo = null }, Night with { QuietTo = new(22, 0) }, Night with { Cadence = "hourly" },
            Night with { DigestHour = 24 }, Night with { Language = "fr" }, Night with { Email = ["marketing"] }, Night with { Email = ["news", "news"] },
            Night with { InboxOff = ["payments"] }, Night with { InboxOff = ["account"] }, Night with { Email = null! }
        }) Assert.Throws<ArgumentException>(bad.Validate);
        Assert.All(NoticeKinds.All, k => Assert.Contains(Topics.Of(k), Topics.All));
        var draft = new NewsDraft(Guid.NewGuid(), "Hello", "হ্যালো", "/articles/en/welcome");
        draft.Validate();
        foreach (var path in new[] { "/me/orders", "/admin", "//evil.test", "https://evil.test", "/articles?x=1", "/compare/abc", "/articles/../me", "/unsubscribe" })
            Assert.Throws<ArgumentException>((draft with { Path = path }).Validate);
    }

    [Fact]
    public void MailStaysReadableWithoutImagesOrHtml()
    {
        static string Page(string path) => "https://example.test" + path;
        // Optional export for the browser check in tests/communication.mjs.
        var samples = Environment.GetEnvironmentVariable("MAIL_SAMPLES");
        foreach (var language in new[] { "en", "bn" })
            foreach (var kind in NoticeKinds.All)
            {
                var mail = MailTemplates.Sample(kind, language, Page);
                if (samples != null)
                {
                    System.IO.File.WriteAllText(System.IO.Path.Combine(samples, $"{kind}-{language}.html"), mail.Html);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(samples, $"{kind}-{language}.txt"), mail.Text);
                }
                foreach (var forbidden in new[] { "<img", "url(", "<script", "background-image", "cid:", "http://" })
                    Assert.DoesNotContain(forbidden, mail.Html, StringComparison.OrdinalIgnoreCase);
                Assert.Contains($"lang=\"{language}\"", mail.Html);
                Assert.Contains(mail.Subject, mail.Text);
                Assert.DoesNotContain("<", mail.Text);
                // Every link in the HTML part is also present as text.
                foreach (var link in mail.Html.Split("href=\"").Skip(1).Select(x => WebUtility.HtmlDecode(x[..x.IndexOf('"')])))
                    Assert.Contains(link, mail.Text);
                Assert.Equal(language == "bn", mail.Subject.Any(c => c is >= '\u0980' and <= '\u09FF'));
            }
        NoticeView Item(string kind, string title, string changes) => new(Guid.NewGuid(), 1, kind, Guid.NewGuid().ToString(), DateTimeOffset.UtcNow, false, title, changes);
        var digest = MailTemplates.Render([Item("programme-changed", "<b>Physics</b> & more", "fees,deadlines,unknown"), Item("video-added", "Shapes", "")],
            "en", Page, Page("/unsubscribe#abc"), 3);
        Assert.Equal("5 updates from LogicMaple", digest.Subject);
        Assert.Contains("fees, intakes and deadlines\n", digest.Text);
        Assert.Contains("3 more in your inbox", digest.Text);
        Assert.Contains("&lt;b&gt;Physics&lt;/b&gt; &amp; more", digest.Html);
        Assert.DoesNotContain("<b>Physics", digest.Html);

        using var message = MailpitMail.Compose(new(Guid.NewGuid(), "reader@example.test", digest, Page("/api/mail/unsubscribe/abc")));
        Assert.Equal((digest.Text, false), (message.Body, message.IsBodyHtml));
        Assert.Equal("text/html", Assert.Single(message.AlternateViews).ContentType.MediaType);
        Assert.Equal("List-Unsubscribe=One-Click", message.Headers["List-Unsubscribe-Post"]);
        Assert.Equal(MailOutcome.HardBounce, MailpitMail.Classify(SmtpStatusCode.MailboxUnavailable).Outcome);
        Assert.Equal(MailOutcome.Retry, MailpitMail.Classify(SmtpStatusCode.MailboxBusy).Outcome);
    }

    [Fact]
    public void DeadlineSummariesAndCutoffs()
    {
        var round = new CalendarRound("Science", "DE", 2027, "Round one", "estimated", null, new(2027, 1, 15), null, null, "Europe/Berlin",
            "January", new("https://example.test/"), new(2026, 1, 1), null, null, "Submit");
        Assert.Empty(ChangeSummary.Deadline(round, round with { CheckedOn = new(2026, 2, 1) }));
        Assert.Equal(["status", "date"], ChangeSummary.Deadline(round, round with { Status = "confirmed", Hour = new(17, 0) }));
        Assert.Equal(["cancelled"], ChangeSummary.Deadline(round, round with { Status = "cancelled" }));
        Assert.Equal(At("2027-01-14T23:00Z"), ChangeSummary.Cutoff(round, null));
        Assert.Null(ChangeSummary.Cutoff(round with { Status = "cancelled" }, null));
        var cutoff = At("2027-01-15T12:00Z");
        Assert.Equal([null, 7, 7, 1, null], new[] { "2027-01-08T11:59Z", "2027-01-08T12:00Z", "2027-01-14T11:59Z", "2027-01-14T12:00Z", "2027-01-15T12:00Z" }
            .Select(x => ChangeSummary.AlarmDays(cutoff, At(x))));
    }
}

public sealed partial class DirectoryPostgresTests
{
    private static readonly string HookSecret = Guid.NewGuid().ToString("N");

    private sealed class MailStub : IMailTransport
    {
        public readonly ConcurrentQueue<OutgoingMail> Sent = new();
        public Func<OutgoingMail, MailResult> Reply = _ => new(MailOutcome.Sent);
        public bool Enabled { get; set; } = true;
        public Task<MailResult> SendAsync(OutgoingMail mail, CancellationToken token)
        {
            Sent.Enqueue(mail);
            return Task.FromResult(Reply(mail));
        }
    }

    private static WebApplication MailApp(string connection, IMailTransport mail, TimeProvider clock) =>
        Api.Program.CreateApp(["--environment", "Testing", "--ConnectionStrings:Postgres", connection, "--Realtime:RelayMilliseconds", "50",
            "--Notifications:PublicOrigin", "https://example.test", "--Notifications:Mail:WebhookSecret", HookSecret],
            h => h.UseTestServer().ConfigureServices(s => s.AddSingleton(mail).AddSingleton(clock)));

    private static async Task<T> With<T>(WebApplication app, Func<IServiceProvider, Task<T>> run)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await run(scope.ServiceProvider);
    }

    private static Task<Announcement?> Announce(WebApplication app, NoticeDraft draft) =>
        With(app, s => s.GetRequiredService<INoticeStore>().AnnounceAsync(draft, default));

    private static async Task Drain(WebApplication app)
    {
        while (await With(app, s => s.GetRequiredService<MailQueue>().SendNextAsync(default))) { }
    }

    private static async Task Opt(WebApplication app, Guid member, Func<ContactChoices, ContactChoices> change) => await With(app, async s =>
    {
        var store = s.GetRequiredService<ContactStore>();
        var current = await store.LoadAsync(member, default);
        return await store.SaveAsync(member, new(current.Revision, change(current.Choices)), default);
    });

    private static Task<MailLog> Log(WebApplication app) => With(app, s => s.GetRequiredService<MailQueue>().LogAsync(null, 0, default));

    [PostgreSqlFact]
    public Task CommunicationSendsOncePerChange() => WithDatabaseAsync(async (_, connection) =>
    {
        var mail = new MailStub();
        var clock = new MediaClock { Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero) };
        await using var app = MailApp(connection, mail, clock);
        await MigrateAll(app);
        await using (var scope = app.Services.CreateAsyncScope())
            Assert.False(scope.ServiceProvider.GetRequiredService<NotificationsDb>().Database.HasPendingModelChanges());
        await Member(app, "once38@example.test");
        var me = await With(app, s => s.GetRequiredService<LogicMaple.Modules.Accounts.Infrastructure.AccountsDb>().Users.Select(u => u.Id).SingleAsync());
        NoticeDraft Draft(string change, string kind = "programme-changed") => new(me, kind, Guid.NewGuid().ToString(), ChangeKey.From(change + me), "Physics", "fees");

        // Email is opt-in, so nothing is scheduled by default.
        Assert.True((await Announce(app, Draft("default")))!.Visible);
        await Drain(app);
        Assert.Empty(mail.Sent);

        await Opt(app, me, c => c with { Email = ["programmes", "deadlines"] });
        var same = Draft("one");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Announce(app, same)));
        Assert.Single(results, r => r!.Fresh);
        Assert.Single(results.Select(r => r!.Notice.Id).Distinct());
        await Task.WhenAll(Drain(app), Drain(app), Drain(app));
        var sent = Assert.Single(mail.Sent);
        Assert.Equal("once38@example.test", sent.Address);
        Assert.False((await Announce(app, same))!.Fresh);
        await Drain(app);
        Assert.Single(mail.Sent);

        // A digest groups changes into one message. An alarm goes out at once.
        mail.Sent.Clear();
        await Opt(app, me, c => c with { Cadence = "daily", DigestHour = 9, Zone = "Asia/Dhaka" });
        foreach (var change in new[] { "a", "b", "c" }) await Announce(app, Draft(change));
        await Announce(app, Draft("alarm", "deadline-alarm"));
        await Drain(app);
        Assert.Contains("deadline is close", Assert.Single(mail.Sent).Content.Subject);
        clock.Now = new(2026, 12, 24, 2, 59, 0, TimeSpan.Zero);
        await Drain(app);
        Assert.Single(mail.Sent);
        clock.Now = clock.Now.AddMinutes(1);
        await Drain(app);
        Assert.Equal("3 updates from LogicMaple", mail.Sent.Last().Content.Subject);

        // Quiet hours chosen after scheduling still hold the message, and held messages merge.
        mail.Sent.Clear();
        await Opt(app, me, c => c with { Cadence = "instant" });
        await Announce(app, Draft("late-1"));
        clock.Now = clock.Now.AddMinutes(1);
        await Announce(app, Draft("late-2"));
        await Opt(app, me, c => c with { QuietFrom = new(8, 0), QuietTo = new(12, 0) });
        await Drain(app);
        Assert.Empty(mail.Sent);
        clock.Now = new(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
        await Drain(app);
        Assert.Equal("2 updates from LogicMaple", Assert.Single(mail.Sent).Content.Subject);

        // Temporary failures retry with a limit. An interrupted send is never repeated.
        mail.Sent.Clear();
        mail.Reply = _ => new(MailOutcome.Retry, "busy");
        await Announce(app, Draft("retry"));
        for (var i = 0; i < 8; i++) { await Drain(app); clock.Now = clock.Now.AddHours(3); if (clock.Now.Hour is >= 2 and < 6) clock.Now = clock.Now.AddHours(4); }
        Assert.Equal(5, mail.Sent.Count);
        Assert.Equal(("failed", "busy"), ((await Log(app)).Items.Select(i => (i.Mail.State, i.Mail.Reason!)).First()));
        mail.Reply = _ => throw new InvalidOperationException("crash");
        await Announce(app, Draft("crash"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Drain(app));
        mail.Reply = _ => new(MailOutcome.Sent);
        mail.Sent.Clear();
        clock.Now = clock.Now.AddMinutes(11);
        await Drain(app);
        Assert.Empty(mail.Sent);
        Assert.Contains((await Log(app)).Items, i => i.Mail is { State: "failed", Reason: "interrupted" });

        // Rollback removes only what the earlier schema cannot hold.
        await using var last = app.Services.CreateAsyncScope();
        var db = last.ServiceProvider.GetRequiredService<NotificationsDb>();
        await Announce(app, new(me, "order-receipt", Guid.NewGuid().ToString(), Guid.NewGuid()));
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261223012818_StudyReminders");
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM notifications.\"Notices\"").SingleAsync());
        await migrator.MigrateAsync();
        Assert.Equal("order-receipt", (await db.Notices.SingleAsync()).Kind);
    });

    [PostgreSqlFact]
    public Task CommunicationHonoursBouncesAndOptOut() => WithDatabaseAsync(async (_, connection) =>
    {
        var mail = new MailStub();
        var clock = new MediaClock();
        await using var app = MailApp(connection, mail, clock);
        await MigrateAll(app);
        await app.StartAsync();
        const string root = "v1/notifications";
        var reader = new Visitor(app);
        var other = new Visitor(app);
        await Member(app, "bounce38@example.test");
        await Member(app, "other38@example.test");
        await reader.SignIn("bounce38@example.test");
        await other.SignIn("other38@example.test");
        using var anonymous = app.GetTestClient();
        Task<Announcement?> Tell(Visitor who)
        {
            clock.Now = clock.Now.AddSeconds(1);
            return Announce(app, new(who.Id, "programme-changed", Guid.NewGuid().ToString(), Guid.NewGuid(), "Physics", "fees"));
        }
        async Task<ContactSettings> Settings(Visitor who) => (await (await who.Get(root + "/preferences")).Content.ReadFromJsonAsync<ContactSettings>())!;
        async Task Enable(Visitor who)
        {
            var now = await Settings(who);
            (await who.Put(root + "/preferences", new SaveContact(now.Revision, now.Choices with { Email = ["programmes"] }))).EnsureSuccessStatusCode();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(root + "/preferences")).StatusCode);
        Assert.Empty((await Settings(reader)).Choices.Email);
        await Enable(reader);
        await Enable(other);
        Assert.Equal(HttpStatusCode.Conflict, (await reader.Put(root + "/preferences", new SaveContact(0, ContactChoices.Default))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reader.Put(root + "/preferences", new SaveContact(1, ContactChoices.Default with { InboxOff = ["payments"] }))).StatusCode);

        // A rejected mailbox stops later mail for that member only.
        mail.Reply = m => m.Address.StartsWith("bounce") ? new(MailOutcome.HardBounce, "bounce") : new(MailOutcome.Sent);
        await Tell(reader);
        await Tell(other);
        await Drain(app);
        Assert.Equal(2, mail.Sent.Count);
        Assert.Equal("bounce", (await Settings(reader)).Suppressed);
        Assert.True((await Tell(reader))!.Visible);
        await Tell(other);
        await Drain(app);
        Assert.Equal(3, mail.Sent.Count);
        Assert.Null((await Settings(other)).Suppressed);
        (await reader.Post(root + "/resume", new { })).EnsureSuccessStatusCode();
        mail.Reply = _ => new(MailOutcome.Sent);
        await Tell(reader);
        await Drain(app);
        Assert.Equal(4, mail.Sent.Count);

        // Provider feedback needs a fresh, valid signature. Replays are harmless.
        var target = mail.Sent.Last().Id;
        async Task<HttpStatusCode> Hook(object body, string? secret = null, int age = 0, string? tamper = null)
        {
            var text = JsonSerializer.Serialize(body, JsonSerializerOptions.Web);
            var stamp = clock.Now.AddSeconds(-age).ToUnixTimeSeconds().ToString();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mail/events") { Content = new StringContent(tamper ?? text, Encoding.UTF8, "application/json") };
            request.Headers.Add("X-Mail-Timestamp", stamp);
            request.Headers.Add("X-Mail-Signature", Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? HookSecret), Encoding.UTF8.GetBytes(stamp + "." + text))));
            return (await anonymous.SendAsync(request)).StatusCode;
        }
        var complaint = new MailFeedback(target, "complaint");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/mail/events", complaint)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Hook(complaint, "wrong-secret-wrong-secret-wrong-secret"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Hook(complaint, age: 600));
        Assert.Equal(HttpStatusCode.Unauthorized, await Hook(complaint, tamper: "{}"));
        Assert.Null((await Settings(reader)).Suppressed);
        Assert.Equal(HttpStatusCode.NotFound, await Hook(new MailFeedback(Guid.NewGuid(), "bounce")));
        Assert.Equal(HttpStatusCode.BadRequest, await Hook(new MailFeedback(target, "opened")));
        Assert.Equal(HttpStatusCode.OK, await Hook(new MailFeedback(target, "soft-bounce")));
        Assert.Null((await Settings(reader)).Suppressed);
        await Tell(reader);
        Assert.Equal(HttpStatusCode.OK, await Hook(complaint));
        Assert.Equal(HttpStatusCode.OK, await Hook(complaint));
        await Drain(app);
        Assert.Equal(4, mail.Sent.Count);
        Assert.Equal("complaint", (await Settings(reader)).Suppressed);

        // Opening a one-click link does nothing. Posting it stops queued and future mail without a session.
        var link = mail.Sent.First(m => m.Address.StartsWith("other")).OneClick.Replace("https://example.test/api", "");
        await Tell(other);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await anonymous.GetAsync(link)).StatusCode);
        Assert.Equal(["programmes"], (await Settings(other)).Choices.Email);
        foreach (var path in new[] { "/mail/unsubscribe/" + new string('0', 48), link, link })
            (await anonymous.PostAsync(path, new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]))).EnsureSuccessStatusCode();
        await Tell(other);
        await Drain(app);
        Assert.Equal(4, mail.Sent.Count);
        Assert.Empty((await Settings(other)).Choices.Email);
        var history = (await (await other.Get(root + "/deliveries")).Content.ReadFromJsonAsync<MailRecordPage>())!;
        Assert.Equal(["cancelled", "sent", "sent"], history.Items.Select(i => i.State));
        Assert.Equal("opted-out", history.Items[0].Reason);

        // The page variant takes the same token from the fragment and needs the CSRF header.
        await Enable(other);
        var guest = new Visitor(app);
        var token = link.Split('/').Last();
        Assert.Equal(HttpStatusCode.Forbidden, (await anonymous.PostAsJsonAsync("/" + root + "/unsubscribe", new UnsubscribeRequest(token))).StatusCode);
        Assert.Equal(["programmes"], (await Settings(other)).Choices.Email);
        (await other.Post(root + "/unsubscribe", new UnsubscribeRequest(token))).EnsureSuccessStatusCode();
        Assert.Empty((await Settings(other)).Choices.Email);

        // Email that is not configured is never queued for later.
        await Enable(other);
        mail.Enabled = false;
        await Tell(other);
        mail.Enabled = true;
        await Drain(app);
        Assert.Equal(4, mail.Sent.Count);
    });

    [PostgreSqlFact]
    public Task CommunicationInboxAndAdministration() => WithDatabaseAsync(async (_, connection) =>
    {
        var mail = new MailStub();
        await using var app = MailApp(connection, mail, new MediaClock());
        await MigrateAll(app);
        await app.StartAsync();
        const string root = "v1/notifications";
        async Task<Visitor> User(string name, string? role = null)
        {
            var visitor = new Visitor(app);
            await visitor.SignIn(name + "38@example.test", await Member(app, name + "38@example.test", role));
            return visitor;
        }
        var alice = await User("alice");
        var bob = await User("bob");
        var editor = await User("editor", "editor");
        var admin = await User("admin", "administrator");
        Task Publish(Visitor who, string kind, string title = "") => With(app, s => s.GetRequiredService<NoticePublisher>()
            .PublishAsync(new(who.Id, kind, Guid.NewGuid().ToString(), Guid.NewGuid(), title), default));

        // A signal carries identifiers only. Notices missed while offline are recovered over HTTP.
        var live = new ConcurrentQueue<NoticeSignal>();
        var raw = new ConcurrentQueue<JsonElement>();
        await using (var hub = alice.Hub("/hubs/notifications"))
        {
            hub.On<JsonElement>("Notice", raw.Enqueue);
            await hub.StartAsync();
            await Publish(alice, "order-receipt");
            await Publish(bob, "order-receipt");
            await Eventually(() => raw.Count == 1, "receipt signal");
            Assert.Equal(["id", "kind", "seq", "v"], raw.Single().EnumerateObject().Select(p => p.Name).Order());
        }
        var seen = (await alice.Notices()).Latest;
        await Publish(alice, "programme-changed", "Physics");
        await Publish(alice, "video-added", "Shapes");
        Assert.Single(raw);
        await using (var again = alice.Hub("/hubs/notifications"))
        {
            await again.StartAsync();
            var missed = await alice.Notices(seen);
            Assert.Equal(["Shapes", "Physics"], missed.Items.Select(n => n.Title));
            Assert.Equal(3, missed.Unread);
        }

        async Task<NoticePage> Page(string query) => (await (await alice.Get(root + query)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<NoticePage>())!;
        Assert.Equal("Physics", Assert.Single((await Page("?topic=programmes")).Items).Title);
        var first = await Page("?limit=2");
        Assert.True(first.More);
        var rest = await Page("?limit=2&before=" + first.Items[^1].Seq);
        Assert.False(rest.More);
        Assert.Equal("order-receipt", Assert.Single(rest.Items).Kind);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.Post($"{root}/{first.Items[0].Id}/read", new { })).StatusCode);
        (await alice.Post($"{root}/{first.Items[0].Id}/read", new { })).EnsureSuccessStatusCode();
        Assert.Equal(2, (await Page("?unread=true")).Items.Length);
        foreach (var bad in new[] { "?topic=everything", "?before=0", "?limit=51" })
            Assert.Equal(HttpStatusCode.BadRequest, (await alice.Get(root + bad)).StatusCode);

        // Turning a topic off hides it. Email-only topics stay out of the inbox and its counts.
        await Opt(app, alice.Id, c => c with { InboxOff = ["news", "videos", "programmes"], Email = ["programmes"] });
        await Publish(alice, "video-added", "Hidden");
        await Publish(alice, "programme-changed", "Mail only");
        Assert.Equal(3, (await Page("")).Items.Length);
        Assert.Equal(2, (await Page("")).Unread);
        await Drain(app);
        Assert.Contains("Mail only", Assert.Single(mail.Sent).Content.Text);

        // Administration requires the role on every route.
        var draft = new NewsDraft(Guid.NewGuid(), "New guides", "নতুন গাইড", "/articles");
        foreach (var visitor in new[] { alice, editor })
        {
            foreach (var path in new[] { "/admin/log", "/admin/templates", "/admin/templates/news", "/admin/news" })
                Assert.Equal(HttpStatusCode.Forbidden, (await visitor.Get(root + path)).StatusCode);
            foreach (var path in new[] { "/admin/news", "/admin/news/preview" })
                Assert.Equal(HttpStatusCode.Forbidden, (await visitor.Post(root + path, draft)).StatusCode);
        }
        var log = await (await admin.Get(root + "/admin/log?state=sent")).EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        Assert.Contains(alice.Id.ToString(), log);
        Assert.DoesNotContain("@", log);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Get(root + "/admin/log?state=opened")).StatusCode);
        Assert.Equal(NoticeKinds.All.Length, (await (await admin.Get(root + "/admin/templates")).Content.ReadFromJsonAsync<MailTemplate[]>())!.Length);
        Assert.Contains("প্রোগ্রাম", (await (await admin.Get(root + "/admin/templates/programme-changed?language=bn")).Content.ReadFromJsonAsync<MailPreview>())!.Text);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.Get(root + "/admin/templates/unknown")).StatusCode);

        // News reaches consenting members once, in their own language.
        await Opt(app, bob.Id, c => c with { InboxOff = [], Language = "bn" });
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.Post(root + "/admin/news/preview", draft with { Path = "/me/orders" })).StatusCode);
        var preview = (await (await admin.Post(root + "/admin/news/preview", draft)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<NewsPreview>())!;
        Assert.Equal((1, 0), (preview.Audience, preview.EmailAudience));
        for (var i = 0; i < 2; i++) (await admin.Post(root + "/admin/news", draft)).EnsureSuccessStatusCode();
        for (var i = 0; i < 2; i++) await Feed(app, "news");
        var news = Assert.Single((await bob.Notices()).Items, n => n.Kind == "news");
        Assert.Equal(("নতুন গাইড", "/articles"), (news.Title, news.Detail));
        Assert.DoesNotContain((await alice.Notices()).Items, n => n.Kind == "news");
        Assert.Equal(("sent", 1), Assert.Single((await (await admin.Get(root + "/admin/news")).Content.ReadFromJsonAsync<NewsEntry[]>())!) is var entry ? (entry.State, entry.Reached) : default);
        Assert.Equal(1, await With(app, s => s.GetRequiredService<LogicMaple.Modules.Accounts.Infrastructure.AccountsDb>().Changes.CountAsync(c => c.Action == "queue-news")));
    });

    private static Task<bool> Feed(WebApplication app, string name) => With(app, async s =>
    {
        await s.GetRequiredService<AlertFeeds>().All.Single(f => f.Name == name).Run(default);
        return true;
    });

    [PostgreSqlFact]
    public Task CommunicationFeedsFollowSavedItems() => WithDatabaseAsync(async (directory, connection) =>
    {
        var clock = new MediaClock();
        await using var app = MailApp(connection, new MailStub(), clock);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<AdmissionsDb>().Database.MigrateAsync();
        Guid saver = Guid.NewGuid(), bystander = Guid.NewGuid();
        async Task<NoticeView[]> Inbox(Guid member) => (await With(app, s => s.GetRequiredService<INoticeStore>().PageAsync(member, new(Limit: 50), default))).Items;
        async Task Twice(string feed) { for (var i = 0; i < 2; i++) await Feed(app, feed); }

        var store = new CatalogueStore(directory, TimeProvider.System);
        var evidence = new DirectoryEvidence("https://official.example.test", new(2025, 1, 1), "Synthetic evidence");
        await store.SaveDestination("ZX", new("ZX", "Test destination", "ZX", new([new("en", "Test destination")], "Test", "Test", "Test", [], [], [], evidence), 0, "verified"), true, null, default);
        var institution = (await store.SaveInstitution(null, new("ZX", new([new("en", "Synthetic university")], "Public", [], [], [], [], evidence), 0, "verified"), true, null, default))!;
        var catalogue = services.GetRequiredService<ProgrammeCatalogue>();
        var department = await catalogue.AddDepartment(new(institution.Id, "Science"), default);
        var official = new Evidence(new Uri("https://admissions.example.test"), new(2025, 1, 1));
        var draft = new ProgrammeDraft("Physics", 2026, DegreeLevel.Master, Modality.OnCampus, 24, "en", new(120, "ECTS"), new("053", "Physics"), official,
            [], [new("all", "All")], [new("Tuition", 100, "EUR", "per year", "all", official)], [], [],
            [new(Guid.NewGuid(), "Main", [new(Guid.NewGuid(), "First", "all", official.OfficialSource, new("Rolling", true, null, null, null, null), false, official)], null)]);
        var revision = 0;
        Guid? id = null;
        async Task Save(string action, ProgrammeDraft next)
        {
            await using var edit = app.Services.CreateAsyncScope();
            id = (await edit.ServiceProvider.GetRequiredService<ProgrammeCatalogue>().Save(id, new(department.Id, revision++, action, next), true, null, default))!.Programme.Id;
        }
        await Twice("programmes");
        await Save("publish", draft);
        var shortlists = services.GetRequiredService<ShortlistStore>();
        await shortlists.Save(saver, new(Shortlist.Empty with { Choices = [new(new("programmes", id!.Value.ToString("D")), "private note")] }, null), default);
        await shortlists.Save(bystander, new(Shortlist.Empty with { Choices = [new(new("countries", "FR"), null)] }, null), default);
        await Twice("programmes");
        Assert.Empty(await Inbox(saver));

        await Save("draft", draft with { Title = "Unpublished" });
        var checkedAgain = official with { CheckedOn = new(2025, 6, 1) };
        await Save("publish", draft with { Source = checkedAgain, Fees = [draft.Fees[0] with { Source = checkedAgain }] });
        await Twice("programmes");
        Assert.Empty(await Inbox(saver));

        await Save("publish", draft with { Fees = [draft.Fees[0] with { Amount = 120 }] });
        await Twice("programmes");
        var change = Assert.Single(await Inbox(saver));
        Assert.Equal(("programme-changed", id.ToString(), "Physics", "fees"), (change.Kind, change.Detail, change.Title, change.Changes));
        await Save("archive", draft);
        await Save("publish", draft with { Fees = [draft.Fees[0] with { Amount = 120 }] });
        await Twice("programmes");
        Assert.Equal(["available", "archived", "fees"], (await Inbox(saver)).Select(n => n.Changes));
        Assert.DoesNotContain("private note", JsonSerializer.Serialize(await Inbox(saver)));
        Assert.Empty(await Inbox(bystander));

        // Tracked deadlines: one alert per revision, one alarm per cutoff and threshold.
        var calendar = services.GetRequiredService<CalendarStore>();
        var soon = DateOnly.FromDateTime(clock.Now.UtcDateTime).AddDays(20);
        var round = new CalendarRound("Science", "DE", soon.Year, "Round one", "estimated", null, soon, null, null, "Europe/Berlin", "Wording",
            new("https://example.test/"), new(2026, 1, 1), null, null, "Submit");
        var call = await calendar.Publish(new(null, 0, round), saver, default);
        await calendar.Watch(bystander, call, 1, default);
        await Twice("deadlines");
        await Twice("alarms");
        Assert.Empty(await Inbox(bystander));
        await calendar.Publish(new(call, 1, round with { Status = "confirmed", Hour = new(12, 0) }), saver, default);
        await Twice("deadlines");
        Assert.Equal(("deadline-changed", "status,date"), Assert.Single(await Inbox(bystander)) is var moved ? (moved.Kind, moved.Changes) : default);
        clock.Now = new DateTimeOffset(soon.ToDateTime(new(11, 0)), TimeSpan.Zero).AddDays(-6);
        await Twice("alarms");
        clock.Now = clock.Now.AddDays(5);
        await Twice("alarms");
        clock.Now = clock.Now.AddDays(3);
        await Twice("alarms");
        Assert.Equal(["due-1", "due-7", "status,date"], (await Inbox(bystander)).Select(n => n.Changes));
        Assert.Contains("12:00 Europe/Berlin", (await Inbox(bystander))[0].Title);
        Assert.Equal(3, (await Inbox(saver)).Length);
    });

    [PostgreSqlFact]
    public Task CommunicationFeedsFollowContent() => WithDatabaseAsync(async (_, connection) =>
    {
        var clock = new MediaClock();
        await using var app = MailApp(connection, new MailStub(), clock);
        await MigrateAll(app);
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var publishing = services.GetRequiredService<PublishingDb>();
        await publishing.Database.MigrateAsync();
        Assert.False(publishing.Database.HasPendingModelChanges());
        await services.GetRequiredService<MediaDb>().Database.MigrateAsync();
        Guid fan = Guid.NewGuid(), stranger = Guid.NewGuid(), staff = Guid.NewGuid();
        async Task<NoticeView[]> Inbox(Guid member) => (await With(app, s => s.GetRequiredService<INoticeStore>().PageAsync(member, new(Limit: 50), default))).Items;
        async Task Twice(string feed) { for (var i = 0; i < 2; i++) await Feed(app, feed); }

        // Tutorial readers hear about a new visible chapter once.
        Task<BookEdition> Edit(SaveBook input) => With(app, s => s.GetRequiredService<TutorialStore>().Save(input, staff, true, default));
        var link = await With(app, s => s.GetRequiredService<TutorialStore>().List(true, true, "literacy", 0, default));
        var book = await With(app, s => s.GetRequiredService<TutorialStore>().Read(link.Items.Single().Id, true, default));
        var page = book.Book.Parts[0].Chapters[0].Pages[0];
        await With(app, s => s.GetRequiredService<ReadingStore>().Save(fan, new(fan, 0, "visit", new($"/tutorials/{book.Id}/{page.Id}", page.Title, 0, "", []), null), default));
        var added = book.Book.Parts[0].Chapters[0] with { Id = Guid.NewGuid(), Title = "Fresh chapter", Visible = false, Pages = [page with { Id = Guid.NewGuid() }] };
        Tutorial With2(Chapter chapter) => book.Book with { Parts = [book.Book.Parts[0] with { Chapters = [.. book.Book.Parts[0].Chapters, chapter] }, .. book.Book.Parts.Skip(1)] };
        await Edit(new(book.Id, 1, "publish", With2(added)));
        await Twice("content");
        Assert.Empty(await Inbox(fan));
        await Edit(new(book.Id, 2, "publish", With2(added with { Visible = true })));
        await Edit(new(book.Id, 3, "publish", With2(added)));
        await Edit(new(book.Id, 4, "publish", With2(added with { Visible = true })));
        await Twice("content");
        var chapter = Assert.Single(await Inbox(fan));
        Assert.Equal(("chapter-added", book.Id.ToString()), (chapter.Kind, chapter.Detail));
        Assert.EndsWith("Fresh chapter", chapter.Title);

        // Channel followers hear about a scheduled video on its release date.
        var today = DateOnly.FromDateTime(clock.Now.UtcDateTime);
        var channel = new HubChannel(Guid.NewGuid(), "Design", true);
        HubVideo Video(string title, DateOnly released) => new(Guid.NewGuid(), channel.Id, title, "Art", "Lines", 90, released, Guid.NewGuid(), null, "Example_123", true, true, false);
        var next = Video("Tomorrow", today.AddDays(1));
        var hub = services.GetRequiredService<HubStore>();
        await hub.Publish(staff, new(0, new([channel], [Video("Archive", today.AddDays(-60)), next, Video("Broken", today) with { Broken = true }], [])), default);
        await hub.Change(fan, new(0, "follow", channel.Id), default);
        await Twice("content");
        Assert.Single(await Inbox(fan));
        clock.Now = clock.Now.AddDays(1);
        await Twice("content");
        Assert.Equal(("video-added", "Tomorrow", next.Id.ToString()), (await Inbox(fan))[0] is var video ? (video.Kind, video.Title, video.Detail) : default);
        Assert.Equal(2, (await Inbox(fan)).Length);
        Assert.Empty(await Inbox(stranger));

        // The uploader hears once when processing ends.
        await Feed(app, "processing");
        var media = services.GetRequiredService<MediaDb>();
        var info = JsonSerializer.Serialize(new OwnedVideo("Lecture", 12, null, "en", 0, [new(0, 3, "Caption")], [new(0, "Start")], true));
        await media.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO media.videos ("Id", "Owner", "Metadata", "Size", "Offset", "State", "Attempts", "Changed")
            VALUES ({Guid.NewGuid()}, {staff}, {info}, 12, 12, 'failed', 1, {clock.Now}), ({Guid.NewGuid()}, {staff}, {info}, 12, 12, 'queued', 0, {clock.Now})
            """);
        await Twice("processing");
        Assert.Equal(("processing-finished", "Lecture", "failed"), Assert.Single(await Inbox(staff)) is var done ? (done.Kind, done.Title, done.Changes) : default);
    });
}

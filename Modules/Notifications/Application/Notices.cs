namespace LogicMaple.Modules.Notifications.Application;

// Socket events carry only a version, a sequence and identifiers. Clients refetch content over authorized HTTP.
public sealed record NoticeSignal(int V, long Seq, Guid Id, string Kind);
public sealed record JobSignal(int V, string Version);

// Title is public catalogue text. Changes is a comma-separated list of codes that clients localize.
public sealed record NoticeView(Guid Id, long Seq, string Kind, string Detail, DateTimeOffset Created, bool Read,
    string Title = "", string Changes = "");
public sealed record NoticePage(NoticeView[] Items, long Latest, int Unread, bool More = false);
public sealed record NoticeFilter(long After = 0, long? Before = null, int Limit = 20, string? Topic = null, bool Unread = false);
public sealed record NoticeDraft(Guid Member, string Kind, string Detail, Guid Source, string Title = "", string Changes = "");
public sealed record Announcement(NoticeView Notice, bool Fresh, bool Visible);

public static class NoticeKinds
{
    public const string RoleInvited = "role-invited";
    public const string RoleChanged = "role-changed";
    public const string SessionEnded = "session-ended";
    public static readonly string[] All = [RoleInvited, RoleChanged, SessionEnded, "order-receipt", "study-reminder",
        "programme-changed", "deadline-changed", "deadline-alarm", "chapter-added", "video-added", "processing-finished", "news", "tool-update", "project-update"];
}

public interface INotificationClient
{
    Task Notice(NoticeSignal signal);
    Task Revoked();
}

public interface IJobClient
{
    Task Jobs(JobSignal signal);
    Task Revoked();
}

public interface INoticeStore
{
    // Applies the member's channel choices. Returns null when every channel for the topic is off.
    Task<Announcement?> AnnounceAsync(NoticeDraft draft, CancellationToken token);
    Task<NoticePage> PageAsync(Guid member, NoticeFilter filter, CancellationToken token);
    Task<bool> MarkReadAsync(Guid member, Guid id, CancellationToken token);
    Task<int> MarkAllAsync(Guid member, CancellationToken token);
}

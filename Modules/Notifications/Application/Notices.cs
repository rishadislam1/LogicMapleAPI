namespace LogicMaple.Modules.Notifications.Application;

// Socket events carry only a version, a sequence and identifiers. Clients refetch content over authorized HTTP.
public sealed record NoticeSignal(int V, long Seq, Guid Id, string Kind);
public sealed record JobSignal(int V, string Version);

public sealed record NoticeView(Guid Id, long Seq, string Kind, string Detail, DateTimeOffset Created, bool Read);
public sealed record NoticePage(NoticeView[] Items, long Latest, int Unread);

public static class NoticeKinds
{
    public const string RoleInvited = "role-invited";
    public const string RoleChanged = "role-changed";
    public const string SessionEnded = "session-ended";
    public static readonly string[] All = [RoleInvited, RoleChanged, SessionEnded, "order-receipt", "study-reminder"];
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
    Task<NoticeView> RecordAsync(Guid member, string kind, string detail, Guid source, CancellationToken token);
    Task<NoticePage> PageAsync(Guid member, long after, int limit, CancellationToken token);
    Task<bool> MarkReadAsync(Guid member, Guid id, CancellationToken token);
    Task<int> MarkAllAsync(Guid member, CancellationToken token);
}

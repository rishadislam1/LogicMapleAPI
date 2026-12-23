namespace LogicMaple.Modules.Publishing.Application;

public sealed record Participant(Guid Id, bool Moderator, bool Instructor);
public interface ICommunityCourses
{
    Task<bool> Instructor(Guid member, Guid course, CancellationToken ct);
    Task<bool> Purchased(Guid member, Guid course, CancellationToken ct);
    Task<bool> Available(Guid course, CancellationToken ct);
}
public sealed record PostChange(string Action, Guid? Post, int Revision, string Text, int Rating, bool Consent);
public sealed record ThreadEntry(Guid Id, Guid? Parent, string Text, string State, int Revision, int Rating, bool Instructor,
    bool Mine, int Likes, bool Liked, bool Reported, DateTimeOffset Created);
public sealed record ExperienceCount(string Category, int Count);
public sealed record ThreadPage(bool SignedIn, bool Blocked, bool CanPost, ThreadEntry[] Entries, ExperienceCount[] Summary);
public sealed record ModerationChange(Guid Post, int Revision, string Action, string Reason, string Remove);
public sealed record HistoryItem(string Action, string Reason, DateTimeOffset Created);
public sealed record QueueEntry(Guid Id, string Kind, Guid Topic, string Text, int Rating, string State, int Revision, bool Blocked,
    string[] Reports, HistoryItem[] History);
public sealed record QueuePage(QueueEntry[] Items, bool More);

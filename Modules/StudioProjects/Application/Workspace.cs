namespace LogicMaple.Modules.StudioProjects.Application;

/// <summary>The signed-in person and the staff roles their session has proven. Project membership is checked per project.</summary>
public sealed record Person(Guid Id, bool Lead, bool Manager, bool Developer, bool Finance = false);

public sealed record ProjectSummary(Guid Id, string Title, string Reference, string Role, int Done, int Milestones, DateOnly? NextDue, bool Late);
public sealed record MilestoneView(Guid Id, int Position, string Title, decimal Amount, DateOnly PaymentDue, DateOnly Target,
    string State, int Revision, int[] DependsOn, bool Blocked, string? ReviewNote, Guid[] ReviewFiles);
public sealed record DeliverableView(Guid Id, Guid Milestone, string Name, int Version, long Size, string State, string Sha256,
    string? Note, DateTimeOffset Uploaded);
public sealed record MessageView(Guid Id, Guid? Milestone, string Author, bool Mine, bool Internal, string Text, DateTimeOffset At);
public sealed record ChangeView(Guid Id, string Title, string Description, decimal Amount, decimal Tax, int ExtraRevisions,
    DateOnly Due, string State, string Hash, DateTimeOffset Proposed, DateTimeOffset? Decided);
public sealed record MemberView(Guid Id, string Role, string? Label);
public sealed record TimelineEntry(long Seq, string Kind, string Text, bool Internal, DateTimeOffset At);
public sealed record ProjectWorkspace(Guid Id, string Title, string Reference, string Role, string Currency, decimal TaxPercent,
    int RevisionsIncluded, int RevisionsUsed, MilestoneView[] Milestones, DeliverableView[] Files, MessageView[] Messages,
    ChangeView[] Changes, MemberView[] Members, TimelineEntry[] Timeline, long Seq, bool Closed);

public sealed record WorkItem(Guid Project, string Title, Guid Milestone, string Name, DateOnly Target, string State, bool Late,
    bool Blocked, string[] People);

public sealed record PostMessage(Guid Id, Guid? Milestone, string Text, bool Internal);
public sealed record MilestoneStep(int Revision, string Action, string? Note, bool Confirm, DateOnly? Target, int[]? DependsOn);
public sealed record ProposeChange(Guid Id, string Title, string Description, decimal Amount, int ExtraRevisions, DateOnly Due);
public sealed record DecideChange(string Hash, bool Accept, bool Confirm);

/// <summary>What happened, for live signals and notices. Recipients are the members allowed to see it now.</summary>
public sealed record ProjectEventOut(Guid Project, Guid Id, long Seq, bool Internal, Guid[] Watchers, Guid[] Notify);

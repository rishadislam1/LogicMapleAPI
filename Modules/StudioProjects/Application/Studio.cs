using LogicMaple.Modules.StudioProjects.Domain;

namespace LogicMaple.Modules.StudioProjects.Application;

public interface IStudioScanner { Task<bool> Clean(byte[] content, CancellationToken ct); }

public sealed record ServiceText(string Title, string Summary, string[] Examples, string[] Exclusions);
public sealed record ServiceView(string Kind, int Revision, ServiceText En, ServiceText Bn, bool Published);
public sealed record SampleInput(int Revision, string Service, string Title, string Summary, string? Link,
    string? ApprovedBy, DateOnly? ApprovedOn, string? ApprovalReference, bool Published);
public sealed record PublicSample(Guid Id, string Service, string Title, string Summary, string? Link);
public sealed record SampleView(Guid Id, SampleInput Sample);
public sealed record StudioPage(ServiceView[] Services, PublicSample[] Samples);
public sealed record StudioContent(ServiceView[] Services, SampleView[] Samples);

public sealed record BriefFile(Guid Id, string Name, long Size, string State);
public sealed record BriefView(Guid Id, int Revision, string State, string Reference, Enquiry? Enquiry, string? Message,
    bool Assigned, bool Mine, DateTimeOffset Updated, DateTimeOffset? Submitted, BriefFile[] Files);
public sealed record SaveBrief(int Revision, Enquiry Enquiry);
public sealed record SubmitBrief(int Revision, bool Consent);
public sealed record ReviseBrief(int Revision);
public sealed record TriageBrief(int Revision, string Action, string? Email, string? Message);
public sealed record StoredFile(string Name, string Type, byte[] Content);

/// <summary>A lead sees every sent brief and assigns it. A project manager sees their own and the unassigned queue.</summary>
public sealed record Desk(Guid Member, bool Lead);

public sealed class BriefConflict : Exception;
public sealed class QuoteExpired : Exception;
public sealed class BriefLimit(string message) : Exception(message);

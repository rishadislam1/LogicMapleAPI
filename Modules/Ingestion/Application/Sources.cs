using System.Security.Claims;
using LogicMaple.Modules.Accounts.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Application;

public sealed record NewSource(string Code, string Name, string Publisher, string Destination, Guid? InstitutionId,
    SourceTerms Terms);
public sealed record NewRevision(uint Version, SourceTerms Terms);
public sealed record Decision(uint Version, string Action, int Revision, DateOnly? ReviewBy, string Note);
public sealed record ScheduleRequest(uint Version, bool Enabled);
public sealed record FieldInput(Guid? InstitutionId, string Category, int Cycle, string Subject, string Field,
    string Value, string EvidenceUrl, string EvidenceHash, string Pointer, DateOnly CheckedOn);

public sealed record SourceRow(Guid Id, string Code, string Name, string Publisher, string Destination,
    Guid? InstitutionId, string State, int LatestRevision, int? ApprovedRevision, DateOnly? ReviewBy,
    DateTimeOffset? NextRun, uint Version);
public sealed record SourcePage(SourceRow[] Items, bool More, bool CanSubmit, bool CanReview);
public sealed record RevisionView(int Number, SourceTerms Terms, Guid SubmittedBy, DateTimeOffset At);
public sealed record DecisionView(string Action, int Revision, Guid Actor, string Note, DateTimeOffset At);
public sealed record FieldView(Guid Id, int Revision, Guid? InstitutionId, string Category, int Cycle, string Subject,
    string Field, string Value, string EvidenceUrl, string EvidenceHash, string Pointer, DateOnly CheckedOn,
    DateTimeOffset At, string Attribution, bool Live);
public sealed record SourceDetail(SourceRow Source, RevisionView[] Revisions, DecisionView[] Decisions,
    FieldView[] Fields, bool CanSubmit, bool CanReview);
public sealed record CoverageCell(string Destination, Guid? InstitutionId, string Category, int Cycle,
    int Sources, int VerifiedSources, int Fields, int LiveFields, string Status);
public sealed record CoveragePage(CoverageCell[] Items, int Total, int Live, bool More);

// Status carries an HTTP-compatible outcome and Reason a stable code for the caller.
public sealed record Outcome(int Status, string Reason = "", Guid? Id = null);

public static class SourceAccess
{
    public static bool CanSubmit(ClaimsPrincipal user) => Access.CanManageDirectory(user);
    public static bool CanReview(ClaimsPrincipal user) =>
        Access.HasRole(user, "reviewer") || Access.HasRole(user, "administrator") || Access.HasRole(user, "owner");
    public static bool CanRead(ClaimsPrincipal user) => CanSubmit(user) || CanReview(user);
}

public interface ISourceRegistry
{
    Task<SourcePage?> ListAsync(ClaimsPrincipal user, string? state, string? query, int page, CancellationToken ct);
    Task<SourceDetail?> DetailAsync(ClaimsPrincipal user, Guid id, CancellationToken ct);
    Task<Outcome> SubmitAsync(ClaimsPrincipal user, NewSource input, CancellationToken ct);
    Task<Outcome> ReviseAsync(ClaimsPrincipal user, Guid id, NewRevision input, CancellationToken ct);
    Task<Outcome> DecideAsync(ClaimsPrincipal user, Guid id, Decision input, CancellationToken ct);
    Task<Outcome> ScheduleAsync(ClaimsPrincipal user, Guid id, ScheduleRequest input, CancellationToken ct);
    Task<Outcome> PublishAsync(ClaimsPrincipal user, Guid id, FieldInput input, CancellationToken ct);
    Task<CoveragePage?> CoverageAsync(ClaimsPrincipal user, string? destination, string? category, int? cycle, int page, CancellationToken ct);
    // Collection gate for workers: rechecked immediately before every fetch.
    Task<string?> RefusalAsync(Guid id, string url, CancellationToken ct);
    Task<Guid[]> DueAsync(int limit, CancellationToken ct);
}

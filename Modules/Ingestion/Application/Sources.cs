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
    string Value, string EvidenceUrl, string EvidenceHash, string Pointer, DateOnly CheckedOn,
    Guid? ProgrammeId = null, int? ProgrammeRevision = null);
public sealed record InstitutionScope(Guid Id, string Destination, string Name);
public sealed record ProgrammeScope(Guid Id, Guid InstitutionId, int Cycle, int Revision);
public sealed record ProgrammeEvidence(Guid FieldId, string Category, string Field, string Value,
    string Url, string Hash, string Pointer, DateOnly CheckedOn, string Attribution, int SourceRevision, string Freshness);

public interface ISourceCatalogue
{
    Task<bool> DestinationExists(string destination, CancellationToken ct);
    Task<InstitutionScope[]> Institutions(Guid[] ids, CancellationToken ct);
    Task<ProgrammeScope[]> Programmes(Guid[] ids, CancellationToken ct);
}

public sealed record SourceRow(Guid Id, string Code, string Name, string Publisher, string Destination,
    Guid? InstitutionId, string State, int LatestRevision, int? ApprovedRevision, DateOnly? ReviewBy,
    DateTimeOffset? NextRun, uint Version);
public sealed record SourcePage(SourceRow[] Items, bool More, bool CanSubmit, bool CanReview);
public sealed record RevisionView(int Number, SourceTerms Terms, Guid SubmittedBy, DateTimeOffset At);
public sealed record DecisionView(string Action, int Revision, Guid Actor, string Note, DateTimeOffset At);
public sealed record FieldView(Guid Id, int Revision, Guid? InstitutionId, string Category, int Cycle, string Subject,
    string Field, string Value, string EvidenceUrl, string EvidenceHash, string Pointer, DateOnly CheckedOn,
    DateTimeOffset At, string Attribution, bool Live, Guid? ProgrammeId, int? ProgrammeRevision);
public sealed record SourceDetail(SourceRow Source, RevisionView[] Revisions, DecisionView[] Decisions,
    FieldView[] Fields, bool CanSubmit, bool CanReview, SourceLead? Lead = null);
public sealed record SourceLead(string Category, string Language, string Url, string RightsUrl, string Licence,
    string Blocker, string ReviewedOn);
public sealed record DocumentRow(string Country, string Name, string Sha256, DateTimeOffset ImportedAt);
public sealed record CoverageCell(string Destination, Guid? InstitutionId, string Category, int Cycle,
    int Sources, int VerifiedSources, int Fields, int LiveFields, string Status, string? InstitutionName);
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
    Task<DocumentRow[]?> DocumentsAsync(ClaimsPrincipal user, string? country, CancellationToken ct);
    Task<string?> DocumentAsync(ClaimsPrincipal user, string country, string name, CancellationToken ct);
    Task<Outcome> SubmitAsync(ClaimsPrincipal user, NewSource input, CancellationToken ct);
    Task<Outcome> ReviseAsync(ClaimsPrincipal user, Guid id, NewRevision input, CancellationToken ct);
    Task<Outcome> DecideAsync(ClaimsPrincipal user, Guid id, Decision input, CancellationToken ct);
    Task<Outcome> ScheduleAsync(ClaimsPrincipal user, Guid id, ScheduleRequest input, CancellationToken ct);
    Task<Outcome> PublishAsync(ClaimsPrincipal user, Guid id, FieldInput input, CancellationToken ct);
    Task<CoveragePage?> CoverageAsync(ClaimsPrincipal user, string? destination, string? category, int? cycle,
        int page, CancellationToken ct, Guid? institution = null);
    Task<ProgrammeEvidence[]> ProgrammeEvidenceAsync(Guid programmeId, int revision, CancellationToken ct);
    // Collection gate for workers: rechecked immediately before every fetch.
    Task<string?> RefusalAsync(Guid id, string url, CancellationToken ct);
    Task<Guid[]> DueAsync(int limit, CancellationToken ct);
}

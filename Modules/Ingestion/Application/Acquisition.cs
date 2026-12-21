using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Application;

public enum FeedFormat { Api, Json, Csv, Xml, Spreadsheet, Html, Pdf, Sitemap, Image }
public sealed record AcquisitionPlan(Guid SourceId, Uri Entry, FeedFormat Format, bool Render = false, bool Scheduled = false);
public sealed record AcquisitionRights(int Revision, SourceTerms Terms);
public sealed record Validator(string? ETag, DateTimeOffset? LastModified);
public sealed record ParsedPage(int Items, string? Next, string[] Candidates);
public sealed record Downloaded(Uri FinalUrl, byte[] Content, Validator Validator, bool Unchanged);
public sealed record Snapshot(Guid Run, int Position, string Requested, string FinalUrl, string Digest, int Size,
    int Items, string? Next, string[] Candidates, Validator Validator, string State, DateTimeOffset At, byte[]? Body = null);
public sealed record Checkpoint(Guid Id, AcquisitionPlan Plan, int RightsRevision, string? Next, int Position,
    DateTimeOffset? RetryAt, string Status);
public sealed record AcquisitionResult(Guid Run, string Status, int Pages, DateTimeOffset? RetryAt = null);

public interface IAcquisitionTransport
{
    Task<Downloaded> GetAsync(AcquisitionPlan plan, Uri url, AcquisitionRights rights, Validator? validator, CancellationToken ct);
}

public interface IAcquisitionState
{
    Task<Checkpoint?> ReadAsync(Guid id, CancellationToken ct);
    Task CreateAsync(Checkpoint checkpoint, CancellationToken ct);
    Task<Snapshot?> PreviousAsync(Checkpoint checkpoint, string requested, CancellationToken ct);
    Task<bool> SeenAsync(Guid run, string url, CancellationToken ct);
    Task SaveAsync(Checkpoint before, Checkpoint after, Snapshot? snapshot, CancellationToken ct);
}

public interface IAcquisitionRights
{
    Task<AcquisitionRights> RequireAsync(AcquisitionPlan plan, Uri url, int? revision, bool upload, CancellationToken ct);
}

public interface IOfflineRenderer
{
    Task<byte[]> RenderAsync(byte[] html, CancellationToken ct);
}

public sealed class AcquisitionFailure(string code, bool retryable = false, DateTimeOffset? retryAt = null) : Exception(code)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

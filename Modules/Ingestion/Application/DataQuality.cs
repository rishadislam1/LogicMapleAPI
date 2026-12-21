namespace LogicMaple.Modules.Ingestion.Application;

public sealed record RefreshProfile(CountryConnector Connector, int? IntervalHours = null, string[]? RequiredFields = null);
public sealed record SourceHealth(Guid SourceId, string Name, string Country, string Category, int Cycle, string Status,
    bool Held, bool Recoverable, int? LastGoodCount, int? ObservedCount, DateTimeOffset? LastGoodAt, DateTimeOffset NextCheck,
    uint Version, bool Scheduled);
public sealed record QualityCheck(Guid Id, Guid SourceId, string Category, int Cycle, string Status, string? Reason,
    int? Records, int? PreviousRecords, int? Missing, DateTimeOffset At, Guid? Run, Guid? Actor, string? Note);
public sealed record ErrorReportInput(Guid ProgrammeId, string Area, string Description);
public sealed record ErrorReport(Guid Id, Guid ProgrammeId, string Area, string Description, DateTimeOffset At,
    DateTimeOffset? ResolvedAt = null, Guid? ResolvedBy = null, string? Resolution = null);
public sealed record QualityPage(SourceHealth[] Sources, QualityCheck[] History, ErrorReport[] Reports, bool CanReview,
    bool MoreSources, bool MoreHistory, bool MoreReports);
public sealed record QualityResolution(string Note);
public sealed record QualityRelease(uint Version, string Note);
public sealed record BulkReviewItem(Guid Id, int Version, int? TargetVersion);
public sealed record BulkReviewInput(BulkReviewItem[] Items, string Note);
public sealed record BulkReviewResult(Guid Id, int Status, string? Reason = null);

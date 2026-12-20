namespace LogicMaple.Modules.Ingestion.Application;

public sealed record CountryConnector(int SchemaVersion, int MappingVersion, string Country, Guid Source,
    int RightsRevision, string EvidenceUrl, string Format, string Locale, string Category, int Cycle,
    string NameColumn, string IdColumn, string? CampusColumn, string? StatusColumn, FieldMapping[] Fields,
    string SubjectKind)
{
    public ExtractRequest Extraction(Guid run, int page) => new(run, page, Locale, Category, Cycle, NameColumn,
        IdColumn, CampusColumn, StatusColumn, Fields, SubjectKind: SubjectKind);
}

public sealed record CountryImport(CountryConnector Connector, Guid Run, int Page, int Limit = 20);
public sealed record ConnectorScope(string Country, Guid Source, int RightsRevision, uint SourceVersion,
    int MappingVersion, string Attribution, DateOnly? ReviewBy, bool CanSchedule);
public sealed record ConnectorPreview(ConnectorScope Scope, string ManifestHash, string EvidenceHash,
    DateTimeOffset CapturedAt, int Total, int Flagged, ExtractedSubject[] Sample);
public sealed record ExpansionFieldGroup(string Category, int Pending, int Reconciled);
public sealed record ExpansionCountry(string Code, string Name, string Focus, string[] Groups, int Sources,
    int Approved, int Scheduled, int Pending, int Reconciled, int FailedRuns, DateTimeOffset? LastCapture,
    DateOnly? NextRightsReview, string State, ExpansionFieldGroup[] FieldGroups);
public sealed record ExpansionQueue(ExpansionCountry[] Countries, string[] Groups);

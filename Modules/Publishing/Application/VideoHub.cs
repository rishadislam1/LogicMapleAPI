using LogicMaple.Modules.Publishing.Domain;

namespace LogicMaple.Modules.Publishing.Application;

public sealed record HubEdition(int Revision, HubCatalogue Catalogue);
public sealed record HubPersonal(int Revision, HubPreferences Preferences);
public sealed record HubAction(int Expected, string Action, Guid Target);
public sealed record HubReport(Guid Video, string Reason, DateTimeOffset Created);
public sealed record ReportVideo(Guid Video, string Reason);
public sealed record HubWorkspace(HubEdition Edition, HubReport[] Reports);

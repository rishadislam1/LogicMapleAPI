using LogicMaple.Modules.Directory.Domain;

namespace LogicMaple.Modules.Directory.Application;

public sealed record DestinationWrite(string Code, string Name, string TerritoryCode, DestinationFacts? Facts, int Revision, string State);
public sealed record InstitutionWrite(string DestinationCode, InstitutionFacts Facts, int Revision, string State);
public sealed record DestinationView(string Code, string Name, string TerritoryCode, string Coverage, DestinationFacts? Facts, int Revision);
public sealed record InstitutionView(Guid Id, string DestinationCode, InstitutionFacts Facts, int Revision, string Coverage);
public sealed record DestinationPage(DestinationView[] Items, string? Next);
public sealed record InstitutionPage(InstitutionView[] Items, Guid? Next);

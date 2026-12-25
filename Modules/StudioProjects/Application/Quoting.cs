using LogicMaple.Modules.StudioProjects.Domain;

namespace LogicMaple.Modules.StudioProjects.Application;

public sealed record QuoteView(Guid Id, Guid Brief, string Reference, int Number, int Revision, string State, QuoteTerms Terms,
    string Hash, DateTimeOffset? Sent, DateTimeOffset? ExpiresAt, DateTimeOffset? Decided, string? ClientNote, Guid? Project);
public sealed record SaveQuote(Guid Brief, int Revision, QuoteTerms Terms);
public sealed record QuoteStep(int Revision, string Action);
/// <summary>The client names the exact version and content they read, and confirms the choice.</summary>
public sealed record QuoteDecision(int Revision, string Hash, string Action, bool Confirm, string? Note);

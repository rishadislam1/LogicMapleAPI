using LogicMaple.Modules.Admissions.Domain;

namespace LogicMaple.Modules.Admissions.Application;

public sealed record GuideRevision(StudyGuide Guide, int Revision, bool Archived);
public sealed record GuidePage(GuideRevision Entry, bool Outdated);
public sealed record RateImport(FxQuote[] Quotes, bool Permitted);

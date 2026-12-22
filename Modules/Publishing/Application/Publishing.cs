using LogicMaple.Modules.Publishing.Domain;

namespace LogicMaple.Modules.Publishing.Application;

public sealed record ArticleCommand(Guid? Id, int Expected, string Action, ArticleContent? Content,
    DateTimeOffset? Release, int? Restore, Guid? TranslationOf);
public sealed record Edition(Guid Id, int Revision, string Action, DateTimeOffset Written,
    DateTimeOffset? Release, ArticleContent Content, Guid Family);
public sealed record ArticleSummary(Guid Id, int Revision, string Language, string Slug, string Title,
    string Summary, string Author, string Topic, string Tags, string Series, int Minutes, DateTimeOffset? Release, string Action);
public sealed record ArticlePage(ArticleSummary[] Items, bool More);
public sealed record SeriesPosition(string? Previous, string? Next, int Page, int Total);
public sealed record ArticleReader(Edition Edition, ArticleSummary[] Translations, SeriesPosition? Position);
public sealed record EditorialAccess(bool Publish);
public sealed class RevisionConflict : Exception;

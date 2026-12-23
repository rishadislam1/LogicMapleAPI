namespace LogicMaple.Modules.Publishing.Application;

// Kind is "chapter" or "video". Detail is the tutorial or video to open.
public sealed record ContentAlert(Guid Member, string Kind, Guid Detail, string Change, string Title);

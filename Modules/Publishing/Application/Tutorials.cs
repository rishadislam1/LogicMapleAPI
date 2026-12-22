using LogicMaple.Modules.Publishing.Domain;

namespace LogicMaple.Modules.Publishing.Application;

public sealed record BookEdition(Guid Id, int Revision, Tutorial Book);
public sealed record BookLink(Guid Id, string Title, string Path, int Stage, string Difficulty, int Minutes, string Language);
public sealed record BookList(BookLink[] Items, bool More, bool CanPublish);
public sealed record SaveBook(Guid? Id, int Expected, string Action, Tutorial Book)
{
    public Tutorial? Prepare(bool publisher)
    {
        if (Action is not ("save" or "publish" or "archive") || Book is null || (Id is null ? Expected != 0 : Expected < 1))
            throw new ArgumentException("Invalid command");
        if (!publisher && Action != "save") throw new UnauthorizedAccessException();
        Book.Validate(Action == "publish");
        return Action == "publish" ? Book.Release() : null;
    }
}

using LogicMaple.Modules.Publishing.Domain;

namespace LogicMaple.Modules.Publishing.Application;

public sealed record ReadingState(Guid Owner, int Revision, ReadingLibrary Library);
public sealed record ReadingChange(Guid Owner, int Expected, string Action, ReadingItem? Item, int? Goal)
{
    public ReadingState Execute(ReadingState state, DateTimeOffset now)
    {
        if (Owner != state.Owner) throw new UnauthorizedAccessException();
        if (Expected != state.Revision) throw new RevisionConflict();
        return new(Owner, checked(Expected + 1), state.Library.Apply(Action, Item, Goal, now));
    }
}

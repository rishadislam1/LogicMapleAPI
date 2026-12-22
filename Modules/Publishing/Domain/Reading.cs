using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Publishing.Domain;

public sealed record ReadingMark(Guid Id, string Quote, string Before, string After, string Colour, string Note);
public sealed record ReadingItem(string Path, string Title, int Percent, string Collection, ReadingMark[] Marks)
{
    public void Validate()
    {
        static bool Invalid(string? text, int max) => text == null || text.Length > max || text.Contains('\0');
        if (Invalid(Path, 800) || !Regex.IsMatch(Path,
            @"\A/(tutorials/[a-f0-9-]{36}/[a-f0-9-]{36}|articles/(en|bn)/[\p{L}\p{M}\p{N}%-]+|countries/[A-Z]{2}/guide\?chapter=(costs|documents|routes|housing|work|postStudy|family))\z")
            || Invalid(Title, 300) || string.IsNullOrWhiteSpace(Title) || Percent is < 0 or > 100 ||
            Invalid(Collection, 60) || Marks is null || Marks.Length > 50)
            throw new ArgumentException("Invalid reading item");
        var ids = new HashSet<Guid>();
        foreach (var mark in Marks)
            if (mark == null || mark.Id == Guid.Empty || !ids.Add(mark.Id) ||
                Invalid(mark.Quote, 500) || string.IsNullOrWhiteSpace(mark.Quote) ||
                Invalid(mark.Before, 60) || Invalid(mark.After, 60) || Invalid(mark.Note, 2000) ||
                mark.Colour is not ("gold" or "blue" or "coral"))
                throw new ArgumentException("Invalid annotation");
    }
}

public sealed record ReadingVisit(ReadingItem Item, DateTimeOffset At);
public sealed record ReadingLibrary(int Goal, ReadingVisit[] History)
{
    public ReadingLibrary Apply(string action, ReadingItem? item, int? goal, DateTimeOffset now)
    {
        if (action == "clear") return new(0, []);
        if (action == "goal" && goal is >= 0 and <= 1000) return this with { Goal = goal.Value };
        if (item == null || action is not ("save" or "delete" or "visit")) throw new ArgumentException("Invalid reading change");
        item.Validate();
        var other = History.Where(x => x.Item.Path != item.Path).ToArray();
        if (action == "delete") return this with { History = other };
        var previous = History.FirstOrDefault(x => x.Item.Path == item.Path);
        if (action == "visit" && previous != null) item = previous.Item with { Title = item.Title };
        var result = new List<ReadingVisit> { new(item, now) };
        result.AddRange(other);
        if (result.Count > 1000)
        {
            var index = result.FindLastIndex(x => x.Item.Collection == "" && x.Item.Marks.Length == 0 && x.Item.Percent == 0);
            if (index < 1) throw new ArgumentException("Library full");
            result.RemoveAt(index);
        }
        return this with { History = result.ToArray() };
    }
}

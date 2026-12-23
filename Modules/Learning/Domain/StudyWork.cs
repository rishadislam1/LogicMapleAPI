namespace LogicMaple.Modules.Learning.Domain;

public sealed record StudyWork(HashSet<Guid> Finished, Dictionary<Guid, string> Notes, Guid? Last)
{
    public Guid Next(CourseLesson[] lessons) =>
        lessons.FirstOrDefault(l => !Finished.Contains(l.Id))?.Id ?? lessons[^1].Id;

    public bool Allowed(Guid id, CourseLesson[] lessons) =>
        lessons.Any(l => l.Id == id) && (Finished.Contains(id) || Next(lessons) == id);

    public StudyWork Record(Guid id, CourseLesson[] lessons, string action, string? note)
    {
        if (!Allowed(id, lessons)) throw new UnauthorizedAccessException();
        switch (action)
        {
            case "complete": Finished.Add(id); break;
            case "note" when note is { Length: <= 4000 }:
                if (string.IsNullOrWhiteSpace(note)) Notes.Remove(id);
                else Notes[id] = note;
                break;
            case "open": break;
            default: throw new ArgumentException("Invalid lesson update.");
        }
        return this with { Last = action == "complete" ? Next(lessons) : id };
    }
}

namespace LogicMaple.Modules.Publishing.Domain;

public sealed record Lesson(Guid Id, string Title, bool Visible, string Section, string Text,
    string Example, string Glossary, string Exercise, string Checkpoint, string Answer, string Download);
public sealed record Chapter(Guid Id, string Title, bool Visible, Lesson[] Pages);
public sealed record BookPart(Guid Id, string Title, bool Visible, Chapter[] Chapters);
public sealed record Tutorial(string Title, string Difficulty, string Prerequisites, int Minutes,
    string Path, int Stage, string Language, BookPart[] Parts)
{
    public Tutorial Release() => this with
    {
        Parts = Parts.Where(p => p.Visible).Select(p => p with
        {
            Chapters = p.Chapters.Where(c => c.Visible).Select(c => c with
            {
                Pages = c.Pages.Where(x => x.Visible).ToArray()
            }).ToArray()
        }).ToArray()
    };

    public void Validate(bool publish)
    {
        var ids = new HashSet<Guid>();
        static void Text(string? value, bool required, int max = 160)
        {
            if (value is null || value.Length > max || value.Contains('\0') ||
                required && string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Invalid tutorial field");
        }
        void Node(Guid id, string title, bool live)
        {
            if (id == Guid.Empty || !ids.Add(id)) throw new ArgumentException("Invalid or duplicate bookmark");
            Text(title, live);
        }
        Text(Title, true);
        Text(Path, publish);
        Text(Prerequisites, publish, 500);
        if (Difficulty is not ("beginner" or "intermediate" or "advanced") || Language is not ("en" or "bn")
            || Minutes is < 1 or > 10000 || Stage is < 1 or > 999 || Parts is null ||
            publish && !Parts.Any(p => p?.Visible == true)) throw new ArgumentException("Invalid book or missing part");
        foreach (var part in Parts)
        {
            if (part?.Chapters is null) throw new ArgumentException("Invalid part");
            var active = publish && part.Visible;
            Node(part.Id, part.Title, active);
            if (active && !part.Chapters.Any(c => c?.Visible == true)) throw new ArgumentException("Missing chapter");
            foreach (var chapter in part.Chapters)
            {
                if (chapter?.Pages is null) throw new ArgumentException("Invalid chapter");
                var live = active && chapter.Visible;
                Node(chapter.Id, chapter.Title, live);
                if (live && !chapter.Pages.Any(x => x?.Visible == true)) throw new ArgumentException("Missing page");
                foreach (var page in chapter.Pages)
                {
                    if (page is null) throw new ArgumentException("Invalid page");
                    var needed = live && page.Visible;
                    Node(page.Id, page.Title, needed);
                    Text(page.Section, needed);
                    Text(page.Text, needed, 20000);
                    foreach (var field in new[] { page.Example, page.Glossary, page.Exercise, page.Checkpoint, page.Answer, page.Download })
                        Text(field, needed, 5000);
                }
            }
        }
    }
}

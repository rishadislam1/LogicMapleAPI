namespace LogicMaple.Modules.Learning.Domain;

public sealed record CoursePrice(string Currency, decimal Amount);
public sealed record CourseFaq(string Question, string Answer);
public sealed record CourseLesson(Guid Id, string Title, int Minutes, string Body, Guid? Video, Guid[] Resources, Guid? Book = null);
public sealed record CourseSection(string Title, CourseLesson[] Lessons);
public sealed record CourseDraft(Guid Id, Guid Instructor, string Title, string Summary, string Subject,
    string Language, string Level, string[] Outcomes, string[] Prerequisites, CourseFaq[] Faq,
    CoursePrice[] Prices, Guid? Preview, CourseSection[] Sections, Guid[] Includes, int Rank)
{
    public void Validate(bool review)
    {
        static bool Missing(string? s, int max = 200) => string.IsNullOrWhiteSpace(s) || s.Length > max;
        if (Id == Guid.Empty || Instructor == Guid.Empty || Missing(Title) || Summary == null || Summary.Length > 3000 ||
            Subject == null || Subject.Length > 120 || Language is not ("en" or "bn") ||
            Level is not ("beginner" or "intermediate" or "advanced") || Rank is < 0 or > 9999 ||
            Outcomes is not { Length: <= 30 } || Prerequisites is not { Length: <= 30 } ||
            Outcomes.Concat(Prerequisites).Any(x => Missing(x, 500)) ||
            Faq is not { Length: <= 30 } || Faq.Any(f => f == null || Missing(f.Question) || Missing(f.Answer, 2000)) ||
            Prices is not { Length: <= 20 } || Prices.Any(p => p == null || p.Amount is <= 0 or > 10000000 ||
                decimal.Round(p.Amount, 2) != p.Amount || p.Currency is not { Length: 3 } ||
                p.Currency.Any(c => c is < 'A' or > 'Z')) || Prices.Select(p => p.Currency).Distinct().Count() != Prices.Length ||
            Includes is not { Length: <= 30 } || Includes.Contains(Id) || Includes.Distinct().Count() != Includes.Length ||
            Sections is not { Length: <= 60 } || (Includes.Length > 0 && Sections.Length > 0))
            throw new ArgumentException("Check course information, prices and bundle choices.");
        if (review && (Missing(Summary, 3000) || Missing(Subject) || Outcomes.Length == 0 || Prices.Length == 0 ||
            (Includes.Length < 2 && (Sections.Length == 0 || Preview == null))))
            throw new ArgumentException("Add a summary, subject, outcomes, price and either two courses or a preview and curriculum.");
        var ids = new HashSet<Guid>();
        foreach (var section in Sections)
        {
            if (section == null || Missing(section.Title) || section.Lessons is not { Length: <= 100 } ||
                review && section.Lessons.Length == 0) throw new ArgumentException("Check section titles and lessons.");
            foreach (var lesson in section.Lessons)
                if (lesson == null || lesson.Id == Guid.Empty || !ids.Add(lesson.Id) || Missing(lesson.Title) ||
                    lesson.Minutes is < 1 or > 1440 || lesson.Body == null || lesson.Body.Length > 40000 ||
                    lesson.Resources is not { Length: <= 20 } || lesson.Resources.Distinct().Count() != lesson.Resources.Length ||
                    lesson.Book == Guid.Empty || review && lesson.Book == null && lesson.Video == null && string.IsNullOrWhiteSpace(lesson.Body))
                    throw new ArgumentException("Each lesson needs a title, duration and content.");
        }
    }
}

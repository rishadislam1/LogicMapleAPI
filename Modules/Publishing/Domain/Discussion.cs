using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Publishing.Domain;

public static partial class Discussion
{
    public static readonly string[] Experiences = ["planning", "language", "funding", "coursework", "adjustment"];

    [GeneratedRegex(@"https?\s*:|www\.|@|\d(?:[\s.()+-]*\d){6}|<|admi(ssion|tted)|offer letter|dear applicant|guaranteed|acceptance letter|ভর্তির চিঠি|নিশ্চিত ভর্তি", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Unsafe();

    public static string Text(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 1000) throw new ArgumentException("Use 1 to 1000 characters.");
        var text = body.Normalize().Trim();
        if (Unsafe().IsMatch(text) || text.Distinct().Count() < 2) throw new ArgumentException("Remove links, contact details, letters and outcome claims.");
        return text;
    }
}

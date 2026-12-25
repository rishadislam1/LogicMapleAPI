namespace LogicMaple.Modules.Publishing.Application;

public sealed record SiteMenu(int Version, string[] Header, string[] Footer)
{
    public static readonly SiteMenu Default = new(0, ["search", "countries", "scholarships", "deadlines", "tools/eligibility", "me"],
        ["about", "faq", "help", "contact", "policies", "report", "stories", "courses", "articles", "tutorials", "videos", "tools", "cart", "me", "me/support", "me/orders", "me/saved", "me/reading", "me/learning", "me/settings", "services"]);
    public void Validate()
    {
        var allowed = Default.Header.Concat(Default.Footer).Append("me/projects").Append("programmes").Append("universities").Append("me/applications").Append("me/videos");
        foreach (var list in new[] { Header, Footer })
            if (list is not { Length: > 0 } || list.Distinct().Count() != list.Length || list.Except(allowed).Any())
                throw new ArgumentException("Choose distinct supported links.");
        if (Header.Length > 6 || !Footer.Contains("help") || !Footer.Contains("policies"))
            throw new ArgumentException("Use up to six main links and keep help and policies in the footer.");
    }
}
public sealed record TicketChange(Guid? Id, int Version, string Subject, string Message, bool Resolve, Guid? Licence = null)
{
    public void Validate(bool staff)
    {
        if (string.IsNullOrWhiteSpace(Message) || Message.Length > 2000 || Message.Contains('\0') ||
            (Id == null && (staff || Version != 0 || string.IsNullOrWhiteSpace(Subject) || Subject.Length > 100 || Subject.Contains('\0'))) ||
            (!staff && Resolve)) throw new ArgumentException("Check the subject, message and action.");
    }
}
public sealed record SupportMessage(bool Staff, string Text, DateTimeOffset Time);
public sealed record SupportTicket(Guid Id, int Version, string Subject, string Status, SupportMessage[] Messages,
    string? Context = null);
public interface ISupportCipher
{
    string Seal(Guid ticket, string text);
    string Open(Guid ticket, string text);
}

using System.Net;
using System.Text;

namespace LogicMaple.Modules.Notifications.Application;

// Mail carries live text only. There are no images or tracking pixels, so blocking images removes nothing.
public static class MailTemplates
{
    private static readonly Dictionary<string, (string En, string Bn)> Codes = new()
    {
        ["title"] = ("title", "শিরোনাম"),
        ["fees"] = ("fees", "ফি"),
        ["requirements"] = ("entry requirements", "ভর্তির শর্ত"),
        ["deadlines"] = ("intakes and deadlines", "ভর্তির সময় ও সময়সীমা"),
        ["details"] = ("programme details", "প্রোগ্রামের বিবরণ"),
        ["archived"] = ("no longer listed", "তালিকা থেকে সরানো হয়েছে"),
        ["available"] = ("listed again", "আবার তালিকাভুক্ত"),
        ["date"] = ("closing date", "শেষ তারিখ"),
        ["status"] = ("status", "অবস্থা"),
        ["wording"] = ("official wording", "অফিসিয়াল বিবরণ"),
        ["cancelled"] = ("cancelled", "বাতিল"),
        ["estimated"] = ("estimated date", "আনুমানিক তারিখ"),
        ["due-7"] = ("closes within 7 days", "৭ দিনের মধ্যে শেষ"),
        ["due-1"] = ("closes within 1 day", "১ দিনের মধ্যে শেষ"),
        ["ready"] = ("ready", "প্রস্তুত"),
        ["failed"] = ("failed", "ব্যর্থ"),
        ["rejected"] = ("rejected by the safety check", "নিরাপত্তা যাচাইয়ে প্রত্যাখ্যাত")
    };

    public static string Path(NoticeView notice) => notice.Kind switch
    {
        "order-receipt" => $"/me/orders/{notice.Detail}/invoice",
        "study-reminder" => "/me/learning/" + notice.Detail,
        "programme-changed" => "/programmes/" + notice.Detail,
        "deadline-changed" or "deadline-alarm" => "/deadlines",
        "chapter-added" => "/tutorials/" + notice.Detail,
        "video-added" => "/videos/watch/" + notice.Detail,
        "processing-finished" => "/admin/media/video",
        "news" => notice.Detail,
        "tool-update" => "/me/purchases/tools",
        "project-update" => "/me/projects",
        "role-changed" => "/auth/sign-in",
        _ => "/me/settings"
    };

    private static (string Heading, string Action) Copy(string kind, bool bn) => (kind, bn) switch
    {
        ("role-invited", false) => ("You have a staff invitation", "Review invitation"),
        ("role-invited", true) => ("আপনার জন্য কর্মীর আমন্ত্রণ আছে", "আমন্ত্রণ দেখুন"),
        ("role-changed", false) => ("Your staff access changed", "Sign in"),
        ("role-changed", true) => ("আপনার কর্মী-অনুমতি বদলেছে", "সাইন ইন করুন"),
        ("session-ended", false) => ("An administrator ended one of your sessions", "Review sessions"),
        ("session-ended", true) => ("একজন প্রশাসক আপনার একটি সেশন শেষ করেছেন", "সেশন দেখুন"),
        ("order-receipt", false) => ("Your order receipt was updated", "View receipt"),
        ("order-receipt", true) => ("অর্ডারের রসিদ হালনাগাদ হয়েছে", "রসিদ দেখুন"),
        ("study-reminder", false) => ("Your study session is due", "Continue learning"),
        ("study-reminder", true) => ("পড়ার সময় হয়েছে", "পড়া চালিয়ে যান"),
        ("programme-changed", false) => ("A saved programme changed", "View programme"),
        ("programme-changed", true) => ("সংরক্ষিত একটি প্রোগ্রাম বদলেছে", "প্রোগ্রাম দেখুন"),
        ("deadline-changed", false) => ("A tracked deadline changed", "Check deadlines"),
        ("deadline-changed", true) => ("অনুসরণ করা একটি সময়সীমা বদলেছে", "সময়সীমা দেখুন"),
        ("deadline-alarm", false) => ("A tracked deadline is close", "Check deadlines"),
        ("deadline-alarm", true) => ("অনুসরণ করা একটি সময়সীমা কাছে এসেছে", "সময়সীমা দেখুন"),
        ("chapter-added", false) => ("A tutorial you read has a new chapter", "Read tutorial"),
        ("chapter-added", true) => ("আপনার পড়া টিউটোরিয়ালে নতুন অধ্যায় এসেছে", "টিউটোরিয়াল পড়ুন"),
        ("video-added", false) => ("A channel you follow has a new video", "Watch video"),
        ("video-added", true) => ("অনুসরণ করা চ্যানেলে নতুন ভিডিও এসেছে", "ভিডিও দেখুন"),
        ("processing-finished", false) => ("Video processing finished", "Open videos"),
        ("processing-finished", true) => ("ভিডিও প্রক্রিয়াকরণ শেষ হয়েছে", "ভিডিও খুলুন"),
        ("news", false) => ("News from LogicMaple", "Open page"),
        ("news", true) => ("LogicMaple-এর খবর", "পাতা খুলুন"),
        ("tool-update", false) => ("A tool you own has a new version", "Open my tools"),
        ("project-update", false) => ("Your project has an update", "Open my projects"),
        ("project-update", true) => ("আপনার প্রজেক্টে নতুন আপডেট আছে", "আমার প্রজেক্ট দেখুন"),
        ("tool-update", true) => ("আপনার কেনা টুলের নতুন সংস্করণ এসেছে", "আমার টুল দেখুন"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Summary(NoticeView notice, bool bn) => string.Join(", ", notice.Changes
        .Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Where(Codes.ContainsKey).Select(code => bn ? Codes[code].Bn : Codes[code].En));

    public static MailPreview Render(IReadOnlyList<NoticeView> notices, string language, Func<string, string> page, string unsubscribe, int more = 0)
    {
        if (notices.Count == 0) throw new ArgumentException("A message needs at least one update.");
        var bn = language == "bn";
        string T(string en, string local) => bn ? local : en;
        var first = Copy(notices[0].Kind, bn);
        var count = (notices.Count + more).ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (bn) count = string.Concat(count.Select(c => (char)('০' + (c - '0'))));
        var heading = notices.Count == 1 ? first.Heading : T($"{count} updates from LogicMaple", $"LogicMaple থেকে {count}টি হালনাগাদ");
        var advice = T("Always confirm admission dates and rules on the official source.", "ভর্তির তারিখ ও নিয়ম সবসময় অফিসিয়াল উৎসে যাচাই করুন।");
        var reason = T("You turned on these emails in your notification settings.", "আপনি বিজ্ঞপ্তি সেটিংসে এই ইমেইল চালু করেছেন।");
        var manage = T("Change settings", "সেটিংস বদলান");
        var stop = T("Unsubscribe", "ইমেইল বন্ধ করুন");
        var official = notices.Any(n => Topics.Of(n.Kind) is "programmes" or "deadlines");

        var text = new StringBuilder("LogicMaple\n\n").Append(heading).Append("\n\n");
        var html = new StringBuilder("<!doctype html><html lang=\"").Append(bn ? "bn" : "en")
            .Append("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>").Append(E(heading))
            .Append("</title></head><body style=\"margin:0;background:#F4F8FF;color:#0A1A3C;font:16px/1.6 Inter,'Noto Sans Bengali',Arial,sans-serif\">")
            .Append("<div role=\"main\" style=\"max-width:560px;margin:0 auto;padding:24px;background:#FFFFFF\">")
            .Append("<p style=\"margin:0 0 24px;font-size:20px;font-weight:700\">Logic<span style=\"color:#015CFE\">Maple</span></p>")
            .Append("<h1 style=\"font-size:22px;line-height:1.3\">").Append(E(heading)).Append("</h1>");
        foreach (var notice in notices)
        {
            var copy = Copy(notice.Kind, bn);
            var url = page(Path(notice));
            var changes = Summary(notice, bn);
            if (notices.Count > 1) text.Append("* ").Append(copy.Heading).Append('\n');
            if (notice.Title.Length > 0) text.Append(notice.Title).Append('\n');
            if (changes.Length > 0) text.Append(changes).Append('\n');
            text.Append(copy.Action).Append(": ").Append(url).Append("\n\n");
            html.Append("<div style=\"padding:16px 0;border-top:1px solid #DCE8FF;overflow-wrap:anywhere\">");
            if (notices.Count > 1) html.Append("<h2 style=\"margin:0;font-size:17px\">").Append(E(copy.Heading)).Append("</h2>");
            if (notice.Title.Length > 0) html.Append("<p style=\"margin:4px 0\">").Append(E(notice.Title)).Append("</p>");
            if (changes.Length > 0) html.Append("<p style=\"margin:4px 0;color:#475569\">").Append(E(changes)).Append("</p>");
            html.Append("<p style=\"margin:8px 0 0\"><a style=\"color:#0049CF\" href=\"").Append(E(url)).Append("\">").Append(E(copy.Action)).Append("</a></p></div>");
        }
        if (more > 0)
        {
            var rest = T($"{more} more in your inbox", $"ইনবক্সে আরও {more}টি");
            text.Append(rest).Append(": ").Append(page("/me/inbox")).Append("\n\n");
            html.Append("<p><a style=\"color:#0049CF\" href=\"").Append(E(page("/me/inbox"))).Append("\">").Append(E(rest)).Append("</a></p>");
        }
        if (official)
        {
            text.Append(advice).Append("\n\n");
            html.Append("<p>").Append(E(advice)).Append("</p>");
        }
        var settings = page("/me/settings/notifications");
        text.Append("--\n").Append(reason).Append('\n').Append(manage).Append(": ").Append(settings).Append('\n')
            .Append(stop).Append(": ").Append(unsubscribe).Append('\n');
        html.Append("<p style=\"border-top:1px solid #DCE8FF;padding-top:16px;font-size:14px;color:#475569\">").Append(E(reason))
            .Append("<br><a style=\"color:#0049CF\" href=\"").Append(E(settings)).Append("\">").Append(E(manage)).Append("</a> · <a style=\"color:#0049CF\" href=\"")
            .Append(E(unsubscribe)).Append("\">").Append(E(stop)).Append("</a></p></div></body></html>");
        return new(heading, text.ToString(), html.ToString());
    }

    public static MailPreview Sample(string kind, string language, Func<string, string> page)
    {
        var id = Guid.Empty.ToString();
        var (title, changes) = kind switch
        {
            "programme-changed" => ("Sample programme", "fees,deadlines"),
            "deadline-changed" => ("Sample programme · Round one", "date"),
            "deadline-alarm" => ("Sample programme · Round one · 2030-01-15 17:00 Europe/Berlin", "due-7,estimated"),
            "chapter-added" => ("Sample tutorial · New chapter", ""),
            "video-added" => ("Sample video", ""),
            "processing-finished" => ("Sample video", "ready"),
            "news" => ("Sample announcement", ""),
            _ => ("", "")
        };
        return Render([new(Guid.Empty, 1, kind, kind == "news" ? "/articles" : id, DateTimeOffset.UnixEpoch, false, title, changes)], language, page, page("/unsubscribe"));
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);
}

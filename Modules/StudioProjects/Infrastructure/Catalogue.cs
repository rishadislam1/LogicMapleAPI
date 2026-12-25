using LogicMaple.Modules.StudioProjects.Application;

namespace LogicMaple.Modules.StudioProjects.Infrastructure;

/// <summary>Wording shown until staff publish their own. It describes scope only and claims no past work.</summary>
internal static class DefaultServices
{
    public static ServiceView Of(string kind) => kind switch
    {
        "website" => new(kind, 0,
            new("Website builds", "Company, portfolio and content websites that work on phones.",
                ["Up to ten pages with a contact form", "Editable news or blog section", "English and Bangla versions"],
                ["Domain and hosting fees", "Writing or translating your content", "Paid advertising"]),
            new("ওয়েবসাইট তৈরি", "ফোনে ভালো চলে এমন কোম্পানি, পোর্টফোলিও ও কনটেন্ট ওয়েবসাইট।",
                ["যোগাযোগ ফর্মসহ সর্বোচ্চ দশ পাতা", "সম্পাদনাযোগ্য খবর বা ব্লগ", "ইংরেজি ও বাংলা সংস্করণ"],
                ["ডোমেইন ও হোস্টিং খরচ", "কনটেন্ট লেখা বা অনুবাদ", "পেইড বিজ্ঞাপন"]), true),
        "web-app" => new(kind, 0,
            new("Web apps", "Software your team or customers sign in to use.",
                ["Booking or order management", "Customer portal with roles", "Reports and data export"],
                ["Native mobile apps", "Regulated medical or banking systems", "Third-party service fees"]),
            new("ওয়েব অ্যাপ", "আপনার দল বা গ্রাহক সাইন ইন করে ব্যবহার করবেন এমন সফটওয়্যার।",
                ["বুকিং বা অর্ডার ব্যবস্থাপনা", "ভূমিকাসহ গ্রাহক পোর্টাল", "রিপোর্ট ও ডেটা এক্সপোর্ট"],
                ["নেটিভ মোবাইল অ্যাপ", "নিয়ন্ত্রিত চিকিৎসা বা ব্যাংকিং সিস্টেম", "তৃতীয় পক্ষের সেবার খরচ"]), true),
        _ => new(kind, 0,
            new("Custom automation", "Scripts and integrations that remove repeated manual work.",
                ["Moving data between two systems", "Scheduled reports", "Document or spreadsheet processing"],
                ["Scraping sites that forbid it", "Sending unsolicited bulk messages", "Bypassing another service's limits"]),
            new("কাস্টম অটোমেশন", "বারবার করা হাতের কাজ কমায় এমন স্ক্রিপ্ট ও ইন্টিগ্রেশন।",
                ["দুই সিস্টেমের মধ্যে ডেটা আদান-প্রদান", "নির্ধারিত সময়ে রিপোর্ট", "ডকুমেন্ট বা স্প্রেডশিট প্রক্রিয়াকরণ"],
                ["নিষিদ্ধ সাইট থেকে ডেটা সংগ্রহ", "অযাচিত বাল্ক বার্তা", "অন্য সেবার সীমা এড়ানো"]), true)
    };
}

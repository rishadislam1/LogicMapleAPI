using System.Globalization;
using AngleSharp.Html.Parser;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public static class BaselineLinkDiscovery
{
    public static DiscoveredLink[] Discover(string index, string country, string html)
    {
        if (country.Length != 2 || !country.All(char.IsAsciiLetterUpper) || html.Length > 2_000_000)
            throw new BaselineFailure("invalid-discovery-scope");
        var (baseUrl, pathPrefix) = index switch
        {
            "enic" => ("https://www.enic-naric.net/page-countries-of-the-networks", "/page-"),
            "eu" => ("https://education.ec.europa.eu/study-in-europe/country-profiles", "/study-in-europe/country-profiles/"),
            _ => throw new BaselineFailure("unknown-discovery-index")
        };
        var origin = new Uri(baseUrl);
        string name;
        try { name = new RegionInfo(country).EnglishName; }
        catch (ArgumentException) { throw new BaselineFailure("invalid-discovery-scope"); }
        var aliases = country switch
        {
            "CZ" => new[] { name, "Czech Republic" },
            "SK" => [name, "Slovak Republic"],
            "TR" => [name, "Türkiye"],
            "VA" => [name, "Holy See"],
            "RU" => [name, "Russian Federation"],
            "NL" => [name, "The Netherlands"],
            _ => [name]
        };
        using var document = new HtmlParser().ParseDocument(html);
        var links = document.QuerySelectorAll("a[href]").Select(a => (Label: a.TextContent, Url: a.GetAttribute("href")));
        if (index == "eu")
            links = links.Concat(document.QuerySelectorAll("eac-topics[title][url]")
                .Select(item => (Label: item.GetAttribute("title")!, Url: item.GetAttribute("url"))));
        return links.Where(link => aliases.Any(alias => string.Equals(alias,
                string.Join(' ', link.Label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase)))
            .Select(link => Uri.TryCreate(origin, link.Url, out var uri) ? uri : null)
            .Where(uri => uri != null && SourceTerms.SafeUrl(uri.GetLeftPart(UriPartial.Path)) &&
                uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.IdnHost == origin.IdnHost &&
                (uri.AbsolutePath.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase) ||
                    index == "enic" && uri.AbsolutePath.StartsWith("/index/page-", StringComparison.OrdinalIgnoreCase)) &&
                uri.AbsolutePath != origin.AbsolutePath)
            .Select(uri => uri!.GetLeftPart(UriPartial.Path))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(10)
            .Select(url => new DiscoveredLink(baseUrl, country, url)).ToArray();
    }
}

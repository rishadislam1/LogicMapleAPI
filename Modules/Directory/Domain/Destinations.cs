namespace LogicMaple.Modules.Directory.Domain;

public sealed record DirectoryEvidence(string Url, DateOnly CheckedOn, string Note);
public sealed record LocalizedName(string Language, string Name);
public sealed record MembershipPeriod(DateOnly From, DateOnly? Until, bool Eu, bool Eea, DirectoryEvidence Evidence);
public sealed record ApplicantClassification(string Code, string Description, DirectoryEvidence Evidence);
public sealed record City(string Code, LocalizedName[] Names);
public sealed record DestinationFacts(LocalizedName[] Names, string Territory, string RecognitionAuthority, string Region,
    MembershipPeriod[] Membership, ApplicantClassification[] ApplicantCategories, City[] Cities, DirectoryEvidence Evidence,
    string? StudentWorkRules = null);
public sealed record Campus(Guid Id, string DestinationCode, string CityCode, LocalizedName[] Names);
public sealed record ExternalIdentifier(string Registry, string Value);
public sealed record Accreditation(string Authority, string Decision, DateOnly From, DateOnly? Until, DirectoryEvidence Evidence);
public sealed record InstitutionFacts(LocalizedName[] Names, string Ownership, string[] OfficialDomains,
    ExternalIdentifier[] ExternalIds, Campus[] Campuses, Accreditation[] Accreditation, DirectoryEvidence Evidence);

public static class CatalogueRules
{
    public static void Validate(DestinationFacts facts, DateOnly today)
    {
        Names(facts.Names);
        Require(facts.StudentWorkRules == null || Short(facts.StudentWorkRules), "Supply a short sourced student work rule.");
        Require(Short(facts.Territory) && Short(facts.RecognitionAuthority) && Short(facts.Region), "Supply territory, authority and region.");
        Evidence(facts.Evidence, today);
        foreach (var city in Bounded(facts.Cities))
        {
            Require(Key(city.Code), "Use a lowercase city key.");
            Names(city.Names);
        }
        Unique(facts.Cities.Select(c => c.Code), "city");
        foreach (var category in Bounded(facts.ApplicantCategories))
        {
            Require(Key(category.Code) && Short(category.Description), "Supply a category key and description.");
            Evidence(category.Evidence, today);
        }
        Unique(facts.ApplicantCategories.Select(c => c.Code), "category");
        var membership = Bounded(facts.Membership).OrderBy(p => p.From).ToArray();
        for (var i = 0; i < membership.Length; i++)
        {
            var p = membership[i];
            Require(p.From != default && (!p.Eu || p.Eea) && (p.Until is null || p.Until > p.From), "Invalid membership period.");
            Require(i == 0 || membership[i - 1].Until is { } end && end <= p.From, "Membership periods overlap.");
            Evidence(p.Evidence, today);
        }
    }

    public static void Validate(InstitutionFacts facts, DateOnly today)
    {
        Names(facts.Names);
        Require(Short(facts.Ownership), "Supply ownership.");
        Evidence(facts.Evidence, today);
        foreach (var domain in Bounded(facts.OfficialDomains))
            Require(domain is { Length: <= 253 } && domain.Contains('.') && Uri.CheckHostName(domain) == UriHostNameType.Dns,
                "Use a DNS hostname for each official domain.");
        Unique(facts.OfficialDomains, "domain");
        foreach (var id in Bounded(facts.ExternalIds))
            Require(Short(id.Registry) && Short(id.Value), "Supply the registry and identifier.");
        Unique(facts.ExternalIds.Select(id => id.Registry + "\0" + id.Value), "registry identifier");
        foreach (var campus in Bounded(facts.Campuses))
        {
            Require(campus.Id != Guid.Empty && Country.NormalizeCode(campus.DestinationCode) == campus.DestinationCode && Key(campus.CityCode),
                "Supply a campus identity, destination and city.");
            Names(campus.Names);
        }
        Unique(facts.Campuses.Select(c => c.Id.ToString()), "campus");
        foreach (var item in Bounded(facts.Accreditation))
        {
            Require(Short(item.Authority) && Short(item.Decision) && item.From != default &&
                (item.Until is null || item.Until > item.From), "Invalid accreditation record.");
            Evidence(item.Evidence, today);
        }
    }

    private static T[] Bounded<T>(T[]? values)
    {
        Require(values is { Length: <= 100 } && values.All(v => v is not null), "Supply at most 100 non-null records per group.");
        return values!;
    }

    private static void Names(LocalizedName[] names)
    {
        Require(Bounded(names).Length > 0, "Supply at least one name.");
        foreach (var name in names)
            Require(name.Language is { Length: >= 2 and <= 35 } &&
                name.Language.Split('-').All(token => token.Length > 0 && token.All(char.IsAsciiLetterOrDigit)) &&
                Short(name.Name), "Supply a language tag and printable name.");
        Unique(names.Select(n => n.Language + "\0" + n.Name), "name");
    }

    private static void Evidence(DirectoryEvidence? evidence, DateOnly today) =>
        Require(evidence is not null && evidence.CheckedOn != default && evidence.CheckedOn <= today &&
            Short(evidence.Note) && evidence.Url is { Length: <= 1024 } &&
            Uri.TryCreate(evidence.Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            string.IsNullOrEmpty(uri.UserInfo) && Uri.CheckHostName(uri.Host) == UriHostNameType.Dns,
            "Supply an HTTPS evidence URL, review date and note.");

    public static bool Short(string? value) => value is { Length: > 0 and <= 200 } &&
        !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
    private static bool Key(string? value) => value is { Length: > 0 and <= 40 } &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static void Unique(IEnumerable<string> values, string field) =>
        Require(values.Distinct(StringComparer.OrdinalIgnoreCase).Count() == values.Count(), $"Duplicate {field}.");
    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidCountry(message);
    }
}

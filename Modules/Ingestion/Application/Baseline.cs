using LogicMaple.Modules.Ingestion.Domain;

namespace LogicMaple.Modules.Ingestion.Application;

public sealed record BaselineSource(string Code, string Landing, string Licence, string Attribution, string Category,
    string Language, string Method, string[] Fields, string? Destination = null);

public sealed record BaselineProfile(string Feed, string Destination, int Cycle, string Release)
{
    public BaselineSource Source => Feed switch
    {
        "ror" => new(Feed, "https://doi.org/10.5281/zenodo.6347574", "CC0-1.0",
            "Research Organization Registry. Locations from GeoNames (https://www.geonames.org/), CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/).",
            "institutions", "en", "bulk-file", ["stable-id", "name", "aliases", "locations", "status"]),
        "parcoursup" => new(Feed, "https://data.enseignementsup-recherche.gouv.fr/explore/dataset/fr-esr-cartographie_formations_parcoursup/",
            "Etalab-2.0", "Ministère de l’Enseignement supérieur, de la Recherche et de l’Espace",
            "programmes", "fr", "bulk-file", ["stable-id", "name", "provider", "locations", "qualification", "official-link"], "FR"),
        "discover-uni" => new(Feed, "https://www.hesa.ac.uk/data-and-analysis/discover-uni-dataset",
            "CC-BY-4.0", "HESA (www.hesa.ac.uk), Discover Uni dataset",
            "programmes", "en", "bulk-file", ["stable-id", "name", "provider", "delivery", "qualification", "official-link"], "GB"),
        "deqar" => new(Feed, "https://backend.deqar.eu/webapi/v2/browse/institutions/",
            "ODC-PDDL-1.0", "European Quality Assurance Register for Higher Education (EQAR), DEQAR",
            "institutions", "en", "api", ["stable-id", "name", "locations", "status"]),
        _ => throw new BaselineFailure("unknown-feed")
    };

    public void Validate()
    {
        if (Destination.Length != 2 || !Destination.All(char.IsAsciiLetterUpper) || Cycle is < 2000 or > 2100 ||
            Release.Length is < 1 or > 80 || !Release.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
            Source.Destination is { } country && country != Destination)
            throw new BaselineFailure("invalid-feed-scope");
    }
}

public sealed record BaselineSnapshot(string Feed, string Destination, int Cycle, string Release, string ParserVersion,
    string DatasetUrl, string Licence, string Attribution, string InputHash, string ManifestHash,
    BaselineCandidate[] Candidates, SortedDictionary<string, int> Rejections);
public sealed record BaselineResult(string ManifestHash, BaselineCounts Counts, bool Replay);
public sealed record DiscoveredLink(string Index, string Country, string Url, string State = "pending-review");

public sealed class BaselineFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
}

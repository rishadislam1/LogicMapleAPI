using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LogicMaple.Modules.Ingestion.Application;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.VisualBasic.FileIO;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public static class BaselineReader
{
    public const long MaxBytes = 256L * 1024 * 1024;
    private const long MaxRorJsonBytes = 768L * 1024 * 1024;
    private const int MaxRows = 250_000;
    private const int MaxCandidates = 50_000;
    private const string ParserVersion = "1";
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static async Task<BaselineSnapshot> ReadAsync(BaselineProfile profile, Stream input, CancellationToken ct)
    {
        profile.Validate();
        if (!input.CanSeek || input.Length == 0 ||
            input.Length > (profile.Feed == "ror" ? MaxRorJsonBytes : MaxBytes))
            throw new BaselineFailure("input-size");
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct));
        input.Position = 0;
        var records = new Dictionary<string, BaselineCandidate>(StringComparer.Ordinal);
        var duplicateConflicts = new HashSet<string>(StringComparer.Ordinal);
        var rejects = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var ordinal = 0;
        void Reject(string reason, int count = 1) => rejects[reason] = rejects.GetValueOrDefault(reason) + count;

        void Add(Func<string, BaselineCandidate> read)
        {
            if (++ordinal > MaxRows) throw new BaselineFailure("row-limit");
            BaselineCandidate candidate;
            try { candidate = read(ordinal.ToString(CultureInfo.InvariantCulture)); }
            catch (RejectedRow error) { Reject(error.Message); return; }
            if (duplicateConflicts.Contains(candidate.Key)) { Reject("conflicting-id"); return; }
            if (records.TryGetValue(candidate.Key, out var prior))
            {
                if (JsonSerializer.Serialize(prior with { Pointer = "" }, Json) ==
                    JsonSerializer.Serialize(candidate with { Pointer = "" }, Json))
                    Reject("duplicate-id");
                else
                {
                    records.Remove(candidate.Key);
                    duplicateConflicts.Add(candidate.Key);
                    Reject("conflicting-id", 2);
                }
                return;
            }
            if (records.Count == MaxCandidates) throw new BaselineFailure("candidate-limit");
            records.Add(candidate.Key, candidate);
        }

        try
        {
            using var archive = IsArchive(input) ? new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true) : null;
            using var entry = archive == null ? null : SelectEntry(archive, profile.Feed).Open();
            var source = entry ?? input;
            if (profile.Feed == "discover-uni")
            {
                ReadDiscoverUni(source, Add, ct);
            }
            else if (profile.Feed == "ror" || IsJsonArray(source))
            {
                await foreach (var row in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(source, Json, ct))
                    Add(pointer => Parse(profile, row, pointer));
            }
            else
            {
                if (source.Length > 16 * 1024 * 1024) throw new BaselineFailure("page-size");
                using var page = await JsonDocument.ParseAsync(source, new JsonDocumentOptions { MaxDepth = 24 }, ct);
                if (page.RootElement.ValueKind != JsonValueKind.Object ||
                    !page.RootElement.TryGetProperty("results", out var rows) || rows.ValueKind != JsonValueKind.Array)
                    throw new BaselineFailure("unsupported-schema");
                foreach (var row in rows.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    Add(pointer => Parse(profile, row, pointer));
                }
            }
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or MalformedLineException or DecoderFallbackException)
        {
            throw new BaselineFailure("malformed-export");
        }
        if (ordinal == 0) throw new BaselineFailure("empty-export");
        var candidates = records.Values.OrderBy(c => c.Key, StringComparer.Ordinal).ToArray();
        var sourceInfo = profile.Source;
        var snapshot = new BaselineSnapshot(profile.Feed, profile.Destination, profile.Cycle, profile.Release, ParserVersion,
            sourceInfo.Landing, sourceInfo.Licence, sourceInfo.Attribution, digest, "", candidates, rejects);
        return snapshot with { ManifestHash = Hash(snapshot) };
    }

    public static string Hash(BaselineSnapshot snapshot) => SnapshotExtractor.Hash(
        JsonSerializer.SerializeToUtf8Bytes(snapshot with { ManifestHash = "" }, Json));

    private static bool IsArchive(Stream stream)
    {
        var first = stream.ReadByte();
        var second = stream.ReadByte();
        stream.Position = 0;
        return first == 'P' && second == 'K';
    }

    private static bool IsJsonArray(Stream stream)
    {
        var first = stream.ReadByte();
        while (first is ' ' or '\r' or '\n' or '\t') first = stream.ReadByte();
        stream.Position = 0;
        return first == '[';
    }

    private static ZipArchiveEntry SelectEntry(ZipArchive archive, string feed)
    {
        if (archive.Entries.Count > 150) throw new BaselineFailure("archive-entry-limit");
        var candidates = archive.Entries.Where(e => feed switch
        {
            "discover-uni" => e.Name.Equals("KISCOURSE.csv", StringComparison.OrdinalIgnoreCase),
            "ror" => e.Name.EndsWith("-ror-data.json", StringComparison.OrdinalIgnoreCase) ||
                e.Name.EndsWith("-ror-data_schema_v2.json", StringComparison.OrdinalIgnoreCase),
            _ => false
        }).ToArray();
        var versionTwo = candidates.Where(e => e.Name.EndsWith("_schema_v2.json", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (versionTwo.Length != 0) candidates = versionTwo;
        if (candidates is not [var entry] || entry.Length == 0 ||
            entry.Length > (feed == "ror" ? MaxRorJsonBytes : MaxBytes) || entry.CompressedLength == 0 ||
            entry.Length / entry.CompressedLength > 400)
            throw new BaselineFailure("unsupported-archive");
        return entry;
    }

    private static BaselineCandidate Parse(BaselineProfile profile, JsonElement row, string pointer) => profile.Feed switch
    {
        "ror" => Ror(profile, row, "json/row/" + pointer),
        "parcoursup" => Parcoursup(profile, row, "json/row/" + pointer),
        "deqar" => Deqar(profile, row, "results/row/" + pointer),
        _ => throw new BaselineFailure("unsupported-schema")
    };

    private static BaselineCandidate Ror(BaselineProfile profile, JsonElement row, string pointer)
    {
        if (Member(row, "names").ValueKind != JsonValueKind.Array || Member(row, "locations").ValueKind != JsonValueKind.Array ||
            Member(row, "types").ValueKind != JsonValueKind.Array)
            throw new RejectedRow("unsupported-ror-schema");
        var id = Scalar(row, "id");
        if (id is not { Length: 25 } || !id.StartsWith("https://ror.org/0", StringComparison.Ordinal) ||
            !id[16..].All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)) || !id[^2..].All(char.IsAsciiDigit))
            throw new RejectedRow("invalid-ror-id");
        var inCountry = Items(row, "locations").Select(l => Member(l, "geonames_details"))
            .Where(geo => Scalar(geo, "country_code") == profile.Destination).ToArray();
        if (inCountry.Length == 0) throw new RejectedRow("outside-destination");
        if (!Texts(row, "types").Contains("education")) throw new RejectedRow("non-teaching-type");
        var status = Scalar(row, "status");
        if (status is not ("active" or "inactive" or "withdrawn")) throw new RejectedRow("invalid-ror-status");
        var names = Items(row, "names").ToArray();
        var display = names.Where(n => Texts(n, "types").Contains("ror_display")).ToArray();
        if (display.Length != 1) throw new RejectedRow("missing-ror-display");
        var name = Required(Scalar(display[0], "value"));
        return new(id, name, null, null, "organization",
            status == "active" ? "education-candidate" : status, id,
            Canonical(names.Where(n => Texts(n, "types").Any(t => t is "alias" or "label"))
                .Select(n => Scalar(n, "value")).Where(value => value != name)),
            Canonical(inCountry.Select(geo => Scalar(geo, "name"))), null, null, pointer);
    }

    private static BaselineCandidate Parcoursup(BaselineProfile profile, JsonElement row, string pointer)
    {
        if (Scalar(row, "annee") != profile.Cycle.ToString(CultureInfo.InvariantCulture)) throw new RejectedRow("outside-cycle");
        if (Scalar(row, "pays") is { Length: > 0 } country && country != "France") throw new RejectedRow("outside-destination");
        var provider = Scalar(row, "etab_uai");
        var offer = Scalar(row, "gta");
        if (provider is not { Length: 8 } || !provider[..7].All(char.IsAsciiDigit) || !char.IsAsciiLetterUpper(provider[7]) ||
            offer is not { Length: > 0 and <= 16 } || !offer.All(char.IsAsciiDigit))
            throw new RejectedRow("invalid-parcoursup-id");
        var link = Scalar(row, "fiche");
        if (!SourceTerms.SafeUrl(link) || new Uri(link!).IdnHost is not ("dossierappel.parcoursup.fr" or "dossier.parcoursup.fr"))
            throw new RejectedRow("invalid-parcoursup-evidence");
        var titles = Canonical(Texts(row, "nm"));
        var name = Required(titles.FirstOrDefault() ?? Scalar(row, "nmc"));
        return new(provider + ":" + offer, name, provider, Required(Scalar(row, "etab_nom")), "course-offer",
            "catalogue-listing", link, titles.Where(t => t != name).ToArray(),
            Canonical([Scalar(row, "commune"), Scalar(row, "region")]), null, Canonical(Texts(row, "tf")).FirstOrDefault(), pointer);
    }

    private static void ReadDiscoverUni(Stream stream, Action<Func<string, BaselineCandidate>> add, CancellationToken ct)
    {
        using var csv = new TextFieldParser(stream, new UTF8Encoding(false, true), detectEncoding: true, leaveOpen: true);
        csv.SetDelimiters(",");
        var headers = csv.ReadFields() ?? [];
        if (headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length) throw new BaselineFailure("duplicate-columns");
        var index = headers.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.OrdinalIgnoreCase);
        if (!new[] { "PUBUKPRN", "KISCOURSEID", "KISMODE", "TITLE" }.All(index.ContainsKey))
            throw new BaselineFailure("unsupported-discover-uni-schema");
        while (!csv.EndOfData)
        {
            ct.ThrowIfCancellationRequested();
            var line = csv.LineNumber;
            var row = csv.ReadFields() ?? [];
            if (row.Length != headers.Length) throw new BaselineFailure("malformed-export");
            string? Value(string field) => index.TryGetValue(field, out var i) && row[i].Length > 0 ? row[i] : null;
            add(_ =>
            {
                var provider = Value("PUBUKPRN");
                var id = Value("KISCOURSEID");
                var mode = Value("KISMODE") switch
                {
                    "1" or "01" => "full-time", "2" or "02" => "part-time", _ => throw new RejectedRow("unknown-study-mode")
                };
                if (provider is not { Length: 8 } || !provider.All(char.IsAsciiDigit) ||
                    !Clean(id, 50) || id!.Contains('/') || id.Contains('\\') || id is "." or "..")
                    throw new RejectedRow("invalid-discover-uni-id");
                var pathMode = mode == "full-time" ? "FullTime" : "PartTime";
                var link = $"https://discoveruni.gov.uk/course-details/{provider}/{Uri.EscapeDataString(id)}/{pathMode}/";
                return new($"{provider}:{id}:{mode}", Required(Value("TITLE")), provider, null, "undergraduate-course",
                    "catalogue-listing", link, Canonical([Value("TITLEW")]), [], mode, Optional(Value("KISAIM")), $"KISCOURSE.csv/line/{line}");
            });
        }
    }

    private static BaselineCandidate Deqar(BaselineProfile profile, JsonElement row, string pointer)
    {
        if (Member(row, "other_provider").ValueKind == JsonValueKind.True)
            throw new RejectedRow("non-teaching-type");
        var id = Scalar(row, "deqar_id");
        if (id is not { Length: >= 11 and <= 22 } || !id.StartsWith("DEQARINST", StringComparison.Ordinal) ||
            !id[9..].All(char.IsAsciiDigit))
            throw new RejectedRow("invalid-deqar-id");
        string country;
        try { country = new RegionInfo(profile.Destination).EnglishName; }
        catch (ArgumentException) { throw new BaselineFailure("invalid-deqar-destination"); }
        if (!Texts(row, "country").Contains(country, StringComparer.OrdinalIgnoreCase))
            throw new RejectedRow("outside-destination");
        return new(id, Required(Scalar(row, "name_primary")), null, null, "quality-assurance-provider",
            "qa-report-indexed", null, [],
            Canonical(Items(row, "place").Where(p => Scalar(p, "country") == country).Select(p => Scalar(p, "city"))),
            null, null, pointer);
    }

    private static JsonElement Member(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var found) ? found : default;

    private static IEnumerable<JsonElement> Items(JsonElement value, string key) =>
        Member(value, key) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    private static IEnumerable<string> Texts(JsonElement value, string key) =>
        Items(value, key).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!);

    private static string? Scalar(JsonElement value, string key) => Member(value, key) switch
    {
        { ValueKind: JsonValueKind.String } field => field.GetString(),
        { ValueKind: JsonValueKind.Number } field => field.GetRawText(),
        _ => null
    };

    private static bool Clean(string? value, int max) => value != null && value.Length <= max && NormalizeEvidence.Printable(value) &&
        !NormalizeEvidence.IsInstruction(value);

    private static string Required(string? value) => Clean(value, 240) ? value!.Trim() : throw new RejectedRow("invalid-field");
    private static string? Optional(string? value) => Clean(value, 240) ? value!.Trim() : null;
    private static string[] Canonical(IEnumerable<string?> values) => values.Select(Optional).OfType<string>()
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(32).ToArray();

    private sealed class RejectedRow(string reason) : Exception(reason);
}

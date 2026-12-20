using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.VisualBasic.FileIO;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public sealed class SnapshotExtractor(IOcrText ocr, ISchemaExtraction ai)
{
    private const int MaxRows = 200;
    internal const int MaxText = 96_000;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private sealed record Cell(string Value, string Locator, int Offset = 0, bool JsonNumber = false);

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string[] Columns(ExtractRequest input) => input.Fields.Select(f => f.Column)
        .Concat(new[] { input.NameColumn, input.IdColumn, input.CampusColumn, input.StatusColumn }.OfType<string>())
        .Distinct(StringComparer.Ordinal).ToArray();

    public static CultureInfo Validate(ExtractRequest input)
    {
        if (input.Run == Guid.Empty || input.Page < 0 || input.Cycle is < 2000 or > 2100 ||
            input.Locale is not { Length: > 1 and <= 20 } ||
            input.Method is not ("deterministic" or "ocr" or "schema") || input.SubjectKind is not ("programme" or "institution") ||
            input.Fields is not { Length: > 0 and <= 32 } ||
            input.Fields.Any(f => f == null || !Identifier(f.Field) || f.Kind is not ("fee" or "date" or "language" or "condition" or "text")
                || f.Currency?.Length > 3 || f.Zone?.Length > 80) ||
            input.Fields.Select(f => f.Field).Distinct().Count() != input.Fields.Length ||
            !Identifier(input.NameColumn) || !Columns(input).All(Identifier))
            throw new ReconciliationFailure("invalid-extraction-profile");
        try { return CultureInfo.GetCultureInfo(input.Locale); }
        catch (CultureNotFoundException) { throw new ReconciliationFailure("invalid-locale"); }
    }

    private static bool Identifier(string? key) => key is { Length: > 0 and <= 64 }
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.');

    public async Task<ExtractedSubject[]> ExtractAsync(ExtractRequest input, FeedFormat format, byte[] body, string digest, CancellationToken ct)
    {
        var culture = Validate(input);
        if (body.Length == 0 || (format == FeedFormat.Image ? body.Length > 1_048_576 : body.Length > MaxText))
            throw new ReconciliationFailure("snapshot-size");
        var columns = Columns(input);
        try
        {
            var rows = input.Method switch
            {
                "ocr" when format == FeedFormat.Image => Labelled(await ocr.ReadAsync(body, ct), "ocr-transcript"),
                "schema" when format is FeedFormat.Html or FeedFormat.Xml or FeedFormat.Pdf
                    => await GroundedAsync(Readable(format, body), columns, ct),
                "deterministic" when format is FeedFormat.Api or FeedFormat.Json => JsonRows(Utf8.GetString(body), columns),
                "deterministic" when format == FeedFormat.Csv => CsvRows(Utf8.GetString(body).TrimStart('\uFEFF'), columns),
                "deterministic" when format is FeedFormat.Html or FeedFormat.Pdf or FeedFormat.Xml => Labelled(Readable(format, body), "decoded-text"),
                _ => throw new ReconciliationFailure("unsupported-extraction-method")
            };
            if (rows.Count is 0 or > MaxRows) throw new ReconciliationFailure("extraction-row-count");
            return rows.Select(row => Subject(row, input, culture, digest)).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or MalformedLineException or System.Xml.XmlException)
        {
            throw new ReconciliationFailure("invalid-source-structure");
        }
    }

    private static ExtractedSubject Subject(Dictionary<string, Cell> row, ExtractRequest input, CultureInfo culture, string digest)
    {
        Cell? Get(string? key) => key == null ? null : row.GetValueOrDefault(key);
        string Identity(string? key, bool required)
        {
            var value = Get(key)?.Value.Trim() ?? "";
            if (value.Length == 0 && !required) return value;
            if (value.Length > 200 || !NormalizeEvidence.Printable(value) || NormalizeEvidence.IsInstruction(value))
                throw new ReconciliationFailure("invalid-source-identity");
            return value;
        }
        var name = Identity(input.NameColumn, true);
        var id = Identity(input.IdColumn, false);
        var campus = Identity(input.CampusColumn, false);
        var status = Identity(input.StatusColumn, false);
        var withdrawn = input.Method == "deterministic" && status?.ToLowerInvariant() is ("withdrawn" or "retiré" or "zurückgezogen");
        if (withdrawn && id.Length == 0) throw new ReconciliationFailure("withdrawal-requires-stable-id");
        var fields = input.Fields.Select(f =>
        {
            var cell = Get(f.Column);
            if (cell == null) return new FieldProposal(f.Field, null, null, 0, "missing-value", new("absent", 0, 0, digest));
            if (cell.Value.Length > 2000) return new FieldProposal(f.Field, null, null, 0, "value-too-long",
                new(cell.Locator, cell.Offset, cell.Value.Length, digest));
            var region = cell.JsonNumber ? CultureInfo.InvariantCulture : culture;
            var normalized = NormalizeEvidence.Field(f, cell.Value, region, input.Method == "ocr",
                new(cell.Locator, cell.Offset, cell.Value.Length, digest));
            return input.Method == "schema" && normalized.Value != null
                ? normalized with { Confidence = 70, Issue = "schema-review" }
                : normalized;
        }).ToArray();
        var identity = new[] { ("name", input.NameColumn), ("stable-id", input.IdColumn),
            ("campus", input.CampusColumn), ("status", input.StatusColumn) }
            .Where(pair => Get(pair.Item2) is { Value.Length: > 0 and <= 2000 })
            .Select(pair =>
            {
                var cell = Get(pair.Item2)!;
                return new IdentityEvidence(pair.Item1, cell.Value, new(cell.Locator, cell.Offset, cell.Value.Length, digest));
            }).ToArray();
        return new(id.Length == 0 ? null : id, name, campus, withdrawn, fields, identity);
    }

    private static List<Dictionary<string, Cell>> JsonRows(string text, string[] columns, bool strict = false)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement;
        var prefix = "";
        if (!strict && root.ValueKind == JsonValueKind.Object && root.TryGetProperty("items", out var items))
        {
            root = items;
            prefix = "/items";
        }
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > MaxRows)
            throw new ReconciliationFailure("invalid-source-structure");
        return root.EnumerateArray().Select((item, index) =>
        {
            if (item.ValueKind != JsonValueKind.Object) throw new ReconciliationFailure("invalid-source-structure");
            var properties = item.EnumerateObject().ToArray();
            if (properties.Select(p => p.Name).Distinct().Count() != properties.Length)
                throw new ReconciliationFailure("duplicate-column");
            if (strict && properties.Any(p => !columns.Contains(p.Name) || p.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)))
                throw new ReconciliationFailure("invalid-schema-output");
            var row = new Dictionary<string, Cell>(StringComparer.Ordinal);
            foreach (var column in columns)
            {
                var parent = $"{prefix}/{index}";
                if (item.TryGetProperty(column, out var direct))
                {
                    if (Scalar(direct, $"{parent}/{column}") is { } cell) row.Add(column, cell);
                }
                else if (!strict && column.Contains('.') && Nested(item, column, parent) is { } nested)
                    row.Add(column, nested);
            }
            return row;
        }).ToList();
    }

    private static Cell? Scalar(JsonElement element, string path) =>
        element.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? new(element.ToString(), path, JsonNumber: element.ValueKind == JsonValueKind.Number) : null;

    private static Cell? Nested(JsonElement item, string column, string path)
    {
        foreach (var segment in column.Split('.'))
        {
            if (item.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index < item.GetArrayLength())
                item = item[index];
            else if (item.ValueKind == JsonValueKind.Object)
            {
                var candidates = item.EnumerateObject().Where(p => p.NameEquals(segment)).ToArray();
                if (candidates.Length > 1) throw new ReconciliationFailure("duplicate-column");
                if (candidates.Length == 0) return null;
                item = candidates[0].Value;
            }
            else return null;
            path += "/" + segment;
        }
        return Scalar(item, path);
    }

    private static List<Dictionary<string, Cell>> CsvRows(string text, string[] columns)
    {
        using var parser = new TextFieldParser(new StringReader(text));
        parser.SetDelimiters(",");
        parser.TrimWhiteSpace = false;
        var headers = parser.ReadFields() ?? [];
        if (headers.Distinct().Count() != headers.Length) throw new ReconciliationFailure("duplicate-column");
        var result = new List<Dictionary<string, Cell>>();
        while (!parser.EndOfData && result.Count <= MaxRows)
        {
            var fields = parser.ReadFields() ?? [];
            if (fields.Length != headers.Length) throw new ReconciliationFailure("invalid-source-structure");
            var row = new Dictionary<string, Cell>(StringComparer.Ordinal);
            for (var i = 0; i < headers.Length; i++)
                if (columns.Contains(headers[i])) row.Add(headers[i], new(fields[i], $"csv/{result.Count + 2}/{i + 1}"));
            result.Add(row);
        }
        return result;
    }

    private static string Readable(FeedFormat format, byte[] body)
    {
        if (format == FeedFormat.Pdf)
        {
            using var doc = UglyToad.PdfPig.PdfDocument.Open(body);
            if (doc.NumberOfPages > 20) throw new ReconciliationFailure("snapshot-size");
            return string.Join("\n\n", doc.GetPages().Select(page => UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor.ContentOrderTextExtractor.GetText(page)));
        }
        if (format == FeedFormat.Html)
        {
var doc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(Utf8.GetString(body));
            foreach (var node in doc.QuerySelectorAll("script,style,template,noscript")) node.Remove();
            return doc.Body?.TextContent ?? "";
        }
        using var reader = System.Xml.XmlReader.Create(new MemoryStream(body), new()
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxText
        });
        var xml = XDocument.Load(reader);
        return string.Join("\n", xml.Descendants().Where(e => !e.HasElements).Select(e => e.Name.LocalName + ": " + e.Value));
    }

    private static List<Dictionary<string, Cell>> Labelled(string text, string prefix)
    {
        if (text.Length > MaxText) throw new ReconciliationFailure("snapshot-size");
        var rows = new List<Dictionary<string, Cell>>();
        var row = new Dictionary<string, Cell>(StringComparer.Ordinal);
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                if (row.Count > 0) rows.Add(row);
                row = new(StringComparer.Ordinal);
                continue;
            }
            var split = line.IndexOf(':');
            if (split < 1) continue;
            var key = line[..split].Trim();
            if (!Identifier(key)) continue;
            if (!row.TryAdd(key, new(line[(split + 1)..], $"{prefix}/line/{i + 1}", split + 1)))
                throw new ReconciliationFailure("duplicate-column");
        }
        if (row.Count > 0) rows.Add(row);
        return rows;
    }

    private async Task<List<Dictionary<string, Cell>>> GroundedAsync(string source, string[] columns, CancellationToken ct)
    {
        if (source.Length > MaxText) throw new ReconciliationFailure("snapshot-size");
        if (NormalizeEvidence.IsInstruction(source)) throw new ReconciliationFailure("instruction-like-text");
        var output = await ai.StructureAsync(source, columns, ct);
        var rows = JsonRows(output, columns, strict: true);
        foreach (var row in rows)
        {
            foreach (var (key, cell) in row.ToArray())
            {
                var offset = source.IndexOf(cell.Value, StringComparison.Ordinal);
                if (!NormalizeEvidence.Printable(cell.Value) || offset < 0 ||
                    source.IndexOf(cell.Value, offset + cell.Value.Length, StringComparison.Ordinal) >= 0)
                    throw new ReconciliationFailure("ungrounded-schema-output");
                row[key] = new(cell.Value, "decoded-text", offset);
            }
        }
        return rows;
    }
}

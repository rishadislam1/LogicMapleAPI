using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using LogicMaple.Modules.Ingestion.Application;
using Microsoft.VisualBasic.FileIO;
using UglyToad.PdfPig;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public static class FeedParser
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MaxRows = 100_000;
    private const long ExpandedLimit = 24 * 1024 * 1024;

    public static ParsedPage Parse(FeedFormat format, byte[] content)
    {
        if (content.Length == 0) throw new AcquisitionFailure("malformed-file");
        try
        {
            return format switch
            {
                FeedFormat.Api or FeedFormat.Json => JsonPage(format, content),
                FeedFormat.Csv => Csv(content),
                FeedFormat.Xml => new(Xml(content).Root!.Elements().Take(MaxRows + 1).Count(), null, []),
                FeedFormat.Sitemap => Sitemap(content),
                FeedFormat.Spreadsheet => Spreadsheet(content),
                FeedFormat.Html => Html(content),
                FeedFormat.Pdf => Pdf(content),
                FeedFormat.Image when IsPng(content) => new(1, null, []),
                FeedFormat.Image => throw new AcquisitionFailure("unsupported-image"),
                _ => throw new AcquisitionFailure("unsupported-format")
            };
        }
        catch (Exception e) when (e is JsonException or XmlException or InvalidDataException or DecoderFallbackException or
            MalformedLineException or ArgumentException or FormatException or InvalidOperationException or NotSupportedException)
        {
            throw new AcquisitionFailure("malformed-file");
        }
    }

    internal static bool IsPng(byte[] content)
    {
        if (content.Length is < 33 or > 1_048_576 ||
            !content.AsSpan(0, 16).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82 })) return false;
        var width = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan(16, 4));
        var height = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan(20, 4));
        return width is > 0 and <= 4096 && height is > 0 and <= 4096;
    }

    private static ParsedPage JsonPage(FeedFormat format, byte[] bytes)
    {
        using var data = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = data.RootElement;
        if (format == FeedFormat.Json && root.ValueKind == JsonValueKind.Array) return new(root.GetArrayLength(), null, []);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("items", out var items) ||
            items.ValueKind != JsonValueKind.Array) throw new AcquisitionFailure("malformed-file");
        string? url = null;
        if (root.TryGetProperty("next", out var next) && next.ValueKind != JsonValueKind.Null)
        {
            if (next.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(next.GetString()) ||
                next.GetString()!.Length > 2048) throw new AcquisitionFailure("invalid-next");
            url = next.GetString();
        }
        return new(items.GetArrayLength(), url, []);
    }

    private static ParsedPage Csv(byte[] bytes)
    {
        using var text = new StringReader(Utf8.GetString(bytes).TrimStart('\uFEFF'));
        using var reader = new TextFieldParser(text);
        reader.SetDelimiters(",");
        reader.HasFieldsEnclosedInQuotes = true;
        var headers = reader.ReadFields();
        if (headers is not { Length: > 0 and <= 256 } || headers.Any(string.IsNullOrWhiteSpace) ||
            headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
            throw new AcquisitionFailure("malformed-file");
        var rows = 0;
        while (!reader.EndOfData)
        {
            if (reader.ReadFields()?.Length != headers.Length || ++rows > MaxRows)
                throw new AcquisitionFailure("malformed-file");
        }
        return new(rows, null, []);
    }

    private static XDocument Xml(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return Xml(stream);
    }
    private static XDocument Xml(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ExpandedLimit
        });
        return XDocument.Load(reader);
    }

    private static ParsedPage Sitemap(byte[] bytes)
    {
        var root = Xml(bytes).Root!;
        if (root.Name.LocalName is not ("urlset" or "sitemapindex")) throw new AcquisitionFailure("malformed-file");
        var addresses = root.Elements().Select(x => x.Element(root.Name.Namespace + "loc")?.Value.Trim())
            .Where(Domain.SourceTerms.SafeUrl).Select(x => x!).Distinct(StringComparer.Ordinal).Take(1001).ToArray();
        if (addresses.Length > 1000) throw new AcquisitionFailure("sitemap-limit");
        return new(addresses.Length, null, addresses);
    }

    private static ParsedPage Spreadsheet(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var expanded = 0L;
        if (zip.Entries.Count > 512 || zip.GetEntry("[Content_Types].xml") == null ||
            zip.GetEntry("xl/workbook.xml") == null) throw new AcquisitionFailure("malformed-file");
        foreach (var entry in zip.Entries)
        {
            if (entry.IsEncrypted || entry.Length > ExpandedLimit - expanded ||
                entry.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                throw new AcquisitionFailure("unsafe-spreadsheet");
            expanded += entry.Length;
        }
        var worksheets = zip.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)
            && x.FullName.EndsWith(".xml", StringComparison.Ordinal)).ToArray();
        if (worksheets.Length is 0 or > 32) throw new AcquisitionFailure("malformed-file");
        var rows = 0;
        foreach (var worksheet in worksheets)
        {
            using var xml = worksheet.Open();
            var root = Xml(xml).Root!;
            if (root.Name.LocalName != "worksheet") throw new AcquisitionFailure("malformed-file");
            rows += root.Element(root.Name.Namespace + "sheetData")?.Elements(root.Name.Namespace + "row").Count() ?? 0;
            if (rows > MaxRows) throw new AcquisitionFailure("record-limit");
        }
        return new(rows, null, []);
    }

    private static ParsedPage Html(byte[] bytes)
    {
        var document = new HtmlParser().ParseDocument(Utf8.GetString(bytes));
        var candidates = document.QuerySelectorAll("a[href]").Select(a => a.GetAttribute("href"))
            .Where(href => href is { Length: > 0 and <= 2048 }).Select(href => href!).Distinct().Take(1000).ToArray();
        var next = document.QuerySelector("link[rel~=next], a[rel~=next]")?.GetAttribute("href");
        return new(document.QuerySelectorAll("table tr, article").Length, next, candidates);
    }

    private static ParsedPage Pdf(byte[] bytes)
    {
        if (!bytes.AsSpan().StartsWith("%PDF-"u8)) throw new AcquisitionFailure("malformed-file");
        try
        {
            using var doc = PdfDocument.Open(bytes);
            if (doc.NumberOfPages is < 1 or > 100) throw new AcquisitionFailure("pdf-page-limit");
            var pages = doc.GetPages().Count(page => !string.IsNullOrWhiteSpace(page.Text));
            if (pages == 0) throw new AcquisitionFailure("pdf-no-text");
            return new(pages, null, []);
        }
        catch (Exception error) when (error.GetType().Namespace?.StartsWith("UglyToad.PdfPig", StringComparison.Ordinal) == true)
        { throw new AcquisitionFailure("malformed-file"); }
    }
}

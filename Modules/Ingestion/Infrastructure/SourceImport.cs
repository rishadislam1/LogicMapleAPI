using System.Security.Cryptography;
using System.Text.Json;
using LogicMaple.Modules.Ingestion.Domain;
using Microsoft.EntityFrameworkCore;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

/// <summary>A reviewed JSON file kept in the database: inventories, mapping templates and review notes.</summary>
public sealed record SourceDocument(string Country, string Name, string Sha256, string Content, DateTimeOffset ImportedAt);

public sealed record SourceImportResult(int Documents, int Sources, int Skipped);

public static class SourceImport
{
    /// <summary>
    /// Loads data/sources into the database. Inventory entries become sources without any rights terms or
    /// approval, so nothing can be collected from them until an administrator adds and approves terms.
    /// Running it again updates changed files and never touches an existing source.
    /// </summary>
    public static async Task<SourceImportResult> RunAsync(IngestionDb db, string folder, TimeProvider clock, CancellationToken ct)
    {
        var files = Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0) throw new ArgumentException("No JSON files were found.");
        var known = await db.Documents.ToDictionaryAsync(x => (x.Country, x.Name), ct);
        var codes = (await db.Sources.Select(x => x.Code).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        int documents = 0, sources = 0, skipped = 0;
        foreach (var file in files)
        {
            if (new FileInfo(file).Length > 2_000_000) throw new ArgumentException($"{file} is too large.");
            var bytes = await File.ReadAllBytesAsync(file, ct);
            var parent = Path.GetFileName(Path.GetDirectoryName(file))!;
            var country = parent is { Length: 2 } && parent.All(char.IsAsciiLetterUpper) ? parent : "";
            var name = Path.GetFileName(file);
            var content = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('﻿');
            using var json = JsonDocument.Parse(content);
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!known.TryGetValue((country, name), out var current))
            {
                db.Documents.Add(new(country, name, sha, content, clock.GetUtcNow()));
                documents++;
            }
            else if (current.Sha256 != sha)
            {
                db.Entry(current).CurrentValues.SetValues(current with { Sha256 = sha, Content = content, ImportedAt = clock.GetUtcNow() });
                documents++;
            }
            if (country.Length == 0 || name != "inventory.v1.json") continue;
            foreach (var entry in json.RootElement.GetProperty("sources").EnumerateArray())
            {
                string Text(string key) => entry.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";
                var code = Text("id");
                if (codes.Contains(code)) continue;
                var publisher = Text("publisher");
                var title = $"{publisher} · {Text("category")}";
                var source = Source.Register(Guid.NewGuid(), code, title[..Math.Min(title.Length, 200)],
                    publisher[..Math.Min(publisher.Length, 200)], country, null);
                if (source == null) { skipped++; continue; }
                codes.Add(code);
                db.Sources.Add(source);
                sources++;
            }
        }
        await db.SaveChangesAsync(ct);
        return new(documents, sources, skipped);
    }
}

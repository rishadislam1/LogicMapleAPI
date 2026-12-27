using System.Text;
using System.Text.RegularExpressions;

namespace LogicMaple.Tools.CsvCleanup;

public sealed record CleanOptions(
    IReadOnlyList<(string Source, string Target)> Mapping,
    IReadOnlyList<string> Keys,
    bool IgnoreCase = false,
    bool KeepDuplicates = false);

public sealed record Duplicate(int Line, int DuplicateOfLine, IReadOnlyList<string> Key);

public sealed record Issue(int Line, string Message);

public sealed record Report(
    string Version, string Status, int InputRows, int OutputRows, int DuplicateRows, int DuplicatesRemoved,
    int EmptyKeyRows, int TrimmedCells, int NeutralizedCells, IReadOnlyList<string> Columns,
    IReadOnlyList<string> Keys, IReadOnlyList<Duplicate> Duplicates, IReadOnlyList<Issue> Issues);

public sealed record CleanResult(Report Report, IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public bool Valid => Report.Status == "ok";
}

public sealed partial class Cleaner
{
    public static string Version { get; } = typeof(Cleaner).Assembly.GetName().Version!.ToString(3);

    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[+-]?[0-9]+([.,][0-9]+)?$")]
    private static partial Regex Number();

    public static string Normalize(string value) =>
        Spaces().Replace(value.Replace("\r\n", "\n").Replace('\r', '\n'), " ").Trim();

    /// <summary>Spreadsheets run cells that start like a formula. Plain signed numbers are left alone.</summary>
    public static string Neutralize(string value)
    {
        if (value.Length == 0 || Number().IsMatch(value)) return value;
        return value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '＝' or '＋' or '－' or '＠'
            ? "'" + value
            : value;
    }

    public static CleanResult Clean(IReadOnlyList<CsvRecord> records, CleanOptions options)
    {
        var issues = new List<Issue>();
        if (records.Count == 0) return Invalid([new(1, "The file is empty.")], 0);

        var header = records[0].Fields.Select(Normalize).ToArray();
        var rows = records.Count - 1;
        if (header.Any(string.IsNullOrEmpty)) issues.Add(new(records[0].Line, "A column has no name."));
        foreach (var name in header.GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Count() > 1))
            issues.Add(new(records[0].Line, $"Column '{name.Key}' appears more than once."));

        var mapping = options.Mapping.Count > 0 ? options.Mapping : header.Select(x => (Source: x, Target: x)).ToArray();
        var picks = new List<int>();
        foreach (var (source, _) in mapping)
        {
            var index = Array.IndexOf(header, source);
            if (index < 0) issues.Add(new(records[0].Line, $"Mapped column '{source}' is not in the file."));
            picks.Add(index);
        }

        var columns = mapping.Select(x => x.Target).ToArray();
        if (columns.Distinct(StringComparer.Ordinal).Count() != columns.Length)
            issues.Add(new(records[0].Line, "Two columns map to the same output name."));

        var keys = options.Keys.Count > 0 ? options.Keys.ToArray() : columns;
        var keyColumns = new List<int>();
        foreach (var key in keys)
        {
            var index = Array.IndexOf(columns, key);
            if (index < 0) issues.Add(new(records[0].Line, $"Key column '{key}' is not in the output columns."));
            keyColumns.Add(index);
        }

        foreach (var record in records.Skip(1))
            if (record.Fields.Count != header.Length)
                issues.Add(new(record.Line, $"Expected {header.Length} fields but found {record.Fields.Count}."));

        if (issues.Count > 0) return Invalid(issues, rows);

        int trimmed = 0, neutralized = 0, emptyKeys = 0, removed = 0;
        string Safe(string value)
        {
            var safe = Neutralize(value);
            if (safe.Length != value.Length) neutralized++;
            return safe;
        }

        var output = new List<IReadOnlyList<string>> { columns.Select(Safe).ToArray() };
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var duplicates = new List<Duplicate>();
        foreach (var record in records.Skip(1))
        {
            var values = new string[picks.Count];
            for (var i = 0; i < picks.Count; i++)
            {
                var original = record.Fields[picks[i]];
                values[i] = Normalize(original);
                if (values[i] != original) trimmed++;
            }

            var key = keyColumns.Select(i => values[i]).ToArray();
            if (key.All(x => x.Length == 0))
                emptyKeys++;
            else
            {
                // Length prefixes keep ("a,b","c") and ("a","b,c") apart.
                var identity = new StringBuilder();
                foreach (var part in key)
                {
                    var comparable = part.Normalize(NormalizationForm.FormC);
                    if (options.IgnoreCase) comparable = comparable.ToUpperInvariant();
                    identity.Append(comparable.Length).Append(':').Append(comparable);
                }
                if (!seen.TryAdd(identity.ToString(), record.Line))
                {
                    duplicates.Add(new(record.Line, seen[identity.ToString()], key));
                    if (!options.KeepDuplicates)
                    {
                        removed++;
                        continue;
                    }
                }
            }
            output.Add(values.Select(Safe).ToArray());
        }

        return new(new(Version, "ok", rows, output.Count - 1, duplicates.Count, removed, emptyKeys, trimmed,
            neutralized, columns, keys, duplicates, []), output);
    }

    public static CleanResult Invalid(IReadOnlyList<Issue> issues, int rows) =>
        new(new(Version, "invalid", rows, 0, 0, 0, 0, 0, 0, [], [], [], issues), []);
}

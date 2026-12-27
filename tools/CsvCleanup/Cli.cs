using System.Text;
using System.Text.Json;

namespace LogicMaple.Tools.CsvCleanup;

public static class Cli
{
    public const int Ok = 0, Usage = 2, InvalidInput = 3, UnsafeTarget = 4, IoFailure = 5, NotLicensed = 6;
    public const long MaximumBytes = 50 * 1024 * 1024;

    private const string Help = """
        logicmaple-csv INPUT.csv (--dry-run | --output CLEAN.csv) [options]

          --map Source=Target   Keep and rename a column. Repeat; output follows this order.
          --key Column          Duplicate key, using output names. Repeat. Default: all columns.
          --ignore-case         Compare keys without regard to letter case.
          --keep-duplicates     Report duplicates but keep every row.
          --report FILE.json    Also save the validation report to a new file.
          --dry-run             Show the report and write nothing.
          --version | --help

        logicmaple-csv activate --server URL --code CODE [--name DEVICE]
        logicmaple-csv status | deactivate

        Previews are free. Writing a file needs an active licence, checked with the server.

        Existing files are never replaced. Exit codes: 0 done, 2 usage, 3 invalid CSV,
        4 unsafe target, 5 read or write failure, 6 not licensed.
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NewLine = "\n"
    };

    /// <param name="refusal">Asked before anything is written; returns why export is not allowed, or null.</param>
    public static int Run(string[] args, TextWriter output, TextWriter error, Func<string?> refusal)
    {
        if (args is ["--help"]) { output.WriteLine(Help); return Ok; }
        if (args is ["--version"]) { output.WriteLine(Cleaner.Version); return Ok; }

        string? input = null, target = null, reportPath = null;
        var mapping = new List<(string, string)>();
        var keys = new List<string>();
        bool dryRun = false, ignoreCase = false, keep = false;
        for (var i = 0; i < args.Length; i++)
        {
            string? Value() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--dry-run": dryRun = true; break;
                case "--ignore-case": ignoreCase = true; break;
                case "--keep-duplicates": keep = true; break;
                case "--output" when target == null && (target = Value()) != null: break;
                case "--report" when reportPath == null && (reportPath = Value()) != null: break;
                case "--key" when Value() is { Length: > 0 } key: keys.Add(key); break;
                case "--map" when Value()?.Split('=', 2) is [{ Length: > 0 } from, { Length: > 0 } to]:
                    mapping.Add((from, to));
                    break;
                case var name when input == null && !name.StartsWith('-'): input = name; break;
                default: return Fail(error, Usage, $"Unknown or incomplete option: {args[i]}");
            }
        }
        if (input == null || !dryRun && target == null) return Fail(error, Usage, Help);
        if (dryRun && (target != null || reportPath != null))
            return Fail(error, Usage, "--dry-run writes nothing; remove --output and --report.");

        try
        {
            var source = Path.GetFullPath(input);
            string?[] destinations = [target, reportPath];
            var full = destinations.OfType<string>().Select(Path.GetFullPath).ToArray();
            if (full.Distinct(StringComparer.OrdinalIgnoreCase).Count() != full.Length)
                return Fail(error, UnsafeTarget, "The output and report must be different files.");
            foreach (var path in full)
                if (path.Equals(source, StringComparison.OrdinalIgnoreCase) || File.Exists(path) || Directory.Exists(path))
                    return Fail(error, UnsafeTarget, $"Refusing to replace an existing file: {Path.GetFileName(path)}");

            CleanResult result;
            using (var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > MaximumBytes) return Fail(error, InvalidInput, "The file is larger than 50 MB.");
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                try
                {
                    result = Cleaner.Clean(Csv.Parse(Csv.Decode(bytes)),
                        new(mapping, keys, ignoreCase, keep));
                }
                catch (CsvFormatException problem)
                {
                    result = Cleaner.Invalid([new(problem.Line, problem.Message)], 0);
                }
            }

            var report = JsonSerializer.Serialize(result.Report, Json) + "\n";
            output.Write(report);
            if (!result.Valid) return Fail(error, InvalidInput, "The CSV is invalid. Nothing was written.");
            if (dryRun) return Ok;
            if (refusal() is { } reason) return Fail(error, NotLicensed, reason);

            // UTF-8 with a byte order mark and CRLF, identical on every platform.
            var targets = new List<(string, Action<Stream>)>
            {
                (target!, file =>
                {
                    file.Write(Encoding.UTF8.Preamble);
                    file.Write(Encoding.UTF8.GetBytes(Csv.Write(result.Rows)));
                })
            };
            if (reportPath != null) targets.Add((reportPath, file => file.Write(Encoding.UTF8.GetBytes(report))));
            SafeExport.Write(targets.ToArray());
            return Ok;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Fail(error, IoFailure, $"Could not read or write: {problem.Message}");
        }
    }

    private static int Fail(TextWriter error, int code, string message)
    {
        error.WriteLine(message);
        return code;
    }
}

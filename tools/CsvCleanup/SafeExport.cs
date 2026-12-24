namespace LogicMaple.Tools.CsvCleanup;

public static class SafeExport
{
    /// <summary>
    /// Writes every target to a temporary file first, then moves them into place without replacing anything.
    /// On failure no target and no temporary file is left behind.
    /// </summary>
    public static void Write(params (string Path, Action<Stream> Content)[] targets)
    {
        var staged = new List<(string Temporary, string Target)>();
        var placed = new List<string>();
        try
        {
            foreach (var (path, content) in targets)
            {
                var target = Path.GetFullPath(path);
                var temporary = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");
                using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write);
                staged.Add((temporary, target));
                content(stream);
                stream.Flush(true);
            }
            foreach (var (temporary, target) in staged)
            {
                File.Move(temporary, target, overwrite: false);
                placed.Add(target);
            }
        }
        catch
        {
            foreach (var path in placed) File.Delete(path);
            throw;
        }
        finally
        {
            foreach (var (temporary, _) in staged) File.Delete(temporary);
        }
    }
}

using System.Text;
using System.Text.RegularExpressions;

namespace LogicMaple.Modules.Ingestion.Infrastructure;

public static class Robots
{
    public static bool Allows(byte[] content, string path)
    {
        var groups = new List<(List<string> Agents, List<(bool Allow, string Pattern)> Rules)>();
        var current = (Agents: new List<string>(), Rules: new List<(bool Allow, string Pattern)>());
        var directives = false;
        foreach (var line in Encoding.UTF8.GetString(content).Split('\n'))
        {
            var parts = line.TrimStart('\uFEFF').Split('#')[0].Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) continue;
            if (parts[0].Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (directives)
                {
                    groups.Add(current);
                    current = ([], []);
                    directives = false;
                }
                current.Agents.Add(parts[1]);
            }
            else if (current.Agents.Count != 0 &&
                (parts[0].Equals("allow", StringComparison.OrdinalIgnoreCase) ||
                 parts[0].Equals("disallow", StringComparison.OrdinalIgnoreCase)))
            {
                directives = true;
                if (parts[1].Length > 0) current.Rules.Add((parts[0].Equals("allow", StringComparison.OrdinalIgnoreCase), parts[1]));
            }
        }
        groups.Add(current);
        var specific = groups.Where(group => group.Agents.Contains(AcquisitionHttp.Agent, StringComparer.OrdinalIgnoreCase)).ToArray();
        var selected = specific.Length > 0 ? specific : groups.Where(group => group.Agents.Contains("*"));
        try
        {
            return selected.SelectMany(g => g.Rules).Where(r => Matches(r.Pattern, path))
                .OrderByDescending(r => r.Pattern.Count(c => c is not ('*' or '$')))
                .ThenByDescending(r => r.Allow).Select(r => r.Allow).FirstOrDefault(true);
        }
        catch (RegexMatchTimeoutException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static bool Matches(string pattern, string path)
    {
        var end = pattern.EndsWith('$');
        if (end) pattern = pattern[..^1];
        var expression = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + (end ? "$" : "");
        return Regex.IsMatch(path, expression, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
            TimeSpan.FromMilliseconds(30));
    }
}

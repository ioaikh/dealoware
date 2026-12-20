using System.Text.RegularExpressions;

namespace Dealoware.Domain.Artifacts;

/// <summary>T23: the approved list. A block wins over a hold. A change applies only to later writes.</summary>
public static class ProhibitedList
{
    public static string Judge(string? text, IReadOnlyList<ProhibitedEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(text) || entries.Count == 0)
            return "allow";
        var block = false;
        var hold = false;
        foreach (var entry in entries)
        {
            var hit = entry.Kind == "category"
                ? text.Contains(entry.Text, StringComparison.OrdinalIgnoreCase)
                : Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(entry.Text)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase);
            if (!hit)
                continue;
            if (entry.Outcome == "block")
                block = true;
            else
                hold = true;
        }
        if (block)
            return "block";
        return hold ? "hold" : "allow";
    }
}

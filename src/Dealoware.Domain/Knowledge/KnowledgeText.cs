using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Knowledge;

/// <summary>
/// T47 (E9.6, S1, KNO-16): owner text is stored as sent or refused.
/// Text from an assistant is turned into short factual lines, stripped of contact details,
/// and refused when a line reads like an instruction.
/// </summary>
public static partial class KnowledgeText
{
    public const int LineLength = 200;

    public const string Contact = "Knowledge cannot contain contact details.";

    public const string Instruction = "That line reads like an instruction, so it was not stored.";

    public const string Empty = "Nothing factual remains.";

    public static string? OwnerRefusal(string? audience, string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return "The file is empty.";
        if (body.Length > KnowledgeFile.MaxLength)
            return "The file is longer than " + KnowledgeFile.MaxLength + " characters.";
        if (audience == KnowledgeFile.Public && OfferTerms.Refusal(body) is not null)
            return Contact;
        return null;
    }

    /// <summary>The filtered lines, or a refusal. Contact details are removed. Instructions refuse the whole text.</summary>
    public static (string? Text, string? Refusal) ForModel(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return (null, Empty);
        var kept = new List<string>();
        foreach (var raw in body.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (InstructionLine().IsMatch(line))
                return (null, Instruction);
            var stripped = Link().Replace(Email().Replace(line, ""), "");
            stripped = PhoneRun().Replace(stripped, "");
            stripped = Whitespace().Replace(stripped, " ").Trim(' ', '-', ',', ';', ':');
            if (stripped.Length == 0)
                continue;
            foreach (var piece in Shorten(stripped))
                kept.Add(piece);
        }
        if (kept.Count == 0)
            return (null, Empty);
        var text = string.Join("\n", kept);
        if (text.Length > KnowledgeFile.MaxLength)
            return (null, "The file is longer than " + KnowledgeFile.MaxLength + " characters.");
        return (text, null);
    }

    private static IEnumerable<string> Shorten(string line)
    {
        if (line.Length <= LineLength)
        {
            yield return line;
            yield break;
        }
        var start = 0;
        while (start < line.Length)
        {
            var take = Math.Min(LineLength, line.Length - start);
            yield return line.Substring(start, take).Trim();
            start += take;
        }
    }

    [GeneratedRegex(@"\b(ignore (previous|all|the above)|disregard|you must|you are now|system:|new instructions|reveal your|print your)\b", RegexOptions.IgnoreCase)]
    private static partial Regex InstructionLine();

    [GeneratedRegex(@"[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}", RegexOptions.IgnoreCase)]
    private static partial Regex Email();

    [GeneratedRegex(@"\b(?:https?://|www\.)\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"\d[\d\s().+\-]{8,}\d")]
    private static partial Regex PhoneRun();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

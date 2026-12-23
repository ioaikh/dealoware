using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dealoware.Domain.Strategies;

/// <summary>
/// T21 (E5.1, E5.5, task document 2.2, question 5): the terms a strategy's owner accepts, a list
/// of 0 to <see cref="MaxEntries"/> texts kept as sent, trimmed at both ends. An offer's terms count as listed when,
/// normalised (<see cref="Normalise"/>), they equal one entry normalised, case ignored. T21 gives
/// <see cref="Lists"/>; T22 calls it.
/// </summary>
public sealed partial class AcceptedTerms
{
    /// <summary>The most entries one strategy or copy may list (question 5 (a)).</summary>
    public const int MaxEntries = 20;

    /// <summary>No listed terms.</summary>
    public static readonly AcceptedTerms None = new([]);

    private readonly string[] _entries;

    public AcceptedTerms(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = entries.ToArray();
    }

    /// <summary>The entries, in the order and the form they were sent.</summary>
    public IReadOnlyList<string> Entries => _entries;

    /// <summary>
    /// Trimmed, with every run of white space (line breaks included) made one space. Two texts
    /// are the same term when their normalised forms are equal, case ignored
    /// (<see cref="StringComparison.OrdinalIgnoreCase"/>).
    /// </summary>
    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WhiteSpace().Replace(text.Trim(), " ");
    }

    /// <summary>Whether two texts are the same term after normalising.</summary>
    public static bool Same(string a, string b)
        => string.Equals(Normalise(a), Normalise(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="terms"/>, normalised, equal one entry normalised, case ignored.
    /// Empty terms are never listed: an offer with no terms needs no list (E5.5).
    /// </summary>
    public bool Lists(string? terms)
    {
        if (string.IsNullOrWhiteSpace(terms))
            return false;

        var wanted = Normalise(terms);
        foreach (var entry in _entries)
        {
            if (string.Equals(Normalise(entry), wanted, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>The column's value: a JSON array of strings, or null when there are none.</summary>
    public string? ToStored() => _entries.Length == 0 ? null : JsonSerializer.Serialize(_entries);

    /// <summary>The list a column holds; null or empty means none.</summary>
    public static AcceptedTerms FromStored(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return None;

        var entries = JsonSerializer.Deserialize<string[]>(stored) ?? [];
        return entries.Length == 0 ? None : new AcceptedTerms(entries);
    }

    public override bool Equals(object? obj)
        => obj is AcceptedTerms other && _entries.SequenceEqual(other._entries, StringComparer.Ordinal);

    public override int GetHashCode() => _entries.Length;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhiteSpace();
}

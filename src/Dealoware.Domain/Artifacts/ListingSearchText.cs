namespace Dealoware.Domain.Artifacts;

/// <summary>The three searchable texts of one listing (T11 spec §9.1).</summary>
public sealed record ListingSearchTexts(string Names, string Descriptions, string Properties);

/// <summary>
/// T11 (spec §9.1, §9.3 rule 2): the one piece of code that builds a listing's
/// three searchable texts from its entities and their properties. Every write
/// that makes a text uses it: the create, the owner's edit and the refill pass
/// build all three; the operator's correction builds the names and the
/// descriptions only (<see cref="BuildNamesAndDescriptions"/>).
/// <list type="bullet">
/// <item>The text is copied as stored: no fold, no cut, no change of case. The
/// database's word list does those (§9.2).</item>
/// <item>A piece is one name, one description, or one property's name, one space
/// and its value. An empty piece is left out, and the pieces are joined with one
/// line feed.</item>
/// <item>A fixed order, so that the same listing always gives the same text:
/// entities by name, then by description; within an entity, properties by name,
/// then by value; each compared character code by character code.</item>
/// <item>A text longer than its cap is cut at the cap, one unit earlier if the
/// cut would fall inside a character of two units. Reaching a cap is not an
/// error and writes nothing to the log.</item>
/// </list>
/// </summary>
public static class ListingSearchText
{
    /// <summary>The cap of the names text, in UTF-16 units.</summary>
    public const int NamesCap = 5_000;

    /// <summary>The cap of the descriptions text, in UTF-16 units.</summary>
    public const int DescriptionsCap = 20_000;

    /// <summary>The cap of the properties text, in UTF-16 units.</summary>
    public const int PropertiesCap = 20_000;

    private const char Join = '\n';

    /// <summary>The three texts of a listing with these entities and their properties.</summary>
    public static ListingSearchTexts Build(IEnumerable<SubjectEntity> entities)
    {
        var ordered = Ordered(entities);
        var properties = ordered
            .SelectMany(e => (e.Properties ?? [])
                .OrderBy(p => p.Name ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(p => p.Value ?? string.Empty, StringComparer.Ordinal))
            .Where(p => !string.IsNullOrEmpty(p.Name) || !string.IsNullOrEmpty(p.Value))
            .Select(p => $"{p.Name} {p.Value}");

        return new ListingSearchTexts(
            Names(ordered),
            Descriptions(ordered),
            Cap(string.Join(Join, properties), PropertiesCap));
    }

    /// <summary>
    /// The names and the descriptions texts only, for the operator's correction, which
    /// has the listing's entities loaded but not their properties (§9.3).
    /// </summary>
    public static (string Names, string Descriptions) BuildNamesAndDescriptions(IEnumerable<SubjectEntity> entities)
    {
        var ordered = Ordered(entities);
        return (Names(ordered), Descriptions(ordered));
    }

    /// <summary>
    /// <paramref name="text"/> cut at <paramref name="cap"/> UTF-16 units, or one unit
    /// earlier when the cut would split a character of two units.
    /// </summary>
    public static string Cap(string text, int cap)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= cap)
            return text;

        var length = char.IsHighSurrogate(text[cap - 1]) ? cap - 1 : cap;
        return text[..length];
    }

    private static List<SubjectEntity> Ordered(IEnumerable<SubjectEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities
            .OrderBy(e => e.Name ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(e => e.Description ?? string.Empty, StringComparer.Ordinal)
            .ToList();
    }

    private static string Names(IEnumerable<SubjectEntity> ordered)
        => Cap(string.Join(Join, ordered.Select(e => e.Name).Where(n => !string.IsNullOrEmpty(n))), NamesCap);

    private static string Descriptions(IEnumerable<SubjectEntity> ordered)
        => Cap(string.Join(Join, ordered.Select(e => e.Description).Where(d => !string.IsNullOrEmpty(d))), DescriptionsCap);
}

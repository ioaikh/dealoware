using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T61 (task document 2.6), T23 (task document 3.2): one doubt of a check about a listing: which
/// check, which kind of field, and its reason code; for a listed word also the list's row and the
/// word as listed.
/// </summary>
public sealed record ListingDoubt(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("entryId")] Guid? EntryId = null,
    [property: JsonPropertyName("word")] string? Word = null)
{
    /// <summary>The reason of a listed word.</summary>
    public const string ListedWord = "listed-word";

    public static ListingDoubt OfWord(string kind, Guid entryId, string word)
        => new(ListingHold.SourceProhibitedList, kind, ListedWord, EntryId: entryId, Word: word);
}

/// <summary>
/// T23 (task document 3.2): what the checks of all of a listing's text are in doubt about, and with
/// it every doubt of a hold, as <c>ListingHolds.Findings</c> keeps them, the newest first: the listed
/// words, at most <see cref="MaxWords"/> of them, in the order of the fields, then the field check's
/// one doubt. <see cref="LeftOut"/> is the number of further listed words. A hold can have none left:
/// an edit took the last one away, and the hold still waits for the operator.
/// </summary>
public sealed record ListingHoldFindings(IReadOnlyList<ListingDoubt> Entries, int LeftOut)
{
    /// <summary>The most listed words a hold keeps; one word counts once for a kind of field.</summary>
    public const int MaxWords = 50;

    public static readonly ListingHoldFindings None = new([], 0);

    public static ListingHoldFindings Of(ListingDoubt doubt) => new([doubt], 0);

    /// <summary>The checks that are in doubt, each once, the newest first.</summary>
    public IReadOnlyList<string> Sources => Entries.Select(e => e.Source).Distinct(StringComparer.Ordinal).ToList();

    public bool IsEmpty => Entries.Count == 0;

    /// <summary>With another check's doubt after these.</summary>
    public ListingHoldFindings With(ListingDoubt? doubt)
        => doubt is null ? this : this with { Entries = [.. Entries, doubt] };

    // ---- As the column keeps them ----

    /// <summary>The column's text. <c>last</c> is the newest entry that was there when none is left.</summary>
    private sealed record Stored(
        [property: JsonPropertyName("entries")] List<ListingDoubt>? Entries,
        [property: JsonPropertyName("leftOut")] int LeftOut,
        [property: JsonPropertyName("last")] ListingDoubt? Last,
        [property: JsonPropertyName("notTold")] bool NotTold);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    internal string Write(ListingDoubt last, bool notTold)
        => JsonSerializer.Serialize(new Stored(Entries.ToList(), LeftOut, Entries.Count == 0 ? last : null, notTold), Json);

    /// <summary>
    /// The findings of a row, and whether its owner was not told of the hold when it opened. A row
    /// without them was made before T23, and its three columns are its one entry. When the three are
    /// not those of the newest entry, the release before T23 has renewed the hold, and they are one
    /// entry more, the newest.
    /// </summary>
    internal static (ListingHoldFindings Findings, bool NotTold) Read(string? stored, ListingDoubt columns)
    {
        if (Parse(stored) is not { Entries: { } entries } found)
            return (Of(columns), true);

        var newest = entries.Count > 0 ? entries[0] : found.Last;
        var isNewest = newest is not null
                       && (newest.Source, newest.Field, newest.Reason) == (columns.Source, columns.Field, columns.Reason);
        return (new ListingHoldFindings(isNewest ? entries : [columns, .. entries], found.LeftOut), found.NotTold);
    }

    private static Stored? Parse(string? stored)
    {
        if (stored is null)
            return null;
        try
        {
            return JsonSerializer.Deserialize<Stored>(stored, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

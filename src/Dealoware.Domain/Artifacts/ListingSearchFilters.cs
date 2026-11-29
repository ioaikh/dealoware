namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T11 (spec §7): the filters of one search, as checked (spec §3.5, rows 2 and 8 to 20). Null is
/// a filter that was not set. Each value is in the form the statement compares (spec §7.3, §7.5,
/// §7.6): the intent and the city trimmed, as typed; the category's key and the state's code as
/// stored; the unit trimmed and made upper case; the bounds as numbers; the times as moments in
/// UTC. Every value reaches the database only as a parameter (spec §11.1).
/// <para>
/// <see cref="ValueUnit"/> is set exactly when a value range is (spec §3.5, rows 14 and 15);
/// <see cref="City"/> only with <see cref="State"/> (row 11).
/// </para>
/// </summary>
public sealed record ListingSearchFilters(
    string? Intent = null,
    string? Category = null,
    string? State = null,
    string? City = null,
    string? Zip = null,
    string? ValueUnit = null,
    decimal? ValueMin = null,
    decimal? ValueMax = null,
    DateTimeOffset? TimeFrom = null,
    DateTimeOffset? TimeTo = null)
{
    /// <summary>No filter set.</summary>
    public static ListingSearchFilters None { get; } = new();

    /// <summary>
    /// The names of the filters that are set, for the time-limit line (spec §10.3): from
    /// <c>intent</c>, <c>category</c>, <c>state</c>, <c>city</c>, <c>zip</c>, <c>value</c> and
    /// <c>time</c>, in that order, joined with commas; <c>none</c> when no filter is set. Names
    /// only, never a value.
    /// </summary>
    public string Names()
    {
        var names = new List<string>(7);
        if (Intent is not null)
            names.Add("intent");
        if (Category is not null)
            names.Add("category");
        if (State is not null)
            names.Add("state");
        if (City is not null)
            names.Add("city");
        if (Zip is not null)
            names.Add("zip");
        if (ValueUnit is not null)
            names.Add("value");
        if (TimeFrom is not null || TimeTo is not null)
            names.Add("time");
        return names.Count == 0 ? "none" : string.Join(',', names);
    }
}

using Dealoware.Domain.Artifacts;

namespace Dealoware.Application.Search;

/// <summary>
/// T11 (spec §3): a search call as read and checked: who calls, the words the search text
/// was cut into (spec §5.1), the order, the place after the cursor (null for the first
/// page), the page's size, and the filters as checked (spec §7; null for none).
/// </summary>
public sealed record ListingSearchQuery(
    string CallerParticipantId,
    IReadOnlyList<string> Words,
    ListingSearchOrder Order,
    ListingSearchPlace? After,
    int Limit,
    ListingSearchFilters? Filters = null)
{
    /// <summary>
    /// The names of the filters that were set, for the time-limit line (spec §10.3), from
    /// <c>intent</c>, <c>category</c>, <c>state</c>, <c>city</c>, <c>zip</c>, <c>value</c>,
    /// <c>time</c>, joined with commas, or <c>none</c>.
    /// </summary>
    public string FilterNames() => (Filters ?? ListingSearchFilters.None).Names();
}

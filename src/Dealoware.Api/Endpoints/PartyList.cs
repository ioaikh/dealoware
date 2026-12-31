using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Paging;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T15 (E3.10): the shared query of a party's paged list, <c>GET /negotiations</c> and
/// <c>GET /offers</c> (<c>limit</c>, <c>status</c>, <c>cursor</c>), and the page answered.
/// The cursor is T11's <see cref="PageCursor"/> with one order, newest first: the creation
/// time, in 100-nanosecond steps since year 1, then the ID. T28: also the query and the page of the
/// owner's short list, <c>GET /artifacts/summaries</c>.
/// </summary>
internal static class PartyList
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const string BadCursor = "The cursor is not valid.";
    public const string BadLimit = "limit must be from 1 to 100.";

    /// <summary>The letter of the lists' one order, newest first.</summary>
    public const char NewestLetter = 'n';

    /// <summary>The lists' cursor format: newest first holds the time and the ID.</summary>
    public static PageCursor Cursor { get; } = new(new Dictionary<char, IReadOnlyList<ulong>>
    {
        [NewestLetter] = [(ulong)DateTimeOffset.MaxValue.UtcTicks]
    });

    public static bool TryRead(
        HttpRequest request,
        out int limit,
        out string? status,
        out PartyListPlace? after,
        out string? error,
        int defaultLimit = DefaultLimit)
    {
        limit = defaultLimit;
        status = null;
        after = null;
        error = null;

        if (request.Query.TryGetValue("limit", out var limitText) && !string.IsNullOrWhiteSpace(limitText))
        {
            if (!int.TryParse(limitText, out limit) || limit < 1 || limit > MaxLimit)
            {
                error = BadLimit;
                return false;
            }
        }

        if (request.Query.TryGetValue("status", out var statusText) && !string.IsNullOrWhiteSpace(statusText))
            status = statusText.ToString();

        if (request.Query.TryGetValue("cursor", out var cursor) && !string.IsNullOrWhiteSpace(cursor))
        {
            if (!TryPlace(cursor.ToString(), out after))
            {
                error = BadCursor;
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The place a cursor names. The format checks the order letter and the time's bound; a cursor of
    /// another format, the search's best-match order among them, is refused.
    /// </summary>
    public static bool TryPlace(string cursor, out PartyListPlace? after)
    {
        after = null;
        if (!Cursor.TryDecode(cursor, out var place) || place is null)
            return false;
        after = new PartyListPlace(new DateTimeOffset((long)place.Numbers[0], TimeSpan.Zero), place.Id);
        return true;
    }

    /// <summary>
    /// The page of <paramref name="rows"/>, read with <c>limit + 1</c>: the first
    /// <paramref name="limit"/>, and the cursor of the last of them when one more was read.
    /// </summary>
    public static PartyListResponse<TItem> Page<TRow, TItem>(
        IReadOnlyList<TRow> rows,
        int limit,
        Func<TRow, PartyListPlace> placeOf,
        Func<TRow, TItem> toItem)
    {
        var shown = rows.Take(limit).ToList();
        string? next = null;
        if (rows.Count > limit)
        {
            var last = placeOf(shown[^1]);
            next = Cursor.Encode(NewestLetter, [(ulong)last.CreatedAt.UtcTicks], last.Id);
        }

        return new PartyListResponse<TItem>
        {
            Items = shown.Select(toItem).ToList(),
            NextCursor = next
        };
    }
}

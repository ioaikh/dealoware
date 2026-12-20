using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Endpoints;

/// <summary>T15 (E3.10): the shared query of a party's paged list.</summary>
internal static class PartyList
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
    public const string BadCursor = "The cursor is not valid.";
    public const string BadLimit = "limit must be from 1 to 100.";

    public static bool TryRead(
        HttpRequest request,
        out int limit,
        out string? status,
        out PartyListCursor.Place? after,
        out string? error)
    {
        limit = DefaultLimit;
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
            if (!PartyListCursor.TryDecode(cursor, out var place))
            {
                error = BadCursor;
                return false;
            }

            after = place;
        }

        return true;
    }
}

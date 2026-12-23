namespace Dealoware.Domain;

/// <summary>
/// PostgreSQL cannot hold the character U+0000 in text, neither stored nor as a query parameter:
/// a request text holding it that reached the database would be a 500. Each route's own checks
/// refuse it first, with this fault in that route's usual 400. (The strategy name and body and the
/// negotiation's <c>callerIntent</c> keep the sentences they were given first.)
/// </summary>
public static class StoredText
{
    /// <summary>True when <paramref name="text"/> holds U+0000.</summary>
    public static bool HasNul(string? text) => text is not null && text.Contains('\0');

    /// <summary>The fault for <paramref name="field"/>, as the route names it.</summary>
    public static string NulFault(string field) => $"{field} must not contain the character U+0000.";
}

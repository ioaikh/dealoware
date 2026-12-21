namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T17 (task document 2.1): what a bulk move of a listing's negotiations moved, by ID and by
/// outcome. Each list holds only rows this move held and moved; a row another writer moved first
/// is in none of them.
/// </summary>
public sealed record NegotiationsMoved(
    IReadOnlyList<Guid> Expired,
    IReadOnlyList<Guid> Closed,
    IReadOnlyList<Guid> Resumed)
{
    public static readonly NegotiationsMoved None = new([], [], []);

    /// <summary>The negotiations it ended (Expired or Closed), whose open offers the caller cancels.</summary>
    public IReadOnlyList<Guid> Ended => [.. Expired, .. Closed];
}

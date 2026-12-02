namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Why <see cref="Negotiation.StartFromListing"/> did not build a negotiation (T12 spec §6.3).
/// A value, never an exception, and with no text: the start's endpoint owns the wording of
/// each refusal (spec §3.5).
/// </summary>
public sealed record StartRefusal
{
    private StartRefusal(StartRefusalKind kind, string? listingIntent, IReadOnlyList<string> partners)
    {
        Kind = kind;
        ListingIntent = listingIntent;
        Partners = partners;
    }

    public StartRefusalKind Kind { get; }

    /// <summary>For <see cref="StartRefusalKind.IntentsNotComplementary"/>: the listing's intent in normal form.</summary>
    public string? ListingIntent { get; }

    /// <summary>
    /// For <see cref="StartRefusalKind.IntentsNotComplementary"/>: the partners of the
    /// listing's intent, in the table's order (spec §5.2). Empty otherwise.
    /// </summary>
    public IReadOnlyList<string> Partners { get; }

    /// <summary>Row 9: the caller owns the listing.</summary>
    public static StartRefusal OwnListing { get; } = new(StartRefusalKind.OwnListing, null, []);

    /// <summary>Row 6: both times given, and the end is not after the start.</summary>
    public static StartRefusal EndsNotAfterStarts { get; } = new(StartRefusalKind.EndsNotAfterStarts, null, []);

    /// <summary>Row 11: the listing's intent is in the table, and the caller's is not one of its partners.</summary>
    public static StartRefusal IntentsNotComplementary(string listingIntent, IReadOnlyList<string> partners)
        => new(StartRefusalKind.IntentsNotComplementary, listingIntent, partners);
}

/// <summary>The refusals the start's factory applies, in its order (T12 spec §6.3).</summary>
public enum StartRefusalKind
{
    /// <summary>Row 9.</summary>
    OwnListing,

    /// <summary>Row 11.</summary>
    IntentsNotComplementary,

    /// <summary>Row 6, which the endpoint has already checked.</summary>
    EndsNotAfterStarts
}

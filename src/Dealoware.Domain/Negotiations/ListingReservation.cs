namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T13 (spec §5, HLS E3.13): one reservation of a listing by an agreed deal. Inserted by the
/// accept, in its transaction; released by the owner's reopen (T13b); kept by complete, by the
/// owner's removal and by the operator's soft delete of the negotiation. A row is never
/// deleted. The database holds at most one holding row per listing (<see cref="ReleasedAt"/>
/// null): the filtered unique index named <see cref="HoldingIndexName"/>. No answer shows it.
/// </summary>
public sealed class ListingReservation
{
    /// <summary>The filtered unique index on the listing for rows not released (spec §5).</summary>
    public const string HoldingIndexName = "IX_ListingReservations_ArtifactId_Holding";

    /// <summary>The table's name.</summary>
    public const string TableName = "ListingReservations";

    public Guid Id { get; private set; }

    /// <summary>The reserved listing.</summary>
    public Guid ArtifactId { get; private set; }

    /// <summary>The agreed negotiation.</summary>
    public Guid NegotiationId { get; private set; }

    /// <summary>The accepted offer.</summary>
    public Guid OfferId { get; private set; }

    /// <summary>Why the deal was treated as single.</summary>
    public ReservationReason Reason { get; private set; }

    /// <summary>The accept's time (UTC).</summary>
    public DateTimeOffset ReservedAt { get; private set; }

    /// <summary>Set by a reopen; null while the reservation holds.</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }

    private ListingReservation() { }

    /// <summary>A holding reservation, made by the accept at <paramref name="now"/>.</summary>
    public static ListingReservation Hold(
        Guid artifactId,
        Guid negotiationId,
        Guid offerId,
        ReservationReason reason,
        DateTimeOffset now)
    {
        if (artifactId == Guid.Empty || negotiationId == Guid.Empty || offerId == Guid.Empty)
            throw new ArgumentException("A reservation names its listing, its negotiation and its offer.");
        if (!Enum.IsDefined(reason))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reservation reason.");

        return new ListingReservation
        {
            Id = Guid.NewGuid(),
            ArtifactId = artifactId,
            NegotiationId = negotiationId,
            OfferId = offerId,
            Reason = reason,
            ReservedAt = now.ToUniversalTime()
        };
    }
}

/// <summary>T13 (spec §5): why an accept treated the deal as single. Stored as these numbers.</summary>
public enum ReservationReason
{
    /// <summary>The listing's kind is single.</summary>
    ListingKind = 0,

    /// <summary>The strategy hook said so, for a repeatable listing (spec §10).</summary>
    AfterDealRule = 1
}

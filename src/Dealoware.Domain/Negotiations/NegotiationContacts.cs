using Dealoware.Domain.Participants;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T28 (E4.1, E4.3): the contact email each side of a negotiation gives after a deal, as stored. A
/// side that is null has none of its own: its participant's contact email counts, as before T28.
/// </summary>
public sealed record NegotiationContacts(string PartyA, string PartyB, VerifiedContact? OfPartyA, VerifiedContact? OfPartyB)
{
    /// <summary>The side of a party; null when it is empty.</summary>
    public VerifiedContact? Of(string participantId)
        => participantId == PartyA ? OfPartyA
            : participantId == PartyB ? OfPartyB
            : throw new ArgumentException("Not a party.", nameof(participantId));

    /// <summary>The same, with one party's side set.</summary>
    public NegotiationContacts With(string participantId, VerifiedContact contact)
        => participantId == PartyA ? this with { OfPartyA = contact }
            : participantId == PartyB ? this with { OfPartyB = contact }
            : throw new ArgumentException("Not a party.", nameof(participantId));
}

/// <summary>T28 (E6.1): what the change of a side's contact email decides on, read under the negotiation's hold.</summary>
public sealed record NegotiationContactState(NegotiationStatus Status, DateTimeOffset? EndsAt, VerifiedContact? Contact)
{
    /// <summary>
    /// The status that ends the choice of an address, or null while it can be changed: Open or Paused,
    /// and the end time not passed. One that has lapsed is Expired, whatever its row still says.
    /// </summary>
    public NegotiationStatus? EndedAs(DateTimeOffset now)
        => Status is not (NegotiationStatus.Open or NegotiationStatus.Paused) ? Status
            : EndsAt is { } end && end <= now ? NegotiationStatus.Expired
            : null;
}

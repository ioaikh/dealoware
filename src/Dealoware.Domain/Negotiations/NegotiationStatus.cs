namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Status of a 1:1 Negotiation between two parties. Stored as these numbers; none is
/// renumbered (T13 spec §3.1). The moves between them are <see cref="NegotiationMoves"/>.
/// </summary>
public enum NegotiationStatus
{
    /// <summary>
    /// Negotiation is active and accepting offers.
    /// </summary>
    Open = 0,
    
    /// <summary>
    /// Negotiation was explicitly closed by a party.
    /// All open offers are cancelled when closed.
    /// </summary>
    Closed = 1,
    
    /// <summary>
    /// Negotiation expired after endsAt time passed.
    /// All open offers are cancelled when expired.
    /// </summary>
    Expired = 2,

    /// <summary>
    /// T13 (spec §3.3, HLS E3.6): another negotiation of the same single item was agreed. Its
    /// open offers are kept, frozen; it can only be closed, until the owner reopens the listing.
    /// Its end time keeps running.
    /// </summary>
    Paused = 3,

    /// <summary>
    /// T13 (spec §3.3, HLS E3.5): an offer was accepted; the deal is made. Final: nothing more
    /// can be offered, accepted, declined, countered or closed in it, and it never expires.
    /// </summary>
    Agreed = 4
}

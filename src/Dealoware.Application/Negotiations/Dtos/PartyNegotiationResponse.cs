using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// T28 (E3.10): a negotiation as a party's two reads give it, <c>GET /negotiations</c> and
/// <c>GET /negotiations/{id}</c>: with what it is about and where it stands. No other answer of a
/// negotiation has these members: not the start's, the close's or the assistant doorway's.
/// </summary>
public sealed class PartyNegotiationResponse : NegotiationResponse
{
    [JsonPropertyOrder(1)]
    public NegotiationListingResponse Listing { get; set; } = new(null, null, false);

    [JsonPropertyOrder(1)]
    public NegotiationStandingResponse Standing { get; set; } = new(null, null, null);

    /// <summary>
    /// T28 (E4.1): the contact email the other side gets after a deal, or got, from the caller. On
    /// <c>GET /negotiations/{id}</c> only, under the verified-email rule, and always a verified
    /// address; otherwise the member is left out.
    /// </summary>
    [JsonPropertyOrder(1)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MyContactEmail { get; set; }
}

/// <summary>T28 (E3.10): the listing of a negotiation, never its owner.</summary>
/// <param name="Name">Its name, or null when the caller may not read the listing (now).</param>
/// <param name="Cover">
/// The address of the small picture of its first photo, for a short time: of the caller's own listing,
/// and of the other side's while a search would show it. Otherwise null.
/// </param>
/// <param name="Mine">The caller owns the listing.</param>
public sealed record NegotiationListingResponse(string? Name, string? Cover, bool Mine);

/// <summary>T28 (E3.10): where the offers of a negotiation stand, for the caller; null where there is none.</summary>
/// <param name="MyOpenOffer">The caller's open offer.</param>
/// <param name="TheirOpenOffer">The other side's open offer.</param>
/// <param name="Agreed">The accepted offer.</param>
public sealed record NegotiationStandingResponse(
    StandingOfferResponse? MyOpenOffer, StandingOfferResponse? TheirOpenOffer, StandingOfferResponse? Agreed);

/// <summary>T28: an offer's amount and currency; both null on an offer of conditions only.</summary>
public sealed record StandingOfferResponse(decimal? Amount, string? Currency);

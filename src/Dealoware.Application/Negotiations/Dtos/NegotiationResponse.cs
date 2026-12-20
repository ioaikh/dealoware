using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// Response representing a negotiation.
/// 
/// Identity-seal invariant (PoC stub - precursor to MVP P7/A9):
/// - PartyAParticipantId and PartyBParticipantId are opaque identifiers only
/// - No contact PII (email, phone, address) is exposed in this DTO
/// - IdentitySealed flag indicates contact is protected; contact release is MVP (P7/A9)
/// </summary>
public class NegotiationResponse
{
    public Guid Id { get; set; }
    public Guid ArtifactId { get; set; }
    
    /// <summary>
    /// Opaque participant identifier for Party A. No contact PII.
    /// </summary>
    public string PartyAParticipantId { get; set; } = string.Empty;
    
    /// <summary>
    /// Opaque participant identifier for Party B. No contact PII.
    /// </summary>
    public string PartyBParticipantId { get; set; } = string.Empty;
    
    public string PartyAIntent { get; set; } = string.Empty;
    public string PartyBIntent { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    
    /// <summary>True until this read releases the other party's contact email.</summary>
    public bool IdentitySealed { get; set; } = true;

    /// <summary>
    /// The other party's contact email, present only after an accept grant
    /// authorises this caller. Omitted before that. Never the login email.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterpartyContactEmail { get; set; }

    /// <summary>
    /// True when this read is allowed to carry the other party's contact email.
    /// Omitted when false, so a sealed read has no contact fields.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludesContactEmail { get; set; }
    
    /// <summary>
    /// Optional embedded offers (included on GET /negotiations/{id}).
    /// </summary>
    public List<OfferResponse>? Offers { get; set; }

    /// <summary>T47 (E9.5): the listing's public knowledge. Omitted when the file is empty.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ListingPublicKnowledge { get; set; }

    /// <summary>T47 (E9.5): the other party's public knowledge. Never their private file, and never on a listing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterpartyPublicKnowledge { get; set; }
}

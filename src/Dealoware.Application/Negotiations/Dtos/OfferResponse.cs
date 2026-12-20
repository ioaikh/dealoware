using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// Response representing an offer.
/// 
/// Identity-seal invariant (PoC stub - precursor to MVP P7/A9):
/// - FromParticipantId and ToParticipantId are opaque identifiers only
/// - No contact PII (email, phone, address) is exposed, even on accept
/// - IdentitySealed flag indicates contact is protected; contact release is MVP (P7/A9)
/// </summary>
public class OfferResponse
{
    public Guid Id { get; set; }
    public Guid NegotiationId { get; set; }
    
    /// <summary>
    /// Opaque participant identifier for offer sender. No contact PII.
    /// </summary>
    public string FromParticipantId { get; set; } = string.Empty;
    
    /// <summary>
    /// Opaque participant identifier for offer recipient. No contact PII.
    /// </summary>
    public string ToParticipantId { get; set; } = string.Empty;
    
    public string Status { get; set; } = string.Empty;
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    
    /// <summary>
    /// Optional terms text. Must NOT contain contact PII.
    /// </summary>
    public string? Terms { get; set; }
    
    public DateTimeOffset CreatedAt { get; set; }
    
    /// <summary>True until this read releases the other party's contact email.</summary>
    public bool IdentitySealed { get; set; } = true;

    /// <summary>
    /// The other party's contact email. Set only on a read of an accepted
    /// offer by a party who holds the accept grant. Omitted otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterpartyContactEmail { get; set; }

    /// <summary>
    /// True when this read is allowed to carry the other party's contact email.
    /// Omitted when false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludesContactEmail { get; set; }
}

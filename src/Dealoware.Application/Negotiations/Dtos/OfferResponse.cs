using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// Response representing an offer.
///
/// Before accept, party ids stay opaque and contact is absent.
/// A later read of the accepted offer releases the other party's contact
/// email to either party (T14, E4.3). Login email is never included.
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
    
    /// <summary>
    /// True until this read releases the other party's contact email.
    /// </summary>
    public bool IdentitySealed { get; set; } = true;

    /// <summary>
    /// The other party's contact email. Set only on a read of an accepted
    /// offer by a party who holds the accept grant. Omitted otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterpartyContactEmail { get; set; }

    /// <summary>
    /// True when this read is allowed to carry the other party's contact email.
    /// The email itself is absent when the other party has none set.
    /// Omitted when false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludesContactEmail { get; set; }

    /// <summary>
    /// T20 (E4.1, task document 3.5): whether the other party's contact email carries the
    /// Platform's verified mark. Present only with <see cref="IncludesContactEmail"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CounterpartyContactEmailVerified { get; set; }
}

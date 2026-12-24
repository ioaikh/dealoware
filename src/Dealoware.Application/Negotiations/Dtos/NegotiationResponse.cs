using System.Text.Json.Serialization;

namespace Dealoware.Application.Negotiations.Dtos;

/// <summary>
/// Response representing a negotiation.
///
/// Before an accept, party ids stay opaque and contact is absent.
/// After an accept, a party reading this negotiation receives the other
/// party's contact email (T14, E4.3). Login email is never included.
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
    
    /// <summary>
    /// True until this read releases the other party's contact email.
    /// </summary>
    public bool IdentitySealed { get; set; } = true;

    /// <summary>
    /// The other party's contact email, present only after an accept grant
    /// authorises this caller. Omitted before that. Never the login email.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CounterpartyContactEmail { get; set; }

    /// <summary>
    /// True when this read is allowed to carry the other party's contact email.
    /// The email itself is absent when the other party has none set.
    /// Omitted when false, so a sealed read has no contact fields.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludesContactEmail { get; set; }

    /// <summary>
    /// T20 (E4.1, task document 3.5): whether the other party's contact email carries the
    /// Platform's verified mark. Present only with <see cref="IncludesContactEmail"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CounterpartyContactEmailVerified { get; set; }

    /// <summary>
    /// Optional embedded offers (included on GET /negotiations/{id}).
    /// </summary>
    public List<OfferResponse>? Offers { get; set; }
}

/// <summary>
/// T62 (task document 2.4, 2.14, 3.2, 3.5): the start's 201 answer, the negotiation as built, plus
/// <c>defaultsNotSaved</c> only when the start named an original with <c>saveAsMyDefaults</c> true
/// and that save was skipped (a fixed text, no value named); left out otherwise. Only the start
/// answers in this shape (and T16 stores it for a repeat): no other answer of a negotiation, which
/// both parties read, gains a member.
/// </summary>
public class StartNegotiationResponse : NegotiationResponse
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultsNotSaved { get; set; }
}

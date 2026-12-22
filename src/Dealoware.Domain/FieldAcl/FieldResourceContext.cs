namespace Dealoware.Domain.FieldAcl;

/// <summary>
/// Context for field policy evaluation.
/// Carries ownership and relationship signals needed for access decisions.
/// 
/// Stage B (#42): HasAcceptGrant enables ShareOutbound(ContactEmail) after Accept.
/// </summary>
public sealed class FieldResourceContext
{
    /// <summary>
    /// The owner's subject identifier (participant sub).
    /// </summary>
    public string ResourceOwnerSub { get; init; } = string.Empty;
    
    /// <summary>
    /// Counterparty subject identifier, if any (for negotiation context).
    /// </summary>
    public string? CounterpartySub { get; init; }
    
    /// <summary>
    /// Whether there is an Accept grant for ShareOutbound.
    /// Stage B (#42): True when Accept is recorded on the offer/negotiation,
    /// enabling ShareOutbound(ContactEmail) to the authorized counterparty.
    /// </summary>
    public bool HasAcceptGrant { get; init; }

    /// <summary>
    /// T20 (question 3 (a), task document 2.7): the verified-email rule applies (the engine has a
    /// Platform identity), so the contact email is changed only by the Platform, together with
    /// its mark: the participant's own write of it is denied.
    /// </summary>
    public bool ContactEmailSetByPlatformOnly { get; init; }
    
    /// <summary>
    /// Creates context for self-profile access (owner accessing own data).
    /// </summary>
    public static FieldResourceContext ForSelfProfile(string ownerSub)
    {
        return new FieldResourceContext { ResourceOwnerSub = ownerSub };
    }

    /// <summary>
    /// T20 (question 3 (a)): self-profile access, with whether the contact email is changed only
    /// by the Platform (the verified-email rule applies).
    /// </summary>
    public static FieldResourceContext ForSelfProfile(string ownerSub, bool contactEmailSetByPlatformOnly)
    {
        return new FieldResourceContext { ResourceOwnerSub = ownerSub, ContactEmailSetByPlatformOnly = contactEmailSetByPlatformOnly };
    }
    
    /// <summary>
    /// Creates context for negotiation-related access (pre-Accept, no grant).
    /// </summary>
    public static FieldResourceContext ForNegotiation(string ownerSub, string? counterpartySub)
    {
        return new FieldResourceContext
        {
            ResourceOwnerSub = ownerSub,
            CounterpartySub = counterpartySub,
            HasAcceptGrant = false
        };
    }
    
    /// <summary>
    /// Creates context for post-Accept access with ShareOutbound grant.
    /// Stage B (#42): After Accept, counterparty receives ContactEmail via ShareOutbound.
    /// </summary>
    public static FieldResourceContext ForAcceptedNegotiation(string ownerSub, string counterpartySub)
    {
        return new FieldResourceContext
        {
            ResourceOwnerSub = ownerSub,
            CounterpartySub = counterpartySub,
            HasAcceptGrant = true
        };
    }
}

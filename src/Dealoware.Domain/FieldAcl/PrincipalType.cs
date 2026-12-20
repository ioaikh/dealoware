namespace Dealoware.Domain.FieldAcl;

/// <summary>
/// Type of principal accessing a field.
/// Determines which policy row applies.
/// </summary>
public enum PrincipalType
{
    /// <summary>
    /// The resource owner (User) - typically has R/W access to their own fields.
    /// </summary>
    User,
    
    /// <summary>
    /// An agent acting on behalf of the owner.
    /// LoginEmail: Deny all; ContactEmail: Read only.
    /// </summary>
    OwnAgent,
    
    /// <summary>
    /// A counterparty in a negotiation.
    /// Deny for LoginEmail and ContactEmail in Stage A.
    /// </summary>
    Counterparty,
    
    /// <summary>
    /// A stranger with no relationship to the resource.
    /// Deny for all protected fields.
    /// </summary>
    Stranger,
    
    /// <summary>
    /// Unauthenticated request - always deny, return 401.
    /// </summary>
    Unauthenticated,

    /// <summary>
    /// Single Core system superadmin. Distinct from Participant User.
    /// Bound to the configured CoreOwner email; not remapped by resource ownership.
    /// </summary>
    CoreOwner,

    /// <summary>
    /// T20 (E6.1): the Platform. It has its four powers and no field access.
    /// Not remapped by resource ownership.
    /// </summary>
    Platform
}

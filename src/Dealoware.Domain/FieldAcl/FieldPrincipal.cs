namespace Dealoware.Domain.FieldAcl;

/// <summary>
/// Represents the principal making a field access request.
/// </summary>
public sealed class FieldPrincipal
{
    /// <summary>
    /// The principal's subject identifier (from JWT sub claim or API key).
    /// Null for unauthenticated requests.
    /// </summary>
    public string? Sub { get; init; }
    
    /// <summary>
    /// Type of principal (User, OwnAgent, Counterparty, Stranger, Unauthenticated, CoreOwner).
    /// </summary>
    public PrincipalType Type { get; init; }
    
    /// <summary>
    /// Whether this is an agent acting on behalf of a user.
    /// Agents have restricted access to certain fields even for the owner.
    /// </summary>
    public bool IsAgent { get; init; }
    
    /// <summary>
    /// Creates an unauthenticated principal.
    /// </summary>
    public static FieldPrincipal Unauthenticated() => new()
    {
        Sub = null,
        Type = PrincipalType.Unauthenticated,
        IsAgent = false
    };
    
    /// <summary>
    /// Creates an authenticated user principal.
    /// </summary>
    public static FieldPrincipal User(string sub) => new()
    {
        Sub = sub,
        Type = PrincipalType.User,
        IsAgent = false
    };
    
    /// <summary>
    /// Creates an agent principal acting on behalf of a user.
    /// </summary>
    public static FieldPrincipal Agent(string ownerSub) => new()
    {
        Sub = ownerSub,
        Type = PrincipalType.OwnAgent,
        IsAgent = true
    };
    
    /// <summary>
    /// Creates the CoreOwner principal (single system superadmin).
    /// Not remapped to User/Stranger by resource ownership.
    /// </summary>
    public static FieldPrincipal CoreOwner(string email) => new()
    {
        Sub = email,
        Type = PrincipalType.CoreOwner,
        IsAgent = false
    };
    
    /// <summary>
    /// T20 (E6.1): the Platform on a signed call, by the ID of the key it signed with. Not
    /// remapped by resource ownership.
    /// </summary>
    public static FieldPrincipal Platform(string keyId) => new()
    {
        Sub = keyId,
        Type = PrincipalType.Platform,
        IsAgent = false
    };

    /// <summary>
    /// Determines the principal type relative to a resource context.
    /// </summary>
    public PrincipalType GetTypeForContext(FieldResourceContext context)
    {
        if (Type == PrincipalType.CoreOwner)
            return PrincipalType.CoreOwner;

        if (Type == PrincipalType.Platform)
            return PrincipalType.Platform;

        if (Type == PrincipalType.Unauthenticated)
            return PrincipalType.Unauthenticated;
        
        if (string.IsNullOrEmpty(Sub))
            return PrincipalType.Unauthenticated;
        
        if (Sub == context.ResourceOwnerSub)
            return IsAgent ? PrincipalType.OwnAgent : PrincipalType.User;
        
        if (!string.IsNullOrEmpty(context.CounterpartySub) && Sub == context.CounterpartySub)
            return PrincipalType.Counterparty;
        
        return PrincipalType.Stranger;
    }
}

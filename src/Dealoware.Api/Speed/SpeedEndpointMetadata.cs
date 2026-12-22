namespace Dealoware.Api.Speed;

/// <summary>T18 (task document §2.7): a route the counting step leaves out (only <c>GET /health</c>).</summary>
public sealed class SpeedExemptMetadata
{
    public static readonly SpeedExemptMetadata Instance = new();
}

/// <summary>T18 (task document §2.3): a route that is also a search, counted per participant.</summary>
public sealed class SpeedSearchMetadata
{
    public static readonly SpeedSearchMetadata Instance = new();
}

/// <summary>
/// T18 (task document §2.3): a route with its own per-address limit from configuration (sign-up
/// and tokens), counted under its own kind.
/// </summary>
public sealed record SpeedAuthLimitMetadata(string Kind);

/// <summary>
/// T18 (task document §2.8): a route that makes or changes a credential, or makes the engine send
/// to an address, and so never uses a kept check of the caller's credential. Such a route refuses
/// a token issued before T18 (it names no key, so it cannot be checked against one: review fix
/// S1), unless <see cref="AllowsTokenWithoutKey"/>: only <c>POST /auth/revoke</c>, where such a
/// token may revoke itself (question 7; re-check fix).
/// </summary>
public sealed class FreshCallerCheckMetadata
{
    public static readonly FreshCallerCheckMetadata Instance = new(allowsTokenWithoutKey: false);

    public static readonly FreshCallerCheckMetadata TokenWithoutKeyAllowed = new(allowsTokenWithoutKey: true);

    private FreshCallerCheckMetadata(bool allowsTokenWithoutKey) => AllowsTokenWithoutKey = allowsTokenWithoutKey;

    /// <summary>A token that names no key is still checked in full (signature, expiry, revoked list, participant) and passes.</summary>
    public bool AllowsTokenWithoutKey { get; }
}

public static class SpeedEndpointExtensions
{
    /// <summary>Leaves the route out of the counting step.</summary>
    public static TBuilder WithoutSpeedLimit<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(SpeedExemptMetadata.Instance);

    /// <summary>Counts the route as a search (per participant).</summary>
    public static TBuilder CountsAsSearch<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(SpeedSearchMetadata.Instance);

    /// <summary>Counts the route per address under its own configured limit.</summary>
    public static TBuilder WithAuthSpeedLimit<TBuilder>(this TBuilder builder, string kind) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new SpeedAuthLimitMetadata(kind));

    /// <summary>
    /// The caller's credential is checked in full on this route, never from the kept checks; a
    /// token that names no key is refused unless <paramref name="allowTokenWithoutKey"/>.
    /// </summary>
    public static TBuilder RequireFreshCallerCheck<TBuilder>(this TBuilder builder, bool allowTokenWithoutKey = false) where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(allowTokenWithoutKey ? FreshCallerCheckMetadata.TokenWithoutKeyAllowed : FreshCallerCheckMetadata.Instance);
}

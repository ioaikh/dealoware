namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22 (task document 2.2, step 1): a doorway call's <c>toolParameters</c>, parsed once by the
/// handler into one typed object per tool, which the executor reads. Nothing else of the body
/// reaches the executor: <c>strategyId</c> and <c>input</c> are read and ignored.
/// </summary>
public abstract record DoorwayParameters
{
    /// <summary>A tool that takes no member (<c>get_profile</c>), or a call built with none.</summary>
    public static DoorwayParameters None { get; } = new NoDoorwayParameters();

    /// <summary>The ID of the call's target, for the log line (4.5); null when it names none.</summary>
    public virtual Guid? TargetId => null;
}

/// <summary>No member.</summary>
public sealed record NoDoorwayParameters : DoorwayParameters;

/// <summary><c>get_negotiation</c> and <c>get_strategy</c>: the negotiation named.</summary>
public sealed record NegotiationTarget(Guid NegotiationId) : DoorwayParameters
{
    public override Guid? TargetId => NegotiationId;
}

/// <summary><c>get_listing</c>: the listing named.</summary>
public sealed record ListingTarget(Guid ArtifactId) : DoorwayParameters
{
    public override Guid? TargetId => ArtifactId;
}

/// <summary>
/// <c>list_artifacts</c>: the members of <c>GET /search/artifacts</c>, each as that route reads it
/// (text, and <c>limit</c> a whole number), passed to T11's one search function, which checks them.
/// </summary>
public sealed record SearchParameters(
    string? Q = null,
    int? Limit = null,
    string? Sort = null,
    string? Cursor = null,
    string? Intent = null,
    string? Category = null,
    string? State = null,
    string? City = null,
    string? Zip = null,
    string? ValueUnit = null,
    string? ValueMin = null,
    string? ValueMax = null,
    string? TimeFrom = null,
    string? TimeTo = null) : DoorwayParameters;

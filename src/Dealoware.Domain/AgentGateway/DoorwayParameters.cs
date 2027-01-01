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

/// <summary><c>get_strategy</c> and <c>close_negotiation</c>: the negotiation named.</summary>
public sealed record NegotiationTarget(Guid NegotiationId) : DoorwayParameters
{
    public override Guid? TargetId => NegotiationId;
}

/// <summary>
/// <c>get_negotiation</c>: the negotiation named, and (T67) whether the answer is also to hold the
/// contact email of its deal. A record of its own: <see cref="NegotiationTarget"/> is part of the
/// hash of a close's request key, which must not change.
/// </summary>
public sealed record NegotiationReadParameters(Guid NegotiationId, bool IncludeContact = false) : DoorwayParameters
{
    public override Guid? TargetId => NegotiationId;
}

/// <summary>T67 (E5.11) <c>start_negotiation</c>: the listing, and the caller's own intent.</summary>
public sealed record StartParameters(Guid ArtifactId, string CallerIntent) : DoorwayParameters
{
    public override Guid? TargetId => ArtifactId;
}

/// <summary>T67 <c>list_negotiations</c>: the members of <c>GET /negotiations</c>, each as text but the limit; the list checks them.</summary>
public sealed record NegotiationListParameters(string? Status = null, int? Limit = null, string? Cursor = null) : DoorwayParameters;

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

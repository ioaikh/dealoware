namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T47 (task document 2.5): <c>read_knowledge</c>'s members, at most one of them: a negotiation the
/// caller is a party to, or a listing. With neither, the caller's own side's files.
/// </summary>
public sealed record KnowledgeReadParameters(Guid? NegotiationId, Guid? ArtifactId) : DoorwayParameters
{
    public override Guid? TargetId => NegotiationId ?? ArtifactId;
}

/// <summary>
/// T47 (2.5): <c>suggest_knowledge</c>'s members: the file (<see cref="Target"/>, one of
/// <c>KnowledgeSubjectKind</c>, with the listing's ID for a listing alone, and
/// <see cref="Audience"/>, one of <c>KnowledgeAudience</c>), the text as sent, and the negotiation
/// it was learned in, if any.
/// </summary>
public sealed record KnowledgeSuggestionParameters(
    string Target, string Audience, string Text, Guid? ArtifactId, Guid? NegotiationId) : DoorwayParameters
{
    /// <summary>The listing; no ID was sent for the caller's own participant or bot.</summary>
    public override Guid? TargetId => ArtifactId;
}

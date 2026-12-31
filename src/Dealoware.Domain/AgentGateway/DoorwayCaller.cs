namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// T22 (task document 2.2, step 1): who calls the doorway, as the handler read it from the checked
/// caller: the participant's sub and ID, and the assistant bot whose key (or token) made the call.
/// It travels down through <see cref="ToolInvocationRequest"/> to the executor. No doorway answer
/// ever holds the sub (2.3): the executor says <c>you</c> or <c>other-party</c> in its place.
/// </summary>
public sealed record DoorwayCaller(string Sub, Guid ParticipantId, Guid BotId)
{
    /// <summary>
    /// T67: whether the Platform signed this call. Only then may an answer hold the contact email of
    /// a deal; a person's own bot, which calls unsigned, never gets it here.
    /// </summary>
    public bool SignedByPlatform { get; init; }
}

namespace Dealoware.Domain.Assistant;

using Dealoware.Domain.AgentGateway;

/// <summary>
/// Request to invoke the thin OwnAgent assistant.
/// Stage C #66: X1 thin minimal invocation.
/// T22 (task document 2.2, steps 1 and 2): the handler reads the body once and passes down the
/// tool's typed parameters, the doorway's caller and T16's request key. <see cref="StrategyId"/>
/// and <see cref="Input"/> are read and ignored.
/// </summary>
public sealed class AssistantInvocationRequest
{
    /// <summary>
    /// The strategy ID the caller named, if any. T22 (point C; T21 2.9): ignored. The copy that
    /// applies to the caller's side is the one the doorway reads, whatever is named here.
    /// </summary>
    public Guid? StrategyId { get; init; }

    /// <summary>
    /// The user input/prompt for the assistant. Read and ignored.
    /// </summary>
    public string? Input { get; init; }

    /// <summary>
    /// Optional tool name to invoke directly: the list's own name for it once the handler found it.
    /// Must be on #67 allowlist.
    /// </summary>
    public string? ToolName { get; init; }

    /// <summary>The call's <c>toolParameters</c>, parsed once into the tool's typed object.</summary>
    public DoorwayParameters Parameters { get; init; } = DoorwayParameters.None;

    /// <summary>Who calls the doorway (sub, participant ID, assistant bot ID).</summary>
    public DoorwayCaller? Caller { get; init; }

    /// <summary>T16's request key; null on a read.</summary>
    public IDoorwayRequestKey? RequestKey { get; init; }

    public static AssistantInvocationRequest Create(
        Guid? strategyId = null,
        string? input = null,
        string? toolName = null,
        DoorwayParameters? parameters = null,
        DoorwayCaller? caller = null,
        IDoorwayRequestKey? requestKey = null)
    {
        return new AssistantInvocationRequest
        {
            StrategyId = strategyId,
            Input = input,
            ToolName = toolName,
            Parameters = parameters ?? DoorwayParameters.None,
            Caller = caller,
            RequestKey = requestKey
        };
    }
}

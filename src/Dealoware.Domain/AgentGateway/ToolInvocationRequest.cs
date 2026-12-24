namespace Dealoware.Domain.AgentGateway;

using Dealoware.Domain.FieldAcl;

/// <summary>
/// Request to invoke a platform tool via the agent gateway.
/// T22 (task document 2.2, step 1): it carries the doorway's caller, the call's parameters parsed
/// once into the tool's typed object, and T16's request key, in place of the built dictionary of
/// raw values.
/// </summary>
public sealed class ToolInvocationRequest
{
    public string ToolName { get; }
    public FieldPrincipal Principal { get; }
    public FieldResourceContext ResourceContext { get; }

    /// <summary>The call's <c>toolParameters</c>, parsed once (<see cref="DoorwayParameters.None"/> when it has none).</summary>
    public DoorwayParameters Parameters { get; }

    /// <summary>Who calls the doorway; null only for a call made in a test with no doorway behind it.</summary>
    public DoorwayCaller? Caller { get; }

    /// <summary>T16's request key; null on a read, which ignores it (3.3).</summary>
    public IDoorwayRequestKey? RequestKey { get; }

    private ToolInvocationRequest(
        string toolName,
        FieldPrincipal principal,
        FieldResourceContext resourceContext,
        DoorwayParameters parameters,
        DoorwayCaller? caller,
        IDoorwayRequestKey? requestKey)
    {
        ToolName = toolName ?? throw new ArgumentNullException(nameof(toolName));
        Principal = principal ?? throw new ArgumentNullException(nameof(principal));
        ResourceContext = resourceContext ?? throw new ArgumentNullException(nameof(resourceContext));
        Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
        Caller = caller;
        RequestKey = requestKey;
    }

    public static ToolInvocationRequest Create(
        string toolName,
        FieldPrincipal principal,
        FieldResourceContext resourceContext,
        DoorwayParameters? parameters = null,
        DoorwayCaller? caller = null,
        IDoorwayRequestKey? requestKey = null)
    {
        return new ToolInvocationRequest(
            toolName,
            principal,
            resourceContext,
            parameters ?? DoorwayParameters.None,
            caller,
            requestKey);
    }
}

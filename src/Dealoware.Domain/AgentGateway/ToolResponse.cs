namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// Represents the response from a platform tool invocation.
/// Contains typed fields that will be scrubbed before entering model context.
/// T22 (task document 2.2, step 7): a refused call carries its <see cref="ToolRefusal"/>.
/// </summary>
public sealed class ToolResponse
{
    public string ToolName { get; }
    public bool Success { get; }
    public string? ErrorMessage { get; }
    public IReadOnlyList<AgentContextField> Fields { get; }

    /// <summary>The refusal of a call refused after its body was read; null otherwise.</summary>
    public ToolRefusal? Refusal { get; }

    private ToolResponse(string toolName, bool success, string? errorMessage, IReadOnlyList<AgentContextField> fields, ToolRefusal? refusal = null)
    {
        ToolName = toolName ?? throw new ArgumentNullException(nameof(toolName));
        Success = success;
        ErrorMessage = errorMessage;
        Fields = fields ?? throw new ArgumentNullException(nameof(fields));
        Refusal = refusal;
    }

    public static ToolResponse Ok(string toolName, params AgentContextField[] fields)
    {
        return new ToolResponse(toolName, true, null, fields.ToList().AsReadOnly());
    }

    public static ToolResponse Ok(string toolName, IEnumerable<AgentContextField> fields)
    {
        return new ToolResponse(toolName, true, null, fields.ToList().AsReadOnly());
    }

    public static ToolResponse Denied(string toolName, string reason)
    {
        return new ToolResponse(toolName, false, reason, Array.Empty<AgentContextField>());
    }

    public static ToolResponse Error(string toolName, string message)
    {
        return new ToolResponse(toolName, false, message, Array.Empty<AgentContextField>());
    }

    /// <summary>T22: the call is refused (3.4); no field.</summary>
    public static ToolResponse Refused(string toolName, ToolRefusal refusal)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return new ToolResponse(toolName, false, refusal.Text, Array.Empty<AgentContextField>(), refusal);
    }
}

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

    /// <summary>
    /// T22e1 (task document 3.2): a move's outcome, <c>done</c> (or, from T22f, <c>waits</c>);
    /// null on a read, which answers no outcome.
    /// </summary>
    public string? Outcome { get; }

    /// <summary>T22e1 (3.2): a move's fixed text, one per tool and outcome, never data; null on a read.</summary>
    public string? ResponseText { get; }

    private ToolResponse(
        string toolName,
        bool success,
        string? errorMessage,
        IReadOnlyList<AgentContextField> fields,
        ToolRefusal? refusal = null,
        string? outcome = null,
        string? responseText = null)
    {
        ToolName = toolName ?? throw new ArgumentNullException(nameof(toolName));
        Success = success;
        ErrorMessage = errorMessage;
        Fields = fields ?? throw new ArgumentNullException(nameof(fields));
        Refusal = refusal;
        Outcome = outcome;
        ResponseText = responseText;
    }

    /// <summary>
    /// T22e1 (task document 3.2): a move that took effect (<c>done</c>) or, from T22f, waits
    /// (<c>waits</c>): its fields and its fixed text.
    /// </summary>
    public static ToolResponse Moved(string toolName, string outcome, string responseText, IEnumerable<AgentContextField> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        ArgumentException.ThrowIfNullOrWhiteSpace(responseText);
        return new ToolResponse(toolName, true, null, fields.ToList().AsReadOnly(), null, outcome, responseText);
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

namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// Tool response after passing through the agent context scrubber.
/// Denied fields have been stripped; only allowed fields remain.
/// This is safe to pass to model context.
/// 
/// Stage C #67: Scrubbing uses same IFieldPolicy.Evaluate as API/DB wall.
/// </summary>
public sealed class ScrubbedToolResponse
{
    public string ToolName { get; }
    public bool Success { get; }
    public string? ErrorMessage { get; }
    
    /// <summary>
    /// Fields that passed Evaluate and are safe for model context.
    /// Denied fields have been stripped — they will not appear here.
    /// </summary>
    public IReadOnlyList<AgentContextField> AllowedFields { get; }
    
    /// <summary>
    /// Number of fields that were stripped by the scrubber.
    /// For audit/OTel touchpoint (soft weave only — no 5th Story).
    /// </summary>
    public int StrippedFieldCount { get; }

    /// <summary>
    /// T22 (task document 2.2, step 7): the refusal of a refused call, carried up unchanged so the
    /// handler can answer its status; null otherwise.
    /// </summary>
    public ToolRefusal? Refusal { get; }

    /// <summary>T22e1 (task document 3.2): a move's outcome, carried up unchanged; null on a read.</summary>
    public string? Outcome { get; }

    /// <summary>T22e1 (3.2): a move's fixed text, carried up unchanged; null on a read.</summary>
    public string? ResponseText { get; }

    private ScrubbedToolResponse(
        string toolName,
        bool success,
        string? errorMessage,
        IReadOnlyList<AgentContextField> allowedFields,
        int strippedFieldCount,
        ToolRefusal? refusal = null,
        string? outcome = null,
        string? responseText = null)
    {
        Outcome = outcome;
        ResponseText = responseText;
        ToolName = toolName ?? throw new ArgumentNullException(nameof(toolName));
        Success = success;
        ErrorMessage = errorMessage;
        AllowedFields = allowedFields ?? throw new ArgumentNullException(nameof(allowedFields));
        StrippedFieldCount = strippedFieldCount;
        Refusal = refusal;
    }

    public static ScrubbedToolResponse Create(
        string toolName,
        bool success,
        string? errorMessage,
        IReadOnlyList<AgentContextField> allowedFields,
        int strippedFieldCount,
        ToolRefusal? refusal = null,
        string? outcome = null,
        string? responseText = null)
    {
        return new ScrubbedToolResponse(toolName, success, errorMessage, allowedFields, strippedFieldCount, refusal, outcome, responseText);
    }

    public static ScrubbedToolResponse Denied(string toolName, string reason)
    {
        return new ScrubbedToolResponse(toolName, false, reason, Array.Empty<AgentContextField>(), 0);
    }
}

using System.Text.Json;

namespace Dealoware.Application.Assistant.Dtos;

/// <summary>
/// API request to invoke the thin OwnAgent assistant.
/// Stage C #66: X1 thin invocation model.
/// 
/// Security note: All tool I/O goes through #67 gateway.
/// LoginEmail never exposed in responses.
/// </summary>
public sealed class AssistantInvokeRequest
{
    /// <summary>
    /// Optional strategy ID. T22 (point C): read and ignored; the copy that applies to the
    /// caller's side is the one the doorway reads.
    /// </summary>
    public Guid? StrategyId { get; set; }

    /// <summary>
    /// Optional user input for the assistant.
    /// X1 thin: Simple string. Fuller input → V1.
    /// </summary>
    public string? Input { get; set; }

    /// <summary>
    /// Optional tool name to invoke via #67 gateway.
    /// Must be on platform tools allowlist.
    /// </summary>
    public string? ToolName { get; set; }

    /// <summary>
    /// Optional parameters for tool invocation. T22 (task document 2.2, step 1): read as raw JSON,
    /// so a member sent twice or in two spellings can be seen and refused, and parsed once by the
    /// handler into the tool's typed parameters.
    /// </summary>
    public JsonElement? ToolParameters { get; set; }
}

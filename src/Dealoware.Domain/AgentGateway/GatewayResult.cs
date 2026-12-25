namespace Dealoware.Domain.AgentGateway;

/// <summary>
/// Result from the agent gateway after processing a tool invocation.
/// Contains the scrubbed response safe for model context.
/// </summary>
public sealed class GatewayResult
{
    public bool Success { get; }
    public string? ErrorCode { get; }
    public string? ErrorMessage { get; }
    public ScrubbedToolResponse? Response { get; }

    /// <summary>
    /// T22 (task document 2.2, step 7): the refusal of a call the executor refused, carried up to
    /// the handler; null otherwise.
    /// </summary>
    public ToolRefusal? Refusal { get; }

    /// <summary>
    /// T22 (task document 2.2, step 3; question 11): the one text of a fault in the executor or the
    /// gateway, never an exception's message, so no value of a fault reaches a model.
    /// </summary>
    public const string FaultText = "The action could not be completed.";

    private GatewayResult(bool success, string? errorCode, string? errorMessage, ScrubbedToolResponse? response, ToolRefusal? refusal = null)
    {
        Success = success;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
        Response = response;
        Refusal = refusal;
    }

    public static GatewayResult Ok(ScrubbedToolResponse response)
    {
        return new GatewayResult(true, null, null, response);
    }

    /// <summary>
    /// Tool not on allowlist — deny-by-default.
    /// </summary>
    public static GatewayResult ToolNotAllowed(string toolName)
    {
        return new GatewayResult(false, "TOOL_NOT_ALLOWED", $"Tool '{toolName}' is not on the allowlist", null);
    }

    /// <summary>
    /// Principal is not authenticated.
    /// </summary>
    public static GatewayResult Unauthenticated()
    {
        return new GatewayResult(false, "UNAUTHENTICATED", "Authentication required", null);
    }

    /// <summary>
    /// Principal is not an agent.
    /// </summary>
    public static GatewayResult NotAnAgent()
    {
        return new GatewayResult(false, "NOT_AGENT", "Only agents may invoke tools via gateway", null);
    }

    /// <summary>
    /// Tool attempted to return undeclared FieldClasses.
    /// </summary>
    public static GatewayResult UndeclaredFieldClass(string toolName)
    {
        return new GatewayResult(false, "UNDECLARED_FIELD", $"Tool '{toolName}' returned undeclared FieldClass", null);
    }

    /// <summary>
    /// Access denied by FieldPolicy for all fields.
    /// </summary>
    public static GatewayResult AccessDenied(string toolName)
    {
        return new GatewayResult(false, "ACCESS_DENIED", $"Access denied for tool '{toolName}'", null);
    }

    /// <summary>
    /// Internal error during tool execution.
    /// </summary>
    public static GatewayResult Error(string message)
    {
        return new GatewayResult(false, "ERROR", message, null);
    }

    /// <summary>
    /// T22: a fault in the executor or the gateway, answered with the fixed <see cref="FaultText"/>.
    /// </summary>
    public static GatewayResult Fault()
    {
        return new GatewayResult(false, "ERROR", FaultText, null);
    }

    /// <summary>
    /// T22 (task document 2.2, step 7): the executor refused the call (3.4). The scrubbed response
    /// carries the refusal and no field.
    /// </summary>
    public static GatewayResult Refused(ScrubbedToolResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var refusal = response.Refusal ?? throw new ArgumentException("The response holds no refusal.", nameof(response));
        return new GatewayResult(false, "REFUSED", refusal.Text, response, refusal);
    }
}

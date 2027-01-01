namespace Dealoware.Application.Assistant.Mapping;

using Dealoware.Application.Assistant.Dtos;
using Dealoware.Domain.Assistant;

/// <summary>
/// Maps domain Assistant types to API DTOs.
/// Stage C #66: Ensures no LoginEmail or denied fields leak through.
/// </summary>
public static class AssistantMapper
{
    public static AssistantInvokeResponse ToResponse(AssistantResult result)
    {
        return new AssistantInvokeResponse
        {
            Success = result.Success,
            // T22e1 (task document 3.2): a move's outcome; a read leaves it out.
            Outcome = result.ToolResponse?.Outcome,
            ErrorCode = result.ErrorCode,
            ErrorMessage = result.ErrorMessage,
            ResponseText = result.ResponseText,
            ToolResult = MapToolResponse(result.ToolResponse),
            StrategyUsed = MapStrategyContext(result.StrategyContext)
        };
    }

    public static AssistantCapabilitiesResponse ToResponse(AssistantCapabilities capabilities)
    {
        return new AssistantCapabilitiesResponse
        {
            AvailableTools = capabilities.AvailableTools.ToList(),
            HasStrategies = capabilities.HasStrategies,
            StrategyCount = capabilities.StrategyCount
        };
    }

    /// <summary>
    /// T22 (task document 2.2, step 1): the body as the handler read it once: the list's own name
    /// for the tool, its typed parameters, the doorway's caller and T16's key.
    /// </summary>
    public static AssistantInvocationRequest ToDomain(
        AssistantInvokeRequest request,
        string? toolName,
        Domain.AgentGateway.DoorwayParameters parameters,
        Domain.AgentGateway.DoorwayCaller caller,
        Domain.AgentGateway.IDoorwayRequestKey? requestKey = null)
    {
        return AssistantInvocationRequest.Create(
            strategyId: request.StrategyId,
            input: request.Input,
            toolName: toolName,
            parameters: parameters,
            caller: caller,
            requestKey: requestKey);
    }

    /// <summary>
    /// T22 (task document 3.2, 3.4): a refusal with a reason, 403 or 429: <c>outcome</c>
    /// <c>refused</c>, its reason, <c>errorCode</c> <c>REFUSED</c> and its text.
    /// </summary>
    public static AssistantInvokeResponse ToRefusalResponse(Domain.AgentGateway.ToolRefusal refusal)
    {
        return new AssistantInvokeResponse
        {
            Success = false,
            Outcome = "refused",
            Reason = refusal.Reason,
            // T22e1 (3.2, 3.4): REFUSED for the doorway's own rules and limits, MOVE_REFUSED for
            // a refusal of the move's own route (no reason).
            ErrorCode = refusal.ErrorCode ?? Domain.AgentGateway.ToolRefusal.RefusedCode,
            ErrorMessage = refusal.Text,
            NegotiationId = refusal.NegotiationId
        };
    }

    private static AssistantToolResult? MapToolResponse(
        Domain.AgentGateway.ScrubbedToolResponse? toolResponse)
    {
        if (toolResponse is null) return null;

        return new AssistantToolResult
        {
            ToolName = toolResponse.ToolName,
            Success = toolResponse.Success,
            ErrorMessage = toolResponse.ErrorMessage,
            AllowedFields = toolResponse.AllowedFields
                .Select(f => new AssistantContextField
                {
                    Name = f.Name,
                    FieldClass = f.FieldClass.Name,
                    Value = f.Value
                })
                .ToList(),
            StrippedFieldCount = toolResponse.StrippedFieldCount
        };
    }

    private static AssistantStrategyInfo? MapStrategyContext(AssistantStrategyContext? context)
    {
        if (context is null) return null;

        return new AssistantStrategyInfo
        {
            StrategyId = context.StrategyId,
            StrategyName = context.StrategyName
        };
    }
}

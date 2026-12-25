namespace Dealoware.Domain.Assistant;

using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Strategies;

/// <summary>
/// Thin OwnAgent-only Strategy-driven AI Assistant runtime implementation.
/// Stage C #66: Mandatory bind to #67 gateway; OwnAgent 1:1 only.
/// Stage C #68: Per-Participant meters + hard cutoff (fail-closed).
/// 
/// Security enforcement:
/// 1. OwnAgent-only 1:1 — acts only for owning Participant; never Counterparty/Stranger
/// 2. StrategyBody via FieldPolicy — consume via IFieldPolicy.Evaluate OwnAgent R/W
/// 3. Mandatory #67 bind — all tool I/O via IAgentGateway only; no raw DB/HTTP
/// 4. No LoginEmail — agent principal never sees LoginEmail (policy enforced)
/// 5. Authn fail-closed — requires validated ownerSub from #5 principal
///
/// T22 (task document 2.2, step 2; point C): the strategy ID a caller names is ignored. No
/// original is loaded and <c>strategyUsed</c> is never set: the copy that applies to the caller's
/// side is what <c>get_strategy</c> reads. T22e2 (2.7; E6.4): the Stage C usage counter is gone
/// from the doorway: the service neither checks nor records it (no <c>BUDGET_EXHAUSTED</c>, no
/// <c>NO_BUDGET</c>), and nothing at the doorway reads or writes <c>ParticipantBudgets</c>. The
/// safety limit, taken by the doorway's handler before the service runs, replaces it.
/// 
/// OUT: Fuller Assistant (V1); free-form engine (V1); A5 sandbox (V4); LLM provision.
/// Soft OTel/audit touchpoints only — no 5th Story.
/// </summary>
public sealed class AssistantService : IAssistantService
{
    private readonly IAgentGateway _gateway;
    private readonly IStrategyRepository _strategyRepository;

    public AssistantService(
        IAgentGateway gateway,
        IStrategyRepository strategyRepository,
        IFieldPolicy fieldPolicy)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _strategyRepository = strategyRepository ?? throw new ArgumentNullException(nameof(strategyRepository));
        // T22: the policy is the gateway's scrubber's to apply; the service no longer reads a strategy.
        ArgumentNullException.ThrowIfNull(fieldPolicy);
    }

    public async Task<AssistantResult> InvokeAsync(string ownerSub, AssistantInvocationRequest request)
    {
        if (string.IsNullOrWhiteSpace(ownerSub))
        {
            return AssistantResult.Error("INVALID_OWNER", "Owner subject identifier required");
        }

        var agentPrincipal = FieldPrincipal.Agent(ownerSub);
        var resourceContext = FieldResourceContext.ForSelfProfile(ownerSub);

        if (!string.IsNullOrWhiteSpace(request.ToolName))
        {
            if (!_gateway.IsToolAvailable(request.ToolName))
            {
                return AssistantResult.ToolNotAllowed(request.ToolName);
            }

            var toolRequest = ToolInvocationRequest.Create(
                request.ToolName,
                agentPrincipal,
                resourceContext,
                request.Parameters,
                request.Caller,
                request.RequestKey);

            var gatewayResult = await _gateway.InvokeToolAsync(toolRequest);

            if (!gatewayResult.Success)
            {
                return AssistantResult.GatewayError(gatewayResult);
            }

            return AssistantResult.ToolInvoked(gatewayResult.Response!);
        }

        return AssistantResult.Ok(
            responseText: "OwnAgent assistant ready. Use a tool or provide strategy context.");
    }

    public async Task<AssistantCapabilities> GetCapabilitiesAsync(string ownerSub)
    {
        if (string.IsNullOrWhiteSpace(ownerSub))
        {
            return AssistantCapabilities.Create(Array.Empty<string>(), 0);
        }

        var availableTools = _gateway.GetAvailableToolNames();

        var strategies = await _strategyRepository.GetByOwnerAsync(ownerSub);

        return AssistantCapabilities.Create(availableTools, strategies.Count);
    }
}

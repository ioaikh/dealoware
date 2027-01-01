using System.Diagnostics;
using System.Globalization;
using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Application.Assistant.Dtos;
using Dealoware.Application.Assistant.Mapping;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Assistant;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Thin OwnAgent-only Strategy-driven AI Assistant endpoints.
/// MVP Stage C #66: X1 thin assistant behind #67 gateway.
/// 
/// Security SD checklist points enforced:
/// 1. OwnAgent-only 1:1 — acts only for owning Participant
/// 2. StrategyBody via FieldPolicy — OwnAgent R/W for owner only
/// 3. Mandatory bind #67 — platform tools/gateway only
/// 4. No LoginEmail — never in context packs/tool outputs
/// 5. Authn/IDOR fail-closed — unauth 401; wrong principal 403/404
/// 
/// OUT: Fuller Assistant (V1); free-form engine (V1); A5 sandbox (V4);
///      Multi-party; LLM provision; #68 meters; #69 UI.
/// </summary>
public static class AssistantEndpoints
{
    public static void MapAssistantEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/assistant");

        group.MapPost("/invoke", InvokeAssistant)
            .WithName("InvokeAssistant")
            .AllowAssistantScope()
            .Produces<AssistantInvokeResponse>(StatusCodes.Status200OK)
            .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status422UnprocessableEntity)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/capabilities", GetCapabilities)
            .WithName("GetAssistantCapabilities")
            .AllowAssistantScope()
            .Produces<AssistantCapabilitiesResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// Invokes the thin OwnAgent assistant for the authenticated owner.
    /// All tool I/O goes through #67 gateway exclusively.
    ///
    /// T22 (task document 2.2, steps 1 to 7; 3.3; 3.4): the caller is always an assistant key or
    /// its token (T20's gate refuses every other caller here, question 1 (c)). The handler reads
    /// the body once: the tool by the list's own name for it, and <c>toolParameters</c> as raw JSON
    /// parsed into the tool's typed parameters (400 in the validation shape for what it refuses).
    /// <c>strategyId</c> and <c>input</c> are read and ignored. A refusal carried up from the
    /// executor is answered with its status: 404 with no body; with a reason, the doorway's
    /// refusal shape; otherwise <c>{"error": text}</c>. One log line per call: the tool, the
    /// assistant bot's ID, the target's ID, the outcome and the time taken, never a value of the
    /// body, the sub or the key (4.5).
    /// </summary>
    private static async Task<IResult> InvokeAssistant(
        HttpContext context,
        AssistantInvokeRequest request,
        IAssistantService assistantService,
        IToolAllowlist allowlist,
        IRequestReceiptRepository receipts,
        DoorwayLimits limits,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        if (caller is null || string.IsNullOrWhiteSpace(caller.Sub))
            return Results.Unauthorized();

        // T20's gate has already refused every other caller here (question 1 (c)); this keeps the
        // rule where the doorway's caller is read.
        if (!caller.IsAssistantScope || caller.BotId is not { } botId)
            return Results.Json(new { error = CallerScopeGate.OnlyAssistantKeyAtDoorway }, statusCode: StatusCodes.Status403Forbidden);

        var started = Stopwatch.GetTimestamp();
        var logger = loggerFactory.CreateLogger(DoorwayLogCategory);

        string? listedName = null;
        var parameters = DoorwayParameters.None;
        DoorwayRequestKey? requestKey = null;
        var named = !string.IsNullOrWhiteSpace(request.ToolName);
        var listed = named ? allowlist.GetTool(request.ToolName!) : null;

        // T22e2 (2.2, step 1; 2.7; 3.4's order of checks): once the body names a tool, the safety
        // counter before anything else is checked, so a call refused later for its body, its tool
        // or its target still counts; for list_artifacts, T18's search counter in the same
        // statement (point J), since this route carries no search mark for T18's step.
        if (named)
        {
            var search = listed?.Name == DoorwayTools.ListArtifacts;
            var counted = await limits.TakeSafetyAsync(caller.ParticipantId, caller.Sub, search, cancellationToken);
            if (counted.SearchRetryAfterSeconds is { } searchWait)
            {
                LogCall(logger, listed!.Name, botId, null, Status(StatusCodes.Status429TooManyRequests), started);
                return Speed.SpeedLimited.RateLimited(searchWait);
            }

            if (counted.Refusal is { } limited)
            {
                LogCall(logger, listed?.Name ?? "unknown", botId, null,
                    limited.Reason is { } reason ? $"refused {reason}" : Status(limited.Status), started);
                return AnswerRefusal(context, limited).Answer;
            }
        }

        if (listed is { } tool)
        {
            listedName = tool.Name;
            var (read, faults) = DoorwayParameterReader.Read(tool.Name, request.ToolParameters);
            if (faults is not null)
            {
                LogCall(logger, listedName, botId, null, Status(StatusCodes.Status400BadRequest), started);
                return Results.ValidationProblem(faults);
            }

            parameters = read!;

            // T22e1 (2.2, step 1; 3.3): a move reads T16's key, route name InvokeAssistant, with
            // the listed tool name and the typed parameters as its body: input and strategyId are
            // not in its hash, nor the order or spelling of the members. T47: suggest_knowledge
            // reads it too; its target "bot" is the calling bot, so there the bot is part of what
            // was sent: the same words from another bot of the owner's are another request. A read
            // ignores the key.
            if (DoorwayTools.TakesRequestKey(tool.Name))
            {
                object keyBody = parameters is KnowledgeSuggestionParameters { Target: KnowledgeSubjectKind.Bot }
                    ? new { toolName = tool.Name, toolParameters = (object)parameters, bot = botId }
                    : new { toolName = tool.Name, toolParameters = (object)parameters };
                if (DealIdempotency.Begin(context, caller.Sub, keyBody, receipts, out var key) is { } keyRefused)
                {
                    LogCall(logger, listedName, botId, parameters.TargetId, Status(StatusCodes.Status400BadRequest), started);
                    return keyRefused;
                }

                requestKey = key is null ? null : new DoorwayRequestKey(key);
            }
        }

        var domainRequest = AssistantMapper.ToDomain(
            request,
            listedName ?? request.ToolName,
            parameters,
            new DoorwayCaller(caller.Sub, caller.ParticipantId, botId) { SignedByPlatform = Platform.PlatformSignature.IsSigned(context) },
            requestKey);
        var result = await assistantService.InvokeAsync(caller.Sub, domainRequest);

        var (answer, status) = Answer(context, result);
        LogCall(logger, listedName ?? (named ? "unknown" : "none"), botId, parameters.TargetId, OutcomeOf(result, status), started);
        return answer;
    }

    /// <summary>
    /// T22e1 (4.5): the outcome a log line names: <c>done</c> for a move that took effect,
    /// <c>refused</c> with its reason for a refusal by the doorway's rules, otherwise the status.
    /// </summary>
    private static string OutcomeOf(AssistantResult result, int status)
    {
        if (result.Success && result.ToolResponse?.Outcome is { } outcome)
            return outcome;
        if (result.Refusal is { Reason: { } reason })
            return $"refused {reason}";
        return Status(status);
    }

    private static string Status(int status) => status.ToString(CultureInfo.InvariantCulture);

    /// <summary>T22 (task document 4.5): the category of the doorway's one line per call.</summary>
    public const string DoorwayLogCategory = "Dealoware.Api.Assistant.Doorway";

    private static (IResult Answer, int Status) Answer(HttpContext context, AssistantResult result)
    {
        if (result.Success)
            return (Results.Ok(AssistantMapper.ToResponse(result)), StatusCodes.Status200OK);

        if (result.Refusal is { } refusal)
            return AnswerRefusal(context, refusal);

        var response = AssistantMapper.ToResponse(result);
        return result.ErrorCode switch
        {
            "UNAUTHENTICATED" => (Results.Unauthorized(), StatusCodes.Status401Unauthorized),
            "NOT_AGENT" => (Results.Forbid(), StatusCodes.Status403Forbidden),
            "ACCESS_DENIED" => (Results.Forbid(), StatusCodes.Status403Forbidden),
            // T22e1 (2.2, step 6; 3.4): a fault in the executor or the gateway is the server's,
            // 500 with the gateway's fixed text, so a caller never changes a good request for it.
            "ERROR" => (Results.Json(response, statusCode: StatusCodes.Status500InternalServerError), StatusCodes.Status500InternalServerError),
            _ => (Results.BadRequest(response), StatusCodes.Status400BadRequest)
        };
    }

    /// <summary>
    /// A refusal's answer: 404 with no body; with a reason or a move's route, the doorway's refusal
    /// shape; otherwise <c>{"error": text}</c>; <c>Retry-After</c> when it carries a wait.
    /// </summary>
    private static (IResult Answer, int Status) AnswerRefusal(HttpContext context, ToolRefusal refusal)
    {
        if (refusal.Status == StatusCodes.Status404NotFound)
            return (Results.NotFound(), refusal.Status);

        // T67: a start whose participant was switched off while it ran, as the public route answers it.
        if (refusal.Status == StatusCodes.Status401Unauthorized)
            return (Results.Unauthorized(), refusal.Status);

        if (refusal.Wait is { } wait)
            context.Response.Headers.RetryAfter = ((long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

        return refusal.InRefusalShape
            ? (Results.Json(AssistantMapper.ToRefusalResponse(refusal), statusCode: refusal.Status), refusal.Status)
            : (Results.Json(new { error = refusal.Text }, statusCode: refusal.Status), refusal.Status);
    }

    private static void LogCall(ILogger logger, string tool, Guid botId, Guid? targetId, string outcome, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        logger.LogInformation(
            "Doorway call: tool {Tool}, assistant bot {BotId}, target {TargetId}, outcome {Outcome}, {ElapsedMs} ms",
            tool,
            botId,
            targetId?.ToString() ?? "none",
            outcome,
            (long)elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// Gets available assistant capabilities for the authenticated owner.
    /// Only returns tools available via #67 gateway.
    /// 
    /// Security:
    /// - Requires valid #5 principal (unauth → 401)
    /// - CRITICAL: No LoginEmail tool exposed
    /// </summary>
    private static async Task<IResult> GetCapabilities(
        HttpContext context,
        IAssistantService assistantService,
        CancellationToken cancellationToken)
    {
        var caller = await AuthHelper.GetCallerAsync(context, cancellationToken);
        if (caller is null || string.IsNullOrWhiteSpace(caller.Sub))
            return Results.Unauthorized();

        // As in InvokeAssistant: T20's gate has already refused every other caller (question 1 (c)).
        if (!caller.IsAssistantScope)
            return Results.Json(new { error = CallerScopeGate.OnlyAssistantKeyAtDoorway }, statusCode: StatusCodes.Status403Forbidden);

        var capabilities = await assistantService.GetCapabilitiesAsync(caller.Sub);
        var response = AssistantMapper.ToResponse(capabilities);

        return Results.Ok(response);
    }
}

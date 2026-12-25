using System.Diagnostics;
using System.Globalization;
using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Application.Assistant.Dtos;
using Dealoware.Application.Assistant.Mapping;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Assistant;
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
            .Produces(StatusCodes.Status422UnprocessableEntity);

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
        var named = !string.IsNullOrWhiteSpace(request.ToolName);
        if (named && allowlist.GetTool(request.ToolName!) is { } tool)
        {
            listedName = tool.Name;
            var (read, faults) = DoorwayParameterReader.Read(tool.Name, request.ToolParameters);
            if (faults is not null)
            {
                LogCall(logger, listedName, botId, null, StatusCodes.Status400BadRequest, started);
                return Results.ValidationProblem(faults);
            }

            parameters = read!;
        }

        var domainRequest = AssistantMapper.ToDomain(
            request,
            listedName ?? request.ToolName,
            parameters,
            new DoorwayCaller(caller.Sub, caller.ParticipantId, botId));
        var result = await assistantService.InvokeAsync(caller.Sub, domainRequest);

        var (answer, status) = Answer(context, result);
        LogCall(logger, listedName ?? (named ? "unknown" : "none"), botId, parameters.TargetId, status, started);
        return answer;
    }

    /// <summary>T22 (task document 4.5): the category of the doorway's one line per call.</summary>
    public const string DoorwayLogCategory = "Dealoware.Api.Assistant.Doorway";

    private static (IResult Answer, int Status) Answer(HttpContext context, AssistantResult result)
    {
        if (result.Success)
            return (Results.Ok(AssistantMapper.ToResponse(result)), StatusCodes.Status200OK);

        if (result.Refusal is { } refusal)
        {
            if (refusal.Status == StatusCodes.Status404NotFound)
                return (Results.NotFound(), refusal.Status);

            if (refusal.Wait is { } wait)
                context.Response.Headers.RetryAfter = ((long)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

            return refusal.Reason is null
                ? (Results.Json(new { error = refusal.Text }, statusCode: refusal.Status), refusal.Status)
                : (Results.Json(AssistantMapper.ToRefusalResponse(refusal), statusCode: refusal.Status), refusal.Status);
        }

        var response = AssistantMapper.ToResponse(result);
        return result.ErrorCode switch
        {
            "UNAUTHENTICATED" => (Results.Unauthorized(), StatusCodes.Status401Unauthorized),
            "NOT_AGENT" => (Results.Forbid(), StatusCodes.Status403Forbidden),
            "ACCESS_DENIED" => (Results.Forbid(), StatusCodes.Status403Forbidden),
            _ => (Results.BadRequest(response), StatusCodes.Status400BadRequest)
        };
    }

    private static void LogCall(ILogger logger, string tool, Guid botId, Guid? targetId, int status, long started)
    {
        var elapsed = Stopwatch.GetElapsedTime(started);
        logger.LogInformation(
            "Doorway call: tool {Tool}, assistant bot {BotId}, target {TargetId}, outcome {Outcome}, {ElapsedMs} ms",
            tool,
            botId,
            targetId?.ToString() ?? "none",
            status,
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

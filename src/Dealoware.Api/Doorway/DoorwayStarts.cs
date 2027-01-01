using Dealoware.Api.Endpoints;
using Dealoware.Api.Moves;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T67 (E5.11): the doorway's <c>start_negotiation</c>, through <see cref="NegotiationStarts"/>, the
/// code <c>POST /negotiations</c> runs, with every check it has. It adds the assistant bot on the
/// start's event (E7.1), the doorway's answer (what <c>get_negotiation</c> answers, and the
/// parameters the owner must still set) and its receipt under T16's key. The start names no
/// strategy, so the owner's side gets its default copy (E5.8).
/// It is no move: no guard judges it. It is its side's first call of the day on the new negotiation;
/// a repeat answered from its receipt is not counted there.
/// </summary>
public sealed class DoorwayStarts
{
    public const string StartedText = "Negotiation started.";

    private readonly NegotiationStarts _starts;
    private readonly DoorwayLimits _limits;
    private readonly ILogger _logger;

    public DoorwayStarts(NegotiationStarts starts, DoorwayLimits limits, ILoggerFactory loggerFactory)
    {
        _starts = starts;
        _limits = limits;
        _logger = loggerFactory.CreateLogger(AssistantEndpoints.DoorwayLogCategory);
    }

    public async Task<ToolResponse> StartAsync(
        AgentTool tool, DoorwayCaller caller, StartParameters sent, IDoorwayRequestKey? requestKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(sent);
        try
        {
            return await RunAsync(tool, caller, sent, DoorwayRequestKey.Of(requestKey), cancellationToken);
        }
        catch (Exception exception)
        {
            // As a move's fault: its type only; the gateway answers its fixed text, 500.
            _logger.LogWarning("Doorway fault: {ExceptionType}", exception.GetType().FullName);
            throw;
        }
    }

    private async Task<ToolResponse> RunAsync(
        AgentTool tool, DoorwayCaller caller, StartParameters sent, DealKey? key, CancellationToken cancellationToken)
    {
        StartResult result;
        try
        {
            result = await _starts.StartAsync(
                StartOrigin.Doorway(key, caller.BotId, answer => Answer(tool, caller, answer)),
                new CreateNegotiationRequest { ArtifactId = sent.ArtifactId, CallerIntent = sent.CallerIntent },
                caller.Sub,
                cancellationToken);
        }
        catch (Exception exception) when (DealIdempotency.IsReceiptRace(exception)
                                          || exception is DbUpdateConcurrencyException
                                          || DatabaseErrors.IsTransactionCollision(exception))
        {
            // As a move's (DoorwayMoveRunner): the committed twin's answer, or its own refusal.
            if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } twin)
                return FromStored(tool, twin);
            if (DealIdempotency.IsReceiptRace(exception))
                return ToolResponse.Refused(tool.Name, ToolRefusal.MoveRefused(StatusCodes.Status409Conflict, DealIdempotency.InProgress));
            return ToolResponse.Refused(tool.Name, DatabaseErrors.IsTransactionCollision(exception)
                ? DoorwayMoveRunner.Collision
                : ToolRefusal.MoveRefused(StatusCodes.Status409Conflict, EngineWriteConflictMiddleware.Message));
        }

        if (result.Answer is { } started)
        {
            // Its count alone matters: the first call of a day is within every limit, and the start stands.
            await _limits.TakeDailyAsync(started.Negotiation, caller.Sub, cancellationToken);
            return DoorwayMoveRunner.Moved(
                tool, started.Answer as DoorwayMoveReceipt ?? throw new InvalidOperationException("A doorway start answers its receipt."), Said);
        }

        // T16's stored answer, also when the refusal is only its committed twin's doing.
        if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } stored)
            return FromStored(tool, stored);
        return ToolResponse.Refused(tool.Name, RefusalOf(result));
    }

    /// <summary>
    /// The doorway's fields, checked against the tool's declarations before the commit, so a start
    /// never commits with an answer the gateway would refuse. Of the default copies made, only the
    /// caller's own is read.
    /// </summary>
    private static StartAnswer Answer(AgentTool tool, DoorwayCaller caller, StartAnswer routeAnswer)
    {
        var fields = DoorwayNegotiationFields.Of(routeAnswer.Negotiation, caller.Sub, DoorwayNegotiationFields.OwnState.Nothing);
        foreach (var copy in routeAnswer.Defaults.Where(d => d.OwnerParticipantId == caller.Sub))
            fields.AddRange(DoorwayNegotiationFields.NotSet(copy));

        if (fields.Exists(f => !tool.DeclaresAccess(f.FieldClass, FieldAction.Read)))
            throw new InvalidOperationException("A doorway start's answer holds a class its tool does not declare.");

        var receipt = new DoorwayMoveReceipt
        {
            Outcome = DoorwayMoveRunner.Done,
            Fields = fields.Select(f => new DoorwayStoredField { Name = f.Name, FieldClass = f.FieldClass.Name, Value = f.Value }).ToList()
        };
        return routeAnswer with { StatusCode = StatusCodes.Status200OK, Answer = receipt, Location = null };
    }

    private static ToolResponse FromStored(AgentTool tool, DoorwayStoredAnswer stored) => DoorwayMoveRunner.FromStored(tool, stored, Said);

    private static (string Outcome, string Text) Said(string stored)
        => stored == DoorwayMoveRunner.Done
            ? (stored, StartedText)
            : throw new ArgumentOutOfRangeException(nameof(stored), stored, "Not an outcome of a start.");

    /// <summary>
    /// The route's refusal at the doorway: its status and its words, <c>MOVE_REFUSED</c>, with the
    /// live negotiation there is; 404 with no body for a listing there is not; 401 as the route's.
    /// </summary>
    private static ToolRefusal RefusalOf(StartResult result) => result switch
    {
        { StatusCode: StatusCodes.Status404NotFound } => ToolRefusal.NotFound,
        { StatusCode: StatusCodes.Status401Unauthorized } => new ToolRefusal(null, StatusCodes.Status401Unauthorized, null),
        { Errors: { } errors } => ToolRefusal.MoveRefused(result.StatusCode, string.Join(" ", errors.SelectMany(e => e.Value))),
        { Error: { } error } => ToolRefusal.MoveRefused(result.StatusCode, error) with
        {
            NegotiationId = result.NegotiationId,
            Wait = result.RetryAfterSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null
        },
        _ => throw new InvalidOperationException("A refused start names its refusal.")
    };
}

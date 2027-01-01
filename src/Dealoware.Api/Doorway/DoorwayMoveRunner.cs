using System.Reflection;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Moves;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22e1 (task document 2.2, step 1; question 11): T16's request key of a doorway move, over the
/// API's <see cref="DealKey"/>. The handler's <c>Begin</c> read it with the route name
/// <c>InvokeAssistant</c> and, as the body, the listed tool name and the typed parameters, so
/// <c>input</c>, <c>strategyId</c> and the order or spelling of members are not in its hash.
/// </summary>
public sealed class DoorwayRequestKey : IDoorwayRequestKey
{
    public DoorwayRequestKey(DealKey key)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
    }

    public DealKey Key { get; }

    /// <summary>T16's key of a doorway call; null when it has none.</summary>
    internal static DealKey? Of(IDoorwayRequestKey? requestKey) => requestKey switch
    {
        null => null,
        DoorwayRequestKey doorwayKey => doorwayKey.Key,
        _ => throw new InvalidOperationException("A doorway call's key is the doorway's own.")
    };

    public Task<DoorwayStoredAnswer?> ReplayAsync(CancellationToken cancellationToken) => Key.ReplayStoredAsync(cancellationToken);
}

/// <summary>
/// T22e1 (task document 2.2, "the answer builder"): what a doorway move's receipt stores: its
/// outcome and its field list, each field's name, class and value. Never the route's answer
/// object, and never a <c>rewrite</c>; a repeat rebuilds the fields from it and sends them through
/// the gateway's declaration check and scrub again.
/// </summary>
public sealed class DoorwayMoveReceipt
{
    public string Outcome { get; set; } = string.Empty;

    public List<DoorwayStoredField> Fields { get; set; } = [];
}

/// <summary>One stored field of a doorway move's receipt.</summary>
public sealed class DoorwayStoredField
{
    public string Name { get; set; } = string.Empty;

    public string FieldClass { get; set; } = string.Empty;

    public object? Value { get; set; }
}

/// <summary>
/// T22e1 (E5.3, E5.4; task document 2.2, 2.4, 2.5, 2.8, 2.12): the doorway's place, counter,
/// decline, withdraw and close, each through <see cref="DealMoves"/>, the code the public route
/// runs, with the doorway's origin:
/// <list type="bullet">
/// <item>the assistant bot written to the history's <c>DoorwayBotId</c>;</item>
/// <item><b>the guard</b> (<see cref="DoorwayGuard"/>) at the move's fixed point, inside its
/// transaction after the negotiation's hold (the doorway close takes it first, point L);</item>
/// <item><b>the final-move write</b>: a stopped side's decline or close adds its
/// <c>DoorwayFinalMoves</c> row after the move's own writes (question 6);</item>
/// <item><b>the answer builder</b>: the doorway's field list, checked against the tool's
/// declarations before the commit, which is what the receipt stores.</item>
/// </list>
/// Then, as T16's <c>RunAsync</c> does for a public move (2.2, step 6): a lost race for the key's
/// claim, a concurrency exception or a transaction collision answers the committed twin's stored
/// answer; otherwise a lost claim is 409 <c>InProgress</c> and a collision 503. A keyed move
/// refused (by its route or by the guard) first looks for a committed twin under the same key and
/// answers it in place of the refusal, recording nothing. With no twin, a refusal of the round
/// limit's first try or of the repeat records the stop row and stages <c>doorway-stopped</c>, in a
/// transaction of its own after the move's rolled back (2.12). Any other exception logs its type
/// only and goes up as the gateway's fixed fault (500).
/// </summary>
public sealed class DoorwayMoveRunner
{
    /// <summary>T18's text for a call to try again (3.4: a collision with no committed twin, 503).</summary>
    public const string TryAgainShortly = "Try again shortly.";

    /// <summary>A collision's wait before trying again (3.4): one second.</summary>
    public static readonly TimeSpan CollisionWait = TimeSpan.FromSeconds(1);

    /// <summary>The answer of that collision: 503, its text and its wait.</summary>
    internal static ToolRefusal Collision { get; } = new(null, StatusCodes.Status503ServiceUnavailable, TryAgainShortly, CollisionWait);

    public const string PrimaryKeyOfFinalMoves = "PK_" + DoorwayFinalMove.TableName;
    public const string FinalMovesKeyColumns = DoorwayFinalMove.TableName + ".NegotiationId, " + DoorwayFinalMove.TableName + ".Side";
    public const string PrimaryKeyOfStops = "PK_" + DoorwayStop.TableName;
    public const string StopsKeyColumns = DoorwayStop.TableName + ".NegotiationId, " + DoorwayStop.TableName + ".Side";

    private static readonly IReadOnlyDictionary<string, FieldClass> Classes = typeof(FieldClass)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(FieldClass))
        .Select(f => (FieldClass)f.GetValue(null)!)
        .ToDictionary(c => c.Name, StringComparer.Ordinal);

    private readonly DealMoves _moves;
    private readonly DoorwayGuard _guard;
    private readonly INegotiationRepository _negotiations;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly IEngineEventLog _eventLog;
    private readonly DealowareDbContext _db;
    private readonly DoorwayLimits _limits;
    private readonly DoorwayAccepts _accepts;
    private readonly ILogger _logger;

    /// <summary>T22f: what an accept's hook answers when the accept takes the wait path (never sent).</summary>
    private static readonly object WaitPath = new();

    public DoorwayMoveRunner(
        DealMoves moves,
        DoorwayGuard guard,
        INegotiationRepository negotiations,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        DealowareDbContext db,
        DoorwayLimits limits,
        DoorwayAccepts accepts,
        ILoggerFactory loggerFactory)
    {
        _moves = moves;
        _guard = guard;
        _negotiations = negotiations;
        _unitOfWork = unitOfWork;
        _eventLog = eventLog;
        _db = db;
        _limits = limits;
        _accepts = accepts;
        _logger = loggerFactory.CreateLogger(AssistantEndpoints.DoorwayLogCategory);
    }

    /// <summary>
    /// A clash on the composite primary key of <c>DoorwayFinalMoves</c> or <c>DoorwayStops</c>.
    /// PostgreSQL names the key, matched by <see cref="DatabaseErrors.IsUniqueViolationOfIndex"/>.
    /// SQLite gives a primary key's clash its own code (SQLITE_CONSTRAINT_PRIMARYKEY, 1555, not the
    /// unique index's 2067) with the same message, whose table and columns are matched exactly.
    /// </summary>
    public static bool IsKeyClash(Exception exception, string primaryKeyName, string sqliteTableAndColumns)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (DatabaseErrors.IsUniqueViolationOfIndex(exception, primaryKeyName, sqliteTableAndColumns))
            return true;

        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 1555 } sqlite)
            {
                const string Lead = "UNIQUE constraint failed: ";
                var start = sqlite.Message.IndexOf(Lead, StringComparison.Ordinal);
                if (start < 0)
                    return false;
                var rest = sqlite.Message[(start + Lead.Length)..];
                var end = rest.IndexOf('\'');
                return string.Equals((end < 0 ? rest : rest[..end]).TrimEnd('.', ' '), sqliteTableAndColumns, StringComparison.Ordinal);
            }
        }

        return false;
    }

    /// <summary>The move's fixed text, one per tool and outcome, never data (3.2).</summary>
    public static string ResponseTextOf(string toolName, string outcome)
        => outcome == DoorwayAccepts.Waits && toolName == DoorwayTools.AcceptOffer
            ? DoorwayAccepts.WaitsText
            : outcome == Done
                ? ResponseTextOf(toolName)
                : throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Not an outcome of the move.");

    /// <summary>The fixed text of a move that took effect (<c>done</c>; 3.2).</summary>
    public static string ResponseTextOf(string toolName) => toolName switch
    {
        DoorwayTools.CreateOffer => "Offer placed.",
        DoorwayTools.CounterOffer => "Countered.",
        DoorwayTools.AcceptOffer => DoorwayAccepts.AcceptedText,
        DoorwayTools.DeclineOffer => "Declined.",
        DoorwayTools.WithdrawOffer => "Withdrawn.",
        DoorwayTools.CloseNegotiation => "Closed.",
        _ => throw new ArgumentOutOfRangeException(nameof(toolName), toolName, "Not a doorway move.")
    };

    /// <summary>The outcome of a move that took effect (3.2).</summary>
    public const string Done = "done";

    /// <summary>Runs the move <paramref name="tool"/> for <paramref name="caller"/>.</summary>
    public async Task<ToolResponse> RunAsync(
        AgentTool tool,
        DoorwayCaller caller,
        DoorwayParameters parameters,
        IDoorwayRequestKey? requestKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await RunMoveAsync(tool, caller, parameters, requestKey, cancellationToken);
            return response.Refusal is { InRefusalShape: true } refusal && await NegotiationOfOfferAsync(caller, parameters, cancellationToken) is { } negotiationId
                ? ToolResponse.Refused(tool.Name, refusal with { NegotiationId = negotiationId })
                : response;
        }
        catch (Exception exception)
        {
            // 2.2, step 6; 4.5: the exception's type only, never its message; the gateway answers
            // its fixed text, 500.
            _logger.LogWarning("Doorway fault: {ExceptionType}", exception.GetType().FullName);
            throw;
        }
    }

    /// <summary>
    /// T67: the negotiation of the offer a refused move named, when the caller is a party to it, so
    /// that an assistant refused can read it; null for a move that names its negotiation itself.
    /// </summary>
    private async Task<Guid?> NegotiationOfOfferAsync(DoorwayCaller caller, DoorwayParameters parameters, CancellationToken cancellationToken)
    {
        Guid? named = parameters switch
        {
            OfferTarget p => p.OfferId,
            CounterParameters p => p.OfferId,
            _ => null
        };
        return named is not { } offerId
            ? null
            : await _db.Offers.AsNoTracking()
                .Where(o => o.Id == offerId
                            && _db.Negotiations.Any(n => n.Id == o.NegotiationId && n.DeletedAt == null
                                                         && (n.PartyAParticipantId == caller.Sub || n.PartyBParticipantId == caller.Sub)))
                .Select(o => (Guid?)o.NegotiationId)
                .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<ToolResponse> RunMoveAsync(
        AgentTool tool,
        DoorwayCaller caller,
        DoorwayParameters parameters,
        IDoorwayRequestKey? requestKey,
        CancellationToken cancellationToken)
    {
        var key = DoorwayRequestKey.Of(requestKey);
        var state = new DoorwayMoveState();
        DoorwayLimits.DailyStop? dailyStop = null;

        // T22f (2.6): the accept's first read and its decision inside the transaction. A refusal
        // answers there; a wait answers the wait path's marker, and the wait path runs after the
        // accept's transaction rolled back (or before any, from the first read).
        AcceptVerdict? waitVerdict = null;
        MoveResult? Decided(MovePoint point, AcceptVerdict verdict)
        {
            state.NegotiationId = point.Negotiation.Id;
            state.Side = DoorwayGuard.SideOf(point.Negotiation, point.CallerSub);
            if (verdict.Refusal is { } refusal)
            {
                state.Refusal = refusal;
                return MoveResult.Refused(refusal.Status, refusal);
            }

            if (!verdict.Waits)
                return null;
            waitVerdict = verdict;
            return MoveResult.Refused(StatusCodes.Status409Conflict, WaitPath);
        }

        var origin = MoveOrigin.Doorway(key, caller.BotId, answer => Answer(tool, answer)) with
        {
            AcceptFirstRead = async (point, ct)
                => Decided(point, await _accepts.DecideAsync(point.Negotiation, point.Offer!, point.CallerSub, ct)),
            AcceptDecision = async (point, ct)
                => Decided(point, await _accepts.DecideAsync(point.Negotiation, point.Offer!, point.CallerSub, ct)),
            // T22e2 (2.7): the side's daily counter, after T16's replay (a repeat answered from its
            // receipt is not counted there) and before the route's own checks.
            AfterReplay = async (point, ct) =>
            {
                if (await _limits.TakeDailyAsync(point.Negotiation, caller.Sub, ct) is not { } limited)
                    return null;
                dailyStop = limited.Stop;
                return MoveResult.Refused(limited.Refusal.Status, limited.Refusal);
            },
            Guard = async (point, ct) => await _guard.JudgeAsync(point, state, ct) is { } refusal
                ? MoveResult.Refused(refusal.Status, refusal)
                : null,
            FinalMoveWrite = (point, _) =>
            {
                if (state.FinalMoveUnder is not null)
                {
                    _db.DoorwayFinalMoves.Add(DoorwayFinalMove.Record(
                        state.NegotiationId,
                        state.Side,
                        point.Move == DealMove.Decline ? DoorwayFinalMove.Decline : DoorwayFinalMove.Close,
                        point.Move == DealMove.Decline ? point.Offer?.Id : null,
                        caller.BotId,
                        DateTimeOffset.UtcNow));
                }

                return Task.FromResult<MoveResult?>(null);
            }
        };

        MoveResult result;
        try
        {
            result = parameters switch
            {
                PlaceParameters p when tool.Name == DoorwayTools.CreateOffer
                    => await _moves.PlaceAsync(origin, caller.Sub, p.NegotiationId, p.Amount, p.Currency, p.Terms, cancellationToken),
                CounterParameters p when tool.Name == DoorwayTools.CounterOffer
                    => await _moves.CounterAsync(origin, caller.Sub, p.OfferId, p.Amount, p.Currency, p.Terms, cancellationToken),
                OfferTarget p when tool.Name == DoorwayTools.AcceptOffer
                    => await AcceptAsync(tool, origin, caller, p.OfferId, key, state, () => waitVerdict, cancellationToken),
                OfferTarget p when tool.Name == DoorwayTools.DeclineOffer
                    => await _moves.DeclineAsync(origin, caller.Sub, p.OfferId, cancellationToken),
                OfferTarget p when tool.Name == DoorwayTools.WithdrawOffer
                    => await _moves.WithdrawAsync(origin, caller.Sub, p.OfferId, cancellationToken),
                NegotiationTarget p when tool.Name == DoorwayTools.CloseNegotiation
                    => await _moves.CloseAsync(origin, caller.Sub, p.NegotiationId, cancellationToken),
                _ => throw new InvalidOperationException("The call's parameters are not the move's.")
            };
        }
        catch (Exception exception) when (state.FinalMoveUnder is { } stop
                                          && IsKeyClash(exception, PrimaryKeyOfFinalMoves, FinalMovesKeyColumns))
        {
            // 2.5, 2.12: another final move of the side committed first; the key is the last word.
            if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } twin)
                return FromStored(tool, twin);
            return ToolResponse.Refused(tool.Name, DoorwayRefusals.Stopped(stop, finalMoveUsed: true));
        }
        catch (Exception exception) when (DealIdempotency.IsReceiptRace(exception)
                                          || exception is DbUpdateConcurrencyException
                                          || DatabaseErrors.IsTransactionCollision(exception))
        {
            // As T16's RunAsync maps them for a public move (2.2, step 6).
            if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } twin)
                return FromStored(tool, twin);
            if (DealIdempotency.IsReceiptRace(exception))
                return ToolResponse.Refused(tool.Name, ToolRefusal.MoveRefused(StatusCodes.Status409Conflict, DealIdempotency.InProgress));
            if (DatabaseErrors.IsTransactionCollision(exception))
                return ToolResponse.Refused(tool.Name, Collision);
            // A write that lost to another (the negotiation or the offer changed meanwhile): the
            // public route's answer, EngineWriteConflictMiddleware's 409 and its text (T22-23: a
            // place that meets a Closed negotiation after a close).
            if (exception is DbUpdateConcurrencyException)
                return ToolResponse.Refused(tool.Name, ToolRefusal.MoveRefused(StatusCodes.Status409Conflict, EngineWriteConflictMiddleware.Message));
            throw;
        }

        // T16's replay at the move's start: the stored answer, or a refusal of the key.
        if (result.Stored is not null)
        {
            var stored = key is null ? null : await key.ReplayStoredAsync(cancellationToken);
            return FromStored(tool, stored ?? throw new InvalidOperationException("A replayed move has a stored answer."));
        }

        if (result.TookEffect)
            return Moved(tool, result.Answer as DoorwayMoveReceipt ?? throw new InvalidOperationException("A doorway move answers its receipt."));

        var refused = RefusalOf(result);

        // 2.2, step 6: a refused keyed move answers its committed twin, and records nothing.
        if (key is not null && await key.ReplayStoredAsync(cancellationToken) is { } committed)
            return FromStored(tool, committed);

        if (state.StopToRecord is { } toRecord && ReferenceEquals(refused, state.Refusal))
            await RecordStopAsync(state.NegotiationId, state.Side, caller.Sub, toRecord, cancellationToken);

        // T22e2 (2.7, 2.10): the daily limit's stop is told once a day, as the refusal's record,
        // only when no committed twin answered for the move.
        if (dailyStop is { } daily)
            await _limits.TellDailyAsync(daily, cancellationToken);

        return ToolResponse.Refused(tool.Name, refused);
    }

    /// <summary>
    /// T22f (2.6): the doorway accept. T13's accept through <see cref="DealMoves.AcceptAsync"/>,
    /// with the first read and the decision hook; when either chose the wait, the wait path, after
    /// the verified-email rule and T61's open hold for a new wait (2.6: no owner is asked to approve
    /// what the engine would refuse). A waiting row already there needs no new check: it is answered.
    /// </summary>
    private async Task<MoveResult> AcceptAsync(
        AgentTool tool,
        MoveOrigin origin,
        DoorwayCaller caller,
        Guid offerId,
        DealKey? key,
        DoorwayMoveState state,
        Func<AcceptVerdict?> waitVerdict,
        CancellationToken cancellationToken)
    {
        var result = await _moves.AcceptAsync(origin, caller.Sub, offerId, cancellationToken);
        if (!ReferenceEquals(result.Answer, WaitPath))
            return result;

        var verdict = waitVerdict() ?? throw new InvalidOperationException("The wait path follows a decision to wait.");
        var offer = await _db.Offers.AsNoTracking()
            .Where(o => o.Id == offerId)
            .Select(o => new
            {
                o.NegotiationId,
                o.FromParticipantId,
                ArtifactId = _db.Negotiations.Where(n => n.Id == o.NegotiationId).Select(n => n.ArtifactId).First()
            })
            .SingleAsync(cancellationToken);
        if (verdict.WaitingId is null)
        {
            if (await _moves.VerifiedEmailRefusalAsync(caller.Sub, offer.FromParticipantId, cancellationToken) is { } unverified)
                return unverified;
            if (await _moves.OnHoldRefusalAsync(offer.ArtifactId, cancellationToken) is { } onHold)
                return onHold;
        }

        return await _accepts.WaitAsync(tool, key, caller, offerId, offer.NegotiationId, verdict, state, cancellationToken);
    }

    /// <summary>The refusal a move answered: the guard's, or its route's (<c>MOVE_REFUSED</c>), or 404.</summary>
    private static ToolRefusal RefusalOf(MoveResult result)
    {
        if (result.Answer is ToolRefusal byRule)
            return byRule;
        if (result.StatusCode == StatusCodes.Status404NotFound && result.Error is null)
            return ToolRefusal.NotFound;
        if (result.Error is { } error)
            return ToolRefusal.MoveRefused(result.StatusCode, error);
        if (result.Errors is { } errors)
            return ToolRefusal.MoveRefused(result.StatusCode, string.Join(" ", errors));
        throw new InvalidOperationException("A refused move names its refusal.");
    }

    /// <summary>
    /// The answer builder (2.2): the doorway's fields from the route's answer, each checked against
    /// the tool's declarations before the commit (step 5), so a move never commits with an answer
    /// the gateway would refuse. 200, no address.
    /// </summary>
    private static MoveAnswer Answer(AgentTool tool, MoveAnswer routeAnswer)
    {
        var fields = routeAnswer.Answer switch
        {
            OfferResponse offer => new List<AgentContextField>
            {
                AgentContextField.Create("offerId", FieldClass.DoorwayFacts, offer.Id),
                AgentContextField.Create("negotiationId", FieldClass.OfferNegotiationId, offer.NegotiationId),
                AgentContextField.Create("amount", FieldClass.OfferAmount, offer.Amount),
                AgentContextField.Create("currency", FieldClass.OfferCurrency, offer.Currency),
                AgentContextField.Create("terms", FieldClass.OfferTerms, offer.Terms),
                AgentContextField.Create("status", FieldClass.OfferStatus, offer.Status)
            },
            NegotiationResponse negotiation => new List<AgentContextField>
            {
                AgentContextField.Create("negotiationId", FieldClass.OfferNegotiationId, negotiation.Id),
                AgentContextField.Create("status", FieldClass.NegotiationStatus, negotiation.Status)
            },
            _ => throw new InvalidOperationException("A doorway move answers an offer or a negotiation.")
        };

        // T22f (3.2): an accept that took effect also answers the negotiation's status, Agreed.
        if (routeAnswer.Point.Move == DealMove.Accept)
            fields.Add(AgentContextField.Create("negotiationStatus", FieldClass.NegotiationStatus, nameof(NegotiationStatus.Agreed)));

        foreach (var field in fields)
        {
            if (!tool.DeclaresAccess(field.FieldClass, FieldAction.Read))
                throw new InvalidOperationException("A doorway move's answer holds a class its tool does not declare.");
        }

        var receipt = new DoorwayMoveReceipt
        {
            Outcome = Done,
            Fields = fields.Select(f => new DoorwayStoredField { Name = f.Name, FieldClass = f.FieldClass.Name, Value = f.Value }).ToList()
        };
        return routeAnswer with { StatusCode = StatusCodes.Status200OK, Answer = receipt, Location = null };
    }

    private static ToolResponse Moved(AgentTool tool, DoorwayMoveReceipt receipt)
        => Moved(tool, receipt, outcome => (outcome, ResponseTextOf(tool.Name, outcome)));

    /// <summary>The answer a receipt holds; <paramref name="said"/> gives the outcome and the fixed text of the stored outcome.</summary>
    internal static ToolResponse Moved(AgentTool tool, DoorwayMoveReceipt receipt, Func<string, (string Outcome, string Text)> said)
    {
        var (outcome, text) = said(receipt.Outcome);
        return ToolResponse.Moved(
            tool.Name, outcome, text, receipt.Fields.Select(f => AgentContextField.Create(f.Name, ClassOf(f.FieldClass), f.Value)));
    }

    /// <summary>
    /// T16's answer of a repeated key, at the doorway: the twin's stored field list rebuilt (it goes
    /// through the gateway's declaration check and scrub again); 404 with no body; or the key's
    /// refusal, <c>MOVE_REFUSED</c> with T16's text.
    /// </summary>
    private static ToolResponse FromStored(AgentTool tool, DoorwayStoredAnswer stored)
        => FromStored(tool, stored, outcome => (outcome, ResponseTextOf(tool.Name, outcome)));

    /// <summary>As above, with the outcome and the text <paramref name="said"/> gives of the stored outcome.</summary>
    internal static ToolResponse FromStored(AgentTool tool, DoorwayStoredAnswer stored, Func<string, (string Outcome, string Text)> said)
    {
        if (stored.IsStored)
        {
            using var document = JsonDocument.Parse(stored.Body!);
            var root = document.RootElement;
            var receipt = new DoorwayMoveReceipt
            {
                Outcome = root.GetProperty("outcome").GetString()!,
                Fields = root.GetProperty("fields").EnumerateArray()
                    .Select(f => new DoorwayStoredField
                    {
                        Name = f.GetProperty("name").GetString()!,
                        FieldClass = f.GetProperty("fieldClass").GetString()!,
                        Value = ValueOf(f.GetProperty("value"))
                    })
                    .ToList()
            };
            return Moved(tool, receipt, said);
        }

        if (stored.Status == StatusCodes.Status404NotFound)
            return ToolResponse.Refused(tool.Name, ToolRefusal.NotFound);

        return ToolResponse.Refused(tool.Name, ToolRefusal.MoveRefused(stored.Status, stored.Error ?? DealIdempotency.KeyReused));
    }

    private static FieldClass ClassOf(string name)
        => Classes.TryGetValue(name, out var fieldClass)
            ? fieldClass
            : throw new InvalidOperationException("A stored field names no class.");

    private static object? ValueOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => throw new InvalidOperationException("A stored field holds one value.")
    };

    /// <summary>
    /// The refusal's record (2.5, 2.8, 2.12): after the move's transaction rolled back, a
    /// transaction of its own takes the negotiation's row whatever its status, adds the stop row
    /// when none is there, and stages <c>doorway-stopped</c> when no event has its dedupe key. The
    /// unique indexes are the last word: a lost race on them is caught and ignored.
    /// </summary>
    private async Task RecordStopAsync(Guid negotiationId, string side, string sub, string reason, CancellationToken cancellationToken)
    {
        var stopSide = reason == DoorwayStop.Repeat ? DoorwaySide.Both : side;
        var dedupeKey = reason == DoorwayStop.Repeat
            ? EngineEvent.RepeatKey(negotiationId)
            : EngineEvent.RoundLimitKey(negotiationId, side);
        var actor = reason == DoorwayStop.Repeat ? EngineEvent.ActorEngine : sub;
        try
        {
            await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await _negotiations.HoldAnyStatusAsync(negotiationId, ct) != 1)
                        return false;

                    var now = DateTimeOffset.UtcNow;
                    if (!await _db.DoorwayStops.AsNoTracking().AnyAsync(s => s.NegotiationId == negotiationId && s.Side == stopSide, ct))
                        _db.DoorwayStops.Add(DoorwayStop.Record(negotiationId, stopSide, reason, now));
                    if (!await _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, ct))
                    {
                        _eventLog.Stage(EngineEvent.Record(
                            EngineEvent.DoorwayStopped, now, actor, negotiationId: negotiationId,
                            reason: reason == DoorwayStop.Repeat ? EngineEvent.ReasonRepeat : EngineEvent.ReasonRoundLimit,
                            dedupeKey: dedupeKey));
                    }

                    return true;
                },
                cancellationToken);
        }
        catch (Exception exception) when (IsKeyClash(exception, PrimaryKeyOfStops, StopsKeyColumns)
                                          || DatabaseErrors.IsUniqueViolationOfIndex(exception, EngineEvent.DedupeIndexName, EngineEvent.DedupeSqliteColumns))
        {
            // Another record of the same stop committed first: it is recorded once, told once.
        }
    }
}

using Dealoware.Api.Moves;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22e1 (task document 3.4): the doorway's own refusals by its rules: each reason with its fixed
/// text, which holds no value of the call and does not say which bound a move met (2.3, wall 5).
/// </summary>
public static class DoorwayRefusals
{
    public const string NoCopyReason = "noCopy";
    public const string EndTimeReason = "endTime";

    /// <summary>T63e (task document 2.8, 2.14): a place or counter while the copy has a parameter not set.</summary>
    public const string NotSetReason = "notSet";

    public const string UnitReason = "unit";
    public const string GuardrailsReason = "guardrails";
    public const string LimitsInTermsReason = "limitsInTerms";
    public const string RoundsReason = "rounds";
    public const string PlatformLimitReason = "platformLimit";
    public const string RepeatStopReason = "repeatStop";

    public const string NoCopyText = "Your side has no strategy in this negotiation, so your assistant cannot change anything here.";
    public const string EndTimeText = "Your strategy's end time has passed, so your assistant can no longer act in this negotiation.";

    /// <summary>T63e (task document 2.8): the text of <see cref="NotSetReason"/>.</summary>
    public const string NotSetText =
        "Your owner has not yet set the prices or the end time of the strategy in this negotiation, so you cannot make offers here.";

    public const string UnitText = "This move is in another currency than your strategy's.";
    public const string OutsideText = "This amount is outside your strategy's limits.";
    public const string NeedsAmountText = "Your strategy sets a price, so this move must name an amount.";
    public const string LimitsInTermsText = "These terms name your strategy's lowest or highest price. Leave them out of the terms.";
    public const string RoundsText = "Your strategy's limit on rounds is reached in this negotiation.";

    public const string PlatformLimitOneLeftText =
        "The platform's limit on assistant rounds is reached in this negotiation. Your assistant may still make one last move here: accept, decline or close.";

    public const string PlatformLimitMadeText =
        "The platform's limit on assistant rounds is reached in this negotiation, and your assistant has made its last move here.";

    public const string RepeatOneLeftText =
        "The same two amounts keep repeating in this negotiation. Your assistant may still make one last move here: accept, decline or close.";

    public const string RepeatMadeText =
        "The same two amounts keep repeating in this negotiation, and your assistant has made its last move here.";

    public static ToolRefusal NoCopy { get; } = ToolRefusal.ByRule(NoCopyReason, NoCopyText);
    public static ToolRefusal EndTime { get; } = ToolRefusal.ByRule(EndTimeReason, EndTimeText);
    public static ToolRefusal NotSet { get; } = ToolRefusal.ByRule(NotSetReason, NotSetText);
    public static ToolRefusal Unit { get; } = ToolRefusal.ByRule(UnitReason, UnitText);
    public static ToolRefusal Outside { get; } = ToolRefusal.ByRule(GuardrailsReason, OutsideText);
    public static ToolRefusal NeedsAmount { get; } = ToolRefusal.ByRule(GuardrailsReason, NeedsAmountText);
    public static ToolRefusal LimitsInTerms { get; } = ToolRefusal.ByRule(LimitsInTermsReason, LimitsInTermsText);
    public static ToolRefusal Rounds { get; } = ToolRefusal.ByRule(RoundsReason, RoundsText);

    /// <summary>The refusal of a stopped side (rule 7 or 8): one last move left, or made.</summary>
    public static ToolRefusal Stopped(string stopReason, bool finalMoveUsed) => stopReason switch
    {
        DoorwayStop.RoundLimit => ToolRefusal.ByRule(PlatformLimitReason, finalMoveUsed ? PlatformLimitMadeText : PlatformLimitOneLeftText),
        DoorwayStop.Repeat => ToolRefusal.ByRule(RepeatStopReason, finalMoveUsed ? RepeatMadeText : RepeatOneLeftText),
        _ => throw new ArgumentOutOfRangeException(nameof(stopReason), stopReason, "Not a stop.")
    };
}

/// <summary>
/// T22e1: what one doorway move's guard learnt, for the hooks after it and for the refusal's
/// record (task document 2.4, 2.5, 2.8, 2.12). One per call; never shared.
/// </summary>
public sealed class DoorwayMoveState
{
    /// <summary>The negotiation the move acts in, once the guard has run.</summary>
    public Guid NegotiationId { get; set; }

    /// <summary>The caller's side, <see cref="DoorwaySide.A"/> or <see cref="DoorwaySide.B"/>, once the guard has run.</summary>
    public string Side { get; set; } = string.Empty;

    /// <summary>The refusal the guard gave, if any.</summary>
    public ToolRefusal? Refusal { get; set; }

    /// <summary>
    /// The stop the refusal must record, in a transaction of its own after the move's rolled back
    /// (<see cref="DoorwayStop.RoundLimit"/> for the caller's side, <see cref="DoorwayStop.Repeat"/>
    /// for both); null when it records none.
    /// </summary>
    public string? StopToRecord { get; set; }

    /// <summary>
    /// The stop under which this decline or close is the side's one final move; null when it is
    /// not a final move. The final-move write adds its row.
    /// </summary>
    public string? FinalMoveUnder { get; set; }
}

/// <summary>
/// T22e1 (E5.4; task document 2.4, 2.5, 2.8): the guard. It runs inside each doorway move's
/// transaction, after the negotiation's row is held (for a close, the doorway's
/// <c>HoldAnyStatusAsync</c>; point L), and only reads: the copy that applies to the caller's side
/// (<see cref="IStrategyResolver.ForSideAsync"/>, never an original and never a <c>strategyId</c>
/// the call carries), the stop rows, the side's final-move row and the negotiation's offer moves
/// in the history. Every writer of those rows holds the same negotiation row first, so what it
/// reads cannot change before the move commits (2.12). Its rules, in order, each a 403 with its
/// reason:
/// <list type="number">
/// <item><c>noCopy</c>: no copy applies (point A) — every place, counter, decline, withdraw and close.</item>
/// <item><c>endTime</c>: the copy's end time has passed, by the host's clock (a listing copy's
/// duration counted from the negotiation's start).</item>
/// <item><c>unit</c>: a place or counter in another currency than the copy's.</item>
/// <item><c>guardrails</c>: an amount outside the copy's values; no amount when the copy sets a
/// price or a currency (question 12 (a)).</item>
/// <item><c>limitsInTerms</c>: terms that name the copy's lowest or highest price (question 13 (b)).</item>
/// <item><c>rounds</c>: the side's assistant rounds at least the copy's <c>maxRounds</c>.</item>
/// <item><c>platformLimit</c>: the side stopped by the platform's round limit, or its rounds at
/// least that limit (the first such refusal records the side's stop row).</item>
/// <item><c>repeatStop</c>: the negotiation's repeat stop, or a move that would make the repeat
/// (which records the stop row).</item>
/// </list>
/// A withdraw meets rules 1 and 2 only, and is never a final move (question 20 (a)). A decline and
/// a close meet rules 1 and 2, then the stop rows: under a stop, the side's one final move if it is
/// not used, else refused with the last-move text (question 6). A place or counter is never a
/// final move. The accept's rules are T22f's.
/// <para>
/// T63e (T63 task document 2.8, 2.14): between rules 2 and 3, <c>notSet</c>: a place or counter
/// while the copy has a parameter not set (<see cref="AttachedStrategy.NotSetInForce"/>: its
/// prices or its end time, each bit counted only while its value is null), so the order is
/// <c>noCopy</c>, <c>endTime</c>, <c>notSet</c>, <c>unit</c> and on. A decline, a withdraw and a
/// close are not refused for it (point V); a move by hand never meets the guard.
/// </para>
/// </summary>
public sealed class DoorwayGuard
{
    /// <summary>The repeat stop's N (question 5 (a)): three moves of each side.</summary>
    public const int RepeatEach = 3;

    private readonly IStrategyResolver _strategies;
    private readonly DealowareDbContext _db;
    private readonly AssistantSettings _settings;
    private readonly TimeProvider _clock;

    public DoorwayGuard(IStrategyResolver strategies, DealowareDbContext db, AssistantSettings settings, TimeProvider clock)
    {
        _strategies = strategies;
        _db = db;
        _settings = settings;
        _clock = clock;
    }

    /// <summary>The refusal of the move at <paramref name="point"/>, or null when it may go on.</summary>
    public async Task<ToolRefusal?> JudgeAsync(MovePoint point, DoorwayMoveState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(state);
        var refusal = await RulesAsync(point, state, cancellationToken);
        state.Refusal = refusal;
        return refusal;
    }

    private async Task<ToolRefusal?> RulesAsync(MovePoint point, DoorwayMoveState state, CancellationToken cancellationToken)
    {
        var negotiation = point.Negotiation;
        var sub = point.CallerSub;
        state.NegotiationId = negotiation.Id;
        state.Side = SideOf(negotiation, sub);

        // Rule 1 (point A): with no copy, every change is refused.
        var applied = await _strategies.ForSideAsync(negotiation.Id, sub, cancellationToken);
        if (applied is null)
            return DoorwayRefusals.NoCopy;

        // Rule 2: the end time, by the host's clock (StrategyGuardrails), for every move.
        var copy = applied.Copy;
        var guardrails = copy.Guardrails;
        var end = guardrails.LatestEndAt
                  ?? (copy.EndsAfterMinutes is { } minutes ? StrategyRules.EndOf(negotiation.CreatedAt, minutes) : null);
        if (end is { } endsAt && _clock.GetUtcNow() >= endsAt)
            return DoorwayRefusals.EndTime;

        // A withdraw meets rules 1 and 2 only: a stop never refuses it (question 20 (a)).
        if (point.Move == DealMove.Withdraw)
            return null;

        var stops = await _db.DoorwayStops.AsNoTracking()
            .Where(s => s.NegotiationId == negotiation.Id && (s.Side == state.Side || s.Side == DoorwaySide.Both))
            .Select(s => s.Side)
            .ToListAsync(cancellationToken);
        var roundStop = stops.Contains(state.Side);
        var repeatStop = stops.Contains(DoorwaySide.Both);
        var finalMoveUsed = (roundStop || repeatStop)
                            && await _db.DoorwayFinalMoves.AsNoTracking()
                                .AnyAsync(m => m.NegotiationId == negotiation.Id && m.Side == state.Side, cancellationToken);

        if (point.Move is DealMove.Decline or DealMove.Close)
        {
            // Rules 7 and 8, through the stop rows only: the side's one final move, or refused
            // once it is used (question 6). The side's own round-limit stop is named first.
            if (!roundStop && !repeatStop)
                return null;
            var stop = roundStop ? DoorwayStop.RoundLimit : DoorwayStop.Repeat;
            if (finalMoveUsed)
                return DoorwayRefusals.Stopped(stop, finalMoveUsed: true);
            state.FinalMoveUnder = stop;
            return null;
        }

        if (point.Move is not (DealMove.Place or DealMove.Counter))
            throw new InvalidOperationException("The guard judges a place, a counter, a decline, a withdraw or a close.");

        var offer = point.NewOffer ?? throw new InvalidOperationException("A place or a counter names its offer.");

        // T63e (task document 2.8): prices first. While the copy has a parameter not set, its
        // assistant makes no offer and no counter, between the end time and the unit.
        if (copy.NotSetInForce != 0)
            return DoorwayRefusals.NotSet;

        // Rule 3: another unit. Only a move that names a currency is compared.
        if (guardrails.Currency is { } unit && offer.Currency is { } currency
            && !string.Equals(unit, currency, StringComparison.OrdinalIgnoreCase))
            return DoorwayRefusals.Unit;

        // Rule 4: outside the values; and no amount while the copy sets a price or a currency.
        if (offer.Amount is { } amount)
        {
            if ((guardrails.LowestValue is { } lowest && amount < lowest)
                || (guardrails.HighestValue is { } highest && amount > highest))
                return DoorwayRefusals.Outside;
        }
        else if (guardrails.LowestValue is not null || guardrails.HighestValue is not null || guardrails.Currency is not null)
        {
            return DoorwayRefusals.NeedsAmount;
        }

        // Rule 5 (question 13 (b)): terms that name the lowest or highest price as a number.
        if (LimitsInTerms.Names(offer.Terms, guardrails.LowestValue, guardrails.HighestValue))
            return DoorwayRefusals.LimitsInTerms;

        // The side's assistant rounds, counted from the history (2.5, 2.12). No lock: every writer
        // of the history holds the negotiation's row first.
        var rounds = await RoundsAsync(negotiation.Id, sub, cancellationToken);

        // Rule 6: the strategy's own limit on rounds; it tells no one but the caller.
        if (guardrails.MaxRounds is { } maxRounds && rounds >= maxRounds)
            return DoorwayRefusals.Rounds;

        // Rule 7: the platform's round limit, per side. Its first refusal records the stop row.
        if (roundStop)
            return DoorwayRefusals.Stopped(DoorwayStop.RoundLimit, finalMoveUsed);
        var limits = await _settings.LimitsAsync(cancellationToken);
        if (rounds >= limits.RoundLimit)
        {
            state.StopToRecord = DoorwayStop.RoundLimit;
            // The side's one final move may already be used under the repeat stop (2.5, rule 8:
            // one per side, whichever stop gave it).
            return DoorwayRefusals.Stopped(DoorwayStop.RoundLimit, finalMoveUsed);
        }

        // Rule 8: the repeat stop, for either side's assistant. The last offer moves of the
        // negotiation, by hand and through the doorway, of both sides (2.8, 2.12).
        if (repeatStop)
            return DoorwayRefusals.Stopped(DoorwayStop.Repeat, finalMoveUsed);
        var moves = await LastOfferMovesAsync(negotiation.Id, 2 * RepeatEach - 1, cancellationToken);
        if (WouldRepeat(moves, sub, offer.Amount, offer.Currency))
        {
            state.StopToRecord = DoorwayStop.Repeat;
            return DoorwayRefusals.Stopped(DoorwayStop.Repeat, finalMoveUsed: false);
        }

        return null;
    }

    /// <summary>The side of <paramref name="sub"/> in the negotiation: party A's or party B's.</summary>
    public static string SideOf(Negotiation negotiation, string sub)
        => string.Equals(negotiation.PartyAParticipantId, sub, StringComparison.Ordinal) ? DoorwaySide.A : DoorwaySide.B;

    /// <summary>One offer move of the history: a <c>placed</c> or <c>countered</c> row.</summary>
    public sealed record OfferMove(string Actor, decimal? Amount, string? Currency, DateTimeOffset CreatedAt, Guid? DoorwayBotId);

    /// <summary>
    /// The decimals an offer's amount is stored with: the offer's and the history's
    /// <c>Amount</c> columns are <c>decimal(18,2)</c>, which PostgreSQL rounds half away from zero.
    /// </summary>
    public const int AmountDecimals = 2;

    /// <summary>An offer's amount as it is stored, so the repeat compares alike on both databases.</summary>
    public static decimal? AsStored(decimal? amount)
        => amount is { } value ? decimal.Round(value, AmountDecimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>The side's assistant rounds in the negotiation: its places and counters through the doorway (2.5), counted in SQL.</summary>
    public Task<int> RoundsAsync(Guid negotiationId, string sub, CancellationToken cancellationToken)
        => _db.OfferHistory.AsNoTracking()
            .CountAsync(h => h.NegotiationId == negotiationId
                             && (h.Action == OfferHistoryEntry.Placed || h.Action == OfferHistoryEntry.Countered)
                             && h.Actor == sub
                             && h.DoorwayBotId != null,
                cancellationToken);

    /// <summary>The negotiation's last <paramref name="count"/> offer moves, newest first, read in SQL (2.8: no more than the repeat needs).</summary>
    public async Task<List<OfferMove>> LastOfferMovesAsync(Guid negotiationId, int count, CancellationToken cancellationToken)
        => await _db.OfferHistory.AsNoTracking()
            .Where(h => h.NegotiationId == negotiationId
                        && (h.Action == OfferHistoryEntry.Placed || h.Action == OfferHistoryEntry.Countered))
            .OrderByDescending(h => h.CreatedAt)
            .ThenByDescending(h => h.Id)
            .Take(count)
            .Select(h => new OfferMove(h.Actor, h.Amount, h.Currency, h.CreatedAt, h.DoorwayBotId))
            .ToListAsync(cancellationToken);

    /// <summary>
    /// The repeat (2.8; question 5 (a)): the last 2N offer moves, counting this one, alternate
    /// between the two sides, every move of one side naming the same amount in the same currency
    /// and every move of the other side one other amount in that currency. A move with no amount
    /// breaks the run, and so does another currency. Every amount, the new move's and the stored
    /// ones, is compared as stored (<see cref="AsStored"/>): on SQLite a stored amount keeps its
    /// sent decimals, on PostgreSQL it is rounded to two.
    /// </summary>
    public static bool WouldRepeat(IReadOnlyList<OfferMove> newestFirst, string sub, decimal? amount, string? currency)
    {
        amount = AsStored(amount);
        if (amount is null || currency is null)
            return false;

        var run = new List<(string Actor, decimal? Amount, string? Currency)> { (sub, amount, currency) };
        run.AddRange(newestFirst.Take(2 * RepeatEach - 1).Select(m => (m.Actor, AsStored(m.Amount), m.Currency)));
        if (run.Count < 2 * RepeatEach)
            return false;

        var other = run[1].Actor;
        if (string.Equals(other, sub, StringComparison.Ordinal))
            return false;
        var otherAmount = run[1].Amount;
        if (otherAmount is null || otherAmount == amount)
            return false;

        for (var i = 0; i < run.Count; i++)
        {
            var (actor, a, c) = run[i];
            var ours = i % 2 == 0;
            if (!string.Equals(actor, ours ? sub : other, StringComparison.Ordinal))
                return false;
            if (a != (ours ? amount : otherAmount))
                return false;
            if (!string.Equals(c, currency, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}

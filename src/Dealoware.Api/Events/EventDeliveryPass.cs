using System.Diagnostics;
using Dealoware.Domain.Events;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dealoware.Api.Events;

/// <summary>What one pass did.</summary>
public sealed record DeliveryPassResult(bool Held, int Expanded, int GaveUp, int Sent, int Delivered, int Dropped, bool LeaseLost)
{
    public static readonly DeliveryPassResult NotHeld = new(false, 0, 0, 0, 0, 0, false);
}

/// <summary>
/// Test-only steps, put in by a test host through dependency injection, never read from
/// configuration: a step run before each event's expansion (review D2: another copy takes the
/// lease between the batch read and the event's transaction); and time added to a send's
/// measured time, so a test can make a send count as slow without waiting (re-check S1).
/// </summary>
public sealed record EventDeliveryPassTestHooks(
    Func<EngineEvent, Task>? BeforeExpandOne = null,
    Func<EventDelivery, TimeSpan>? ExtraSendTime = null);

/// <summary>
/// T17 (E7.2, S3, task document 2.4 to 2.6): one delivery pass. Only the copy that holds the
/// lease goes on. It expands new events into deliveries, gives up what is too old, then sends
/// due deliveries, one at a time, in rounds across destinations, for at most
/// <see cref="SendBudget"/>. Every write renews the lease in its own transaction first; a pass
/// that fails to renew stops at once and writes nothing more.
/// <para>
/// Times: the service runs a pass at the database's clock (<c>now()</c> on PostgreSQL), read
/// once at its start and moved on by the time spent; the 24-hour line, the retry and pause
/// times and the record times all come from it (review B5). Tests give their own time.
/// </para>
/// <para>
/// Logs name the delivery, the callback ID and the host, never the full address; the give-up
/// line names no host either (T25f).
/// </para>
/// <para>
/// T25f, the delivery prerequisites before the Platform is switched on (T17 5.4): a copy with the
/// Platform's address off stands aside while a copy with it set was seen in the last 10 minutes
/// (<see cref="DeliveryLease"/>), hands back a lease it holds, and says so in a Warning line when
/// it leaves something; the Platform's start time is read in each expansion's transaction; the
/// Platform has its own place, first in each round of sends and again within a round once other
/// destinations have had <see cref="PlatformReturnAfter"/> of send time, and new events are
/// expanded before each later place; each delivery given up writes one Warning line with its
/// destination kind.
/// </para>
/// </summary>
public sealed class EventDeliveryPass
{
    public static readonly TimeSpan SendBudget = TimeSpan.FromSeconds(60);

    /// <summary>How many destinations one round serves at most, one delivery each.</summary>
    public const int RoundDestinations = 200;

    /// <summary>
    /// Re-check S1: the most send time one pass spends on destinations with a strike in the last
    /// hour; past it, they wait for the next pass.
    /// </summary>
    public static readonly TimeSpan StruckBudget = TimeSpan.FromSeconds(20);

    /// <summary>
    /// T25f: once other destinations have spent this much send time since the Platform's last
    /// place, the Platform's place comes again before their next send. So a message for the
    /// Platform waits behind at most this much, and one send, of the others' time.
    /// </summary>
    public static readonly TimeSpan PlatformReturnAfter = TimeSpan.FromSeconds(2);

    /// <summary>
    /// T25f: one place of the Platform sends until it has spent this many times the send time the
    /// other destinations had since its last place, counted as at least
    /// <see cref="PlatformReturnAfter"/> (so at least 4 seconds). So a short burst for the
    /// Platform goes out whole before the others; with a backlog, the Platform leaves each other
    /// destination its one send in every round, and when enough of them wait, about a third of the
    /// send time, however fast or slow either side answers.
    /// </summary>
    public const int PlatformShare = 2;

    private const int ExpandBatch = 200;

    private readonly DealowareDbContext _db;
    private readonly IOutboundSender _sender;
    private readonly EventSigner _signer;
    private readonly EventDeliverySettings _settings;
    private readonly DeliveryLease _lease;
    private readonly ILogger<EventDeliveryPass> _logger;
    private readonly EventDeliveryPassTestHooks _hooks;

    public EventDeliveryPass(
        DealowareDbContext db,
        IOutboundSender sender,
        EventSigner signer,
        EventDeliverySettings settings,
        DeliveryLease lease,
        ILogger<EventDeliveryPass> logger,
        EventDeliveryPassTestHooks? hooks = null)
    {
        _db = db;
        _sender = sender;
        _signer = signer;
        _settings = settings;
        _lease = lease;
        _logger = logger;
        _hooks = hooks ?? new EventDeliveryPassTestHooks();
    }

    /// <summary>One pass at the database's clock (the service's pass).</summary>
    public async Task<DeliveryPassResult> RunAsync(CancellationToken cancellationToken)
        => await RunAsync(await DatabaseClock.NowAsync(_db, cancellationToken), cancellationToken);

    /// <summary>One pass at <paramref name="now"/>; record times move on from it with the real time spent.</summary>
    public async Task<DeliveryPassResult> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        DateTimeOffset Now() => now + clock.Elapsed;

        // Owner's decision 2 (review A1) and re-check point 4: a copy with the Platform's address
        // set marks, lease or not, that it runs; the first such mark sets the time from which
        // events go to the Platform.
        if (_settings.PlatformUrl is not null)
            await DeliveryLease.MarkPlatformCopyAsync(_db, cancellationToken);

        // T25f: a copy with the setting off does not take the lease while a copy with it on was
        // seen in the last 10 minutes (the lease's own condition): it stands aside.
        if (!await _lease.TryTakeAsync(_db, Now(), cancellationToken))
        {
            await StandAsideIfPlatformCopySeenAsync(Now(), cancellationToken);
            return DeliveryPassResult.NotHeld;
        }

        var result = await HeldPassAsync(Now, clock, cancellationToken);
        if (result.LeaseLost)
            await StandAsideIfPlatformCopySeenAsync(Now(), cancellationToken);
        return result;
    }

    private async Task<DeliveryPassResult> HeldPassAsync(Func<DateTimeOffset> now, Stopwatch clock, CancellationToken cancellationToken)
    {
        // Events passed over in this pass (claimed by another copy, or failing): not tried again
        // in the pass, also by the expansions before the Platform's later places (T25f).
        var passedOver = new List<long>();
        var (expanded, lost) = await ExpandAsync(now, passedOver, oneBatch: false, cancellationToken);
        if (lost)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var gaveUp = await GiveUpOldAsync(now(), cancellationToken);
        if (gaveUp < 0)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var send = await SendAsync(now, clock, passedOver, cancellationToken);
        return new DeliveryPassResult(true, expanded + send.Expanded, gaveUp, send.Sent, send.Delivered, send.Dropped, send.Lost);
    }

    /// <summary>
    /// T25f (T17 5.4): a copy with the Platform's address off that could not take or keep the
    /// lease while a copy with it set was seen in the last 10 minutes stands aside. It hands back
    /// a lease it still holds (<see cref="DeliveryLease.ReleaseAsync"/>), so the copy with the
    /// address set takes it at its next pass. When it leaves something to that copy (events not
    /// yet expanded, or deliveries waiting), it writes one Warning line with both numbers, never
    /// an address. Nothing is done when no such copy was seen (the lease is simply another copy's).
    /// </summary>
    private async Task StandAsideIfPlatformCopySeenAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_settings.PlatformUrl is not null || !await DeliveryLease.PlatformCopySeenAsync(_db, now, cancellationToken))
            return;
        await _lease.ReleaseAsync(_db, cancellationToken);
        var waiting = await _db.EngineEvents.CountAsync(e => e.ExpandedAt == null, cancellationToken);
        var pending = await _db.EventDeliveries
            .CountAsync(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null, cancellationToken);
        if (waiting == 0 && pending == 0)
            return;
        _logger.LogWarning(StandingAsideTemplate, waiting, pending);
    }

    /// <summary>T25f: the line a copy with the Platform's address off writes when it stands aside and leaves something.</summary>
    public const string StandingAsideMessageStart =
        "Event delivery: this copy has the Platform's address off and a copy with it set was seen in the last 10 minutes";

    private const string StandingAsideTemplate =
        StandingAsideMessageStart + "; this copy does not take the lease and leaves {Waiting} events not yet expanded and {Pending} deliveries waiting to that copy";

    // ---- Expansion (2.4) ----

    /// <summary>
    /// The events not yet expanded, lowest number first, read again for every batch (review B2):
    /// an event that commits late with a lower number than one already expanded is in the next
    /// batch, not passed over. An event whose expansion fails is logged and left for the next
    /// pass (review B4); once it is more than 24 hours old it is marked expanded with no delivery,
    /// so its group moves on (re-check point 3). One another copy claimed is passed over.
    /// <paramref name="passedOver"/> is the pass's, kept across calls. T25f: before each later
    /// place of the Platform, one batch at most (<paramref name="oneBatch"/>).
    /// </summary>
    private async Task<(int Expanded, bool Lost)> ExpandAsync(
        Func<DateTimeOffset> now, List<long> passedOver, bool oneBatch, CancellationToken cancellationToken)
    {
        var expanded = 0;
        while (true)
        {
            var batch = await _db.EngineEvents.AsNoTracking()
                .Where(e => e.ExpandedAt == null && !passedOver.Contains(e.Sequence))
                .OrderBy(e => e.Sequence)
                .Take(ExpandBatch)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return (expanded, false);

            foreach (var engineEvent in batch)
            {
                bool? outcome;
                try
                {
                    if (_hooks.BeforeExpandOne is { } before)
                        await before(engineEvent);
                    outcome = await ExpandOneAsync(engineEvent, now(), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    passedOver.Add(engineEvent.Sequence);
                    var at = now();
                    if (engineEvent.CreatedAt > at - EventDelivery.TryFor)
                    {
                        _logger.LogError(
                            "Event delivery: the expansion of event {EventId} failed: {FaultType}; it is tried again next pass",
                            engineEvent.Id, ex.GetType().Name);
                        continue;
                    }

                    if (await AbandonAsync(engineEvent, at, cancellationToken) is null)
                        return (expanded, true);
                    _logger.LogError(
                        "Event delivery: the expansion of event {EventId} failed: {FaultType}; the event is more than 24 hours old and is marked expanded with no delivery, so its group moves on",
                        engineEvent.Id, ex.GetType().Name);
                    continue;
                }

                if (outcome is null)
                    return (expanded, true);
                if (outcome.Value)
                    expanded++;
                else
                    passedOver.Add(engineEvent.Sequence);
            }

            if (oneBatch)
                return (expanded, false);
        }
    }

    /// <summary>
    /// Re-check point 3: an event whose expansion keeps failing past 24 hours, claimed as expanded
    /// with no delivery, under the lease. Null: the lease is lost.
    /// </summary>
    private async Task<bool?> AbandonAsync(EngineEvent engineEvent, DateTimeOffset now, CancellationToken cancellationToken)
    {
        _db.ChangeTracker.Clear();
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (!await _lease.TryTakeAsync(_db, now, cancellationToken))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return null;
        }

        var claimed = await _db.EngineEvents
            .Where(e => e.Sequence == engineEvent.Sequence && e.ExpandedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpandedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return claimed == 1;
    }

    /// <summary>
    /// One event, in one transaction: renew the lease, claim the event, write its deliveries. Null:
    /// the lease is lost. T25f (T17 5.4): both of the lease row's Platform times are read again in
    /// this transaction, never carried from the start of the pass. <c>PlatformSeenAt</c> is read
    /// by the renewal itself: a copy with the address off cannot renew while a copy with it set was
    /// seen in the last 10 minutes, so it never expands an event recorded at or after the switch
    /// without its Platform delivery. The start time is read after the renewal, by a copy with the
    /// address set, and decides this event's Platform delivery.
    /// </summary>
    private async Task<bool?> ExpandOneAsync(EngineEvent engineEvent, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await _lease.TryTakeAsync(_db, now, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return null;
            }

            DateTimeOffset? platformFrom = null;
            if (_settings.PlatformUrl is not null)
                platformFrom = await DeliveryLease.PlatformDeliveriesFromAsync(_db, cancellationToken);

            var claimed = await _db.EngineEvents
                .Where(e => e.Sequence == engineEvent.Sequence && e.ExpandedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpandedAt, now), cancellationToken);
            if (claimed != 1)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            var deliveries = await DeliveriesOfAsync(engineEvent, now, platformFrom, cancellationToken);
            foreach (var delivery in deliveries)
                _db.EventDeliveries.Add(delivery);

            // Each destination's row, written with its first delivery: the rounds go by these rows.
            var destinations = deliveries.Select(d => d.Destination).Distinct(StringComparer.Ordinal).ToList();
            if (destinations.Count != 0)
            {
                var known = await _db.DeliveryDestinations.AsNoTracking()
                    .Where(x => destinations.Contains(x.Destination))
                    .Select(x => x.Destination)
                    .ToListAsync(cancellationToken);
                foreach (var destination in destinations.Except(known, StringComparer.Ordinal))
                    _db.DeliveryDestinations.Add(DeliveryDestination.New(destination));
            }

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// One message per recipient, to the Platform (when set, and only for an event recorded at or
    /// after <paramref name="platformFrom"/>) and to each of the recipient's callback addresses
    /// that is proved and not removed now. A deleted or suspended recipient gets none, but for the
    /// two events a suspended one is still told (T24: <see cref="EngineEvent.IsToldWhileSuspended"/>).
    /// </summary>
    private async Task<List<EventDelivery>> DeliveriesOfAsync(
        EngineEvent engineEvent, DateTimeOffset now, DateTimeOffset? platformFrom, CancellationToken cancellationToken)
    {
        var parties = await PartiesOfAsync(engineEvent, cancellationToken);
        if (parties.Count == 0)
            return [];

        var subs = parties.Select(p => p.Recipient).ToList();
        // Review C3: a suspended recipient, like a deleted one, gets none; T24: but the event of the
        // suspension itself, and the operator's removal of their listing.
        var toldWhileSuspended = engineEvent.IsToldWhileSuspended;
        var live = await _db.Participants.AsNoTracking()
            .Where(p => subs.Contains(p.Sub) && p.DeletedAt == null && (p.IsActive || toldWhileSuspended))
            .Select(p => p.Sub)
            .ToListAsync(cancellationToken);
        var callbacks = await _db.CallbackAddresses.AsNoTracking()
            .Where(c => subs.Contains(c.OwnerSub) && c.Status == CallbackAddress.Proved && c.RemovedAt == null)
            .Select(c => new { c.Id, c.OwnerSub })
            .ToListAsync(cancellationToken);

        EventMessages.SignedDealText? deal = null;
        if (engineEvent.Type == EngineEvent.Deal && engineEvent.NegotiationId is { } negotiation)
        {
            deal = await _db.DealRecords.AsNoTracking()
                .Where(d => d.NegotiationId == negotiation)
                .Select(d => new EventMessages.SignedDealText(d.Body, d.Signature, d.KeyId))
                .FirstOrDefaultAsync(cancellationToken);
        }

        var feedback = engineEvent.Type == EngineEvent.DealFeedback && engineEvent.NegotiationId is { } agreed
            ? await FeedbackOfAsync(engineEvent, agreed, cancellationToken)
            : null;

        var toPlatform = _settings.PlatformUrl is not null
                         && platformFrom is { } from
                         && engineEvent.CreatedAt >= from;
        var deliveries = new List<EventDelivery>();
        foreach (var (recipient, otherParty) in parties)
        {
            if (!live.Contains(recipient, StringComparer.Ordinal))
                continue;
            var destinations = callbacks
                .Where(c => c.OwnerSub == recipient)
                .OrderBy(c => c.Id)
                .Select(c => (Guid?)c.Id)
                .ToList();
            if (toPlatform)
                destinations.Insert(0, null);
            if (destinations.Count == 0)
                continue;

            var messageId = Guid.NewGuid();
            var body = EventMessages.Build(messageId, engineEvent, recipient, otherParty, deal, feedback);
            var signature = _signer.Sign(body);
            foreach (var callbackId in destinations)
                deliveries.Add(EventDelivery.Create(messageId, engineEvent, recipient, callbackId, body, signature, _signer.KeyId, now));
        }

        return deliveries;
    }

    /// <summary>
    /// T49 (T49 task document 2.6): the start of the Warning line written when a <c>deal-feedback</c>
    /// event has no stored answers: its message goes without them. The event's ID follows; never a
    /// sub, a side or an answer.
    /// </summary>
    public const string NoFeedbackMessageStart = "Feedback event with no stored answers: sent without them, event ";

    /// <summary>
    /// T49 (E10.2, T49 task document 2.6): the giver's own answers, read by the negotiation and the
    /// side the event's actor has in it, never by the negotiation alone: the table holds both
    /// sides' answers. The row never changes, so every message of the event says the same. Null,
    /// with one Warning line, when there is no such row.
    /// </summary>
    private async Task<EventMessages.FeedbackAnswers?> FeedbackOfAsync(EngineEvent engineEvent, Guid negotiationId, CancellationToken cancellationToken)
    {
        var parties = await _db.Negotiations.AsNoTracking()
            .Where(n => n.Id == negotiationId)
            .Select(n => new { n.PartyAParticipantId, n.PartyBParticipantId })
            .FirstOrDefaultAsync(cancellationToken);
        var side = parties is null
            ? null
            : DealFeedback.SideOf(engineEvent.ActorSub, parties.PartyAParticipantId, parties.PartyBParticipantId);
        var answers = side is null
            ? null
            : await _db.DealFeedbacks.AsNoTracking()
                .Where(f => f.NegotiationId == negotiationId && f.Side == side)
                .Select(f => new EventMessages.FeedbackAnswers(f.WentThrough, f.Thumb))
                .FirstOrDefaultAsync(cancellationToken);
        if (answers is null)
            _logger.LogWarning(NoFeedbackMessageStart + "{EventId}", engineEvent.Id);
        return answers;
    }

    /// <summary>
    /// T22e2 (T22 task document 2.10): the start of the Warning line written when an event told to
    /// its actor alone names an actor that is not a party to its negotiation (or no participant):
    /// it goes to no one. The event's ID follows; never a sub.
    /// </summary>
    public const string NoOwnerMessageStart = "Event told to its owner only, but its actor is not a party: delivered to no one, event ";

    /// <summary>
    /// The recipients and each one's other party: both parties of a negotiation, or a listing's
    /// owner. T22e2 (T22 task document 2.10, "One owner only, failing closed"): an event told to
    /// its actor alone (<see cref="EngineEvent.IsToItsActorOnly"/>) goes to its actor only: for a
    /// negotiation's event, only when the actor is one of its parties, and otherwise to no one,
    /// the fault logged with the event's ID; for one naming only a listing, only when the actor is
    /// its owner, and otherwise to no one, logged the same way; for the safety-limit stop, which
    /// names no negotiation, to its actor. T24 (task document 3.6): <c>participant-suspended</c>,
    /// whose actor is the operator, goes to the participant it is about alone. Every other event as
    /// built.
    /// </summary>
    private async Task<List<(string Recipient, string? OtherParty)>> PartiesOfAsync(EngineEvent engineEvent, CancellationToken cancellationToken)
    {
        var actorOnly = engineEvent.IsToItsActorOnly;
        var actor = engineEvent.ActorKind == EngineEvent.ActorParticipant ? engineEvent.ActorSub : null;
        if (engineEvent.NegotiationId is { } negotiationId)
        {
            var negotiation = await _db.Negotiations.AsNoTracking()
                .Where(n => n.Id == negotiationId)
                .Select(n => new { n.PartyAParticipantId, n.PartyBParticipantId })
                .FirstOrDefaultAsync(cancellationToken);
            if (negotiation is null)
                return [];
            var a = negotiation.PartyAParticipantId;
            var b = negotiation.PartyBParticipantId;
            if (actorOnly)
            {
                if (actor is not null && string.Equals(actor, a, StringComparison.Ordinal))
                    return [(a, string.Equals(a, b, StringComparison.Ordinal) ? null : b)];
                if (actor is not null && string.Equals(actor, b, StringComparison.Ordinal))
                    return [(b, a)];
                _logger.LogWarning(NoOwnerMessageStart + "{EventId}", engineEvent.Id);
                return [];
            }

            return string.Equals(a, b, StringComparison.Ordinal) ? [(a, null)] : [(a, b), (b, a)];
        }

        if (engineEvent.NamesOnlyItsParticipant)
        {
            if (engineEvent is { Type: EngineEvent.ParticipantSuspended, ParticipantSub: { } suspended })
                return [(suspended, null)];
            if (actorOnly && actor is not null)
                return [(actor, null)];
            _logger.LogWarning(NoOwnerMessageStart + "{EventId}", engineEvent.Id);
            return [];
        }

        if (engineEvent.ArtifactId is { } listingId)
        {
            var owner = await _db.Artifacts.AsNoTracking()
                .Where(l => l.Id == listingId)
                .Select(l => l.OwnerParticipantId)
                .FirstOrDefaultAsync(cancellationToken);
            if (owner is null)
                return [];
            // Review T22E2-SEC-2: no code records an event told to its actor alone that names
            // only a listing; were one recorded, it goes to the listing's owner only when the
            // owner is its actor, and otherwise to no one (failing closed).
            if (actorOnly && !(actor is not null && string.Equals(actor, owner, StringComparison.Ordinal)))
            {
                _logger.LogWarning(NoOwnerMessageStart + "{EventId}", engineEvent.Id);
                return [];
            }

            return [(owner, null)];
        }

        return [];
    }

    // ---- 24 hours (2.5) ----

    /// <summary>
    /// T25f: the start of the one Warning line written for each delivery given up. The destination
    /// kind follows it (<c>platform</c> or <c>callback</c>), then a comma, so an alert can count
    /// the Platform's give-ups alone by the start of the message.
    /// </summary>
    public const string GivenUpMessageStart = "Event delivery given up after 24 hours: ";

    private const string GivenUpTemplate = GivenUpMessageStart + "{DestinationKind}, delivery {DeliveryId}, event {EventId}";

    /// <summary>The destination kind a log line and the operator's list name: <c>platform</c> or <c>callback</c>.</summary>
    public static string DestinationKindOf(Guid? callbackId) => callbackId is null ? EventDelivery.PlatformDestination : "callback";

    /// <summary>
    /// Every pending delivery of an event more than 24 hours old is given up. -1: the lease is
    /// lost. T25f: one Warning line for each delivery given up (<see cref="GivenUpMessageStart"/>),
    /// with its destination kind, its ID and its event's ID, never an address or a host, written
    /// after the commit, and only for a delivery this pass moved (not one the removal route
    /// dropped meanwhile). On PostgreSQL one statement gives them all up and returns the rows it
    /// moved, so a large backlog (the task off for a day) is one round trip, not one per delivery;
    /// on SQLite, used in tests only, each delivery is given up by its own conditional update.
    /// </summary>
    private async Task<int> GiveUpOldAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var line = now - EventDelivery.TryFor;
        List<GivenUp> givenUp;
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await _lease.TryTakeAsync(_db, now, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return -1;
            }

            givenUp = _db.Database.IsNpgsql()
                ? await GiveUpAtOnceAsync(now, line, cancellationToken)
                : await GiveUpOneByOneAsync(now, line, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        foreach (var delivery in givenUp.OrderBy(d => d.EventSequence).ThenBy(d => d.Id))
            _logger.LogWarning(GivenUpTemplate, DestinationKindOf(delivery.CallbackId), delivery.Id, delivery.EventId);
        return givenUp.Count;
    }

    private readonly record struct GivenUp(Guid Id, Guid EventId, Guid? CallbackId, long EventSequence);

    /// <summary>PostgreSQL: every pending delivery of an event at or before <c>@line</c>, given up at <c>@now</c>; the rows it moved.</summary>
    private static readonly string GiveUpSql =
        $"UPDATE \"{EventDelivery.TableName}\" SET \"GaveUpAt\" = @now "
        + $"WHERE {EventDelivery.PendingFilter} AND \"EventCreatedAt\" <= @line "
        + "RETURNING \"Id\", \"EventId\", \"CallbackId\", \"EventSequence\"";

    private async Task<List<GivenUp>> GiveUpAtOnceAsync(DateTimeOffset now, DateTimeOffset line, CancellationToken cancellationToken)
    {
        await using var command = _db.Database.GetDbConnection().CreateCommand();
        command.Transaction = _db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = GiveUpSql;
        command.Parameters.Add(new Npgsql.NpgsqlParameter("now", now.ToUniversalTime()));
        command.Parameters.Add(new Npgsql.NpgsqlParameter("line", line.ToUniversalTime()));
        var moved = new List<GivenUp>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            moved.Add(new GivenUp(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetInt64(3)));
        }

        return moved;
    }

    private async Task<List<GivenUp>> GiveUpOneByOneAsync(DateTimeOffset now, DateTimeOffset line, CancellationToken cancellationToken)
    {
        var old = await _db.EventDeliveries.AsNoTracking()
            .Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null && d.EventCreatedAt <= line)
            .OrderBy(d => d.EventSequence)
            .ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.EventId, d.CallbackId, d.EventSequence })
            .ToListAsync(cancellationToken);
        var moved = new List<GivenUp>();
        foreach (var delivery in old)
        {
            var one = await _db.EventDeliveries
                .Where(d => d.Id == delivery.Id && d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(d => d.GaveUpAt, now), cancellationToken);
            if (one == 1)
                moved.Add(new GivenUp(delivery.Id, delivery.EventId, delivery.CallbackId, delivery.EventSequence));
        }

        return moved;
    }

    // ---- Sending (2.5) ----

    /// <summary>
    /// The sends, in rounds, for at most <see cref="SendBudget"/>. T25f (T17 5.4): each round
    /// starts with the Platform's own place, before every other destination, and the Platform is
    /// not among the round's places. In its place the Platform sends, one at a time and in order,
    /// what it may send, until it has none left, it fails or answers slowly (then it is done with
    /// for the pass, as any destination), it has spent <see cref="PlatformShare"/> times the send
    /// time the others had since its last place, or the pass's time is spent. Then the other
    /// destinations take their places, one delivery each, as before; once they have spent
    /// <see cref="PlatformReturnAfter"/> of send time, the Platform's place comes again before
    /// their next send. Before each place but the pass's first, while the Platform's address is
    /// set, one batch of new events is expanded, so an event recorded during the pass reaches the
    /// Platform in the same pass. So a receiver that answers just under the slow threshold holds
    /// back the Platform's next message by at most one send, and a Platform with a backlog still
    /// leaves each other destination its send in every round.
    /// </summary>
    private async Task<(int Expanded, int Sent, int Delivered, int Dropped, bool Lost)> SendAsync(
        Func<DateTimeOffset> now, Stopwatch clock, List<long> passedOver, CancellationToken cancellationToken)
    {
        // Destinations done with for this pass: a failure or a slow answer there, or (re-check
        // S1) a destination struck in the last hour once the pass has spent its time on those.
        var done = new HashSet<string>(StringComparer.Ordinal);
        var struckSpent = TimeSpan.Zero;
        var othersSincePlatform = TimeSpan.Zero;
        var firstPlace = true;
        int expanded = 0, sent = 0, delivered = 0, dropped = 0;

        // Counts one send; false when the lease is lost and the pass must stop.
        bool Count(EventDelivery delivery, SendOutcome outcome)
        {
            switch (outcome)
            {
                case SendOutcome.LeaseLost:
                    return false;
                case SendOutcome.Dropped:
                    dropped++;
                    break;
                case SendOutcome.Delivered:
                    sent++;
                    delivered++;
                    break;
                case SendOutcome.DeliveredSlowly:
                    sent++;
                    delivered++;
                    done.Add(delivery.Destination);
                    break;
                case SendOutcome.Failed:
                    sent++;
                    done.Add(delivery.Destination);
                    break;
            }

            return true;
        }

        // T25f: the Platform's own place. True when it expanded or sent anything; null when the
        // lease is lost and the pass must stop.
        async Task<bool?> PlatformPlaceAsync()
        {
            var any = false;
            if (!done.Contains(EventDelivery.PlatformDestination))
            {
                if (!firstPlace && _settings.PlatformUrl is not null)
                {
                    var (more, lost) = await ExpandAsync(now, passedOver, oneBatch: true, cancellationToken);
                    expanded += more;
                    if (lost)
                        return null;
                    any = more > 0;
                }

                var share = PlatformShare * (othersSincePlatform > PlatformReturnAfter ? othersSincePlatform : PlatformReturnAfter);
                var spent = TimeSpan.Zero;
                while (clock.Elapsed < SendBudget
                       && spent < share
                       && !done.Contains(EventDelivery.PlatformDestination)
                       && await PlatformHeadAsync(now(), cancellationToken) is { } head)
                {
                    any = true;
                    var (outcome, took) = await SendOneAsync(head, now, cancellationToken);
                    spent += took;
                    if (!Count(head, outcome))
                        return null;
                }
            }

            firstPlace = false;
            othersSincePlatform = TimeSpan.Zero;
            return any;
        }

        while (clock.Elapsed < SendBudget)
        {
            var round = await RoundAsync(now(), done, cancellationToken);
            var place = await PlatformPlaceAsync();
            if (place is null)
                return (expanded, sent, delivered, dropped, true);
            if (round.Count == 0)
            {
                if (place == false)
                    break;
                continue;
            }

            foreach (var (delivery, struck) in round)
            {
                if (clock.Elapsed >= SendBudget)
                    break;
                if (othersSincePlatform >= PlatformReturnAfter && await PlatformPlaceAsync() is null)
                    return (expanded, sent, delivered, dropped, true);
                if (struck && struckSpent >= StruckBudget)
                {
                    done.Add(delivery.Destination);
                    continue;
                }

                var (outcome, took) = await SendOneAsync(delivery, now, cancellationToken);
                othersSincePlatform += took;
                if (struck)
                    struckSpent += took;
                if (!Count(delivery, outcome))
                    return (expanded, sent, delivered, dropped, true);
            }
        }

        return (expanded, sent, delivered, dropped, false);
    }

    /// <summary>
    /// T25f: the Platform's next delivery in its own place: none while its destination is paused
    /// (after a failure or a slow answer, on the same steps as any destination) or has no row;
    /// otherwise the lowest-numbered delivery it may send. A strike in the last hour does not move
    /// the Platform after the others, and the time spent on struck destinations is not counted
    /// for it: its pause and its share (<see cref="PlatformShare"/>) limit what a failing or slow
    /// Platform costs a pass.
    /// </summary>
    private async Task<EventDelivery?> PlatformHeadAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await _db.DeliveryDestinations.AsNoTracking()
            .AnyAsync(x => x.Destination == EventDelivery.PlatformDestination && (x.NextTryAt == null || x.NextTryAt <= now), cancellationToken);
        if (!open)
            return null;
        return await Sendable(now)
            .Where(d => d.Destination == EventDelivery.PlatformDestination)
            .OrderBy(d => d.EventSequence)
            .ThenBy(d => d.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// The deliveries a round may send: pending, due, of an event less than 24 hours old, with no
    /// earlier one of its order group and destination still pending, and no earlier event of its
    /// group not yet expanded (review B2).
    /// </summary>
    private IQueryable<EventDelivery> Sendable(DateTimeOffset now)
    {
        var line = now - EventDelivery.TryFor;
        return _db.EventDeliveries.AsNoTracking()
            .Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null
                        && d.NextAttemptAt <= now
                        && d.EventCreatedAt > line
                        && !_db.EventDeliveries.Any(e => e.Destination == d.Destination
                                                         && e.OrderGroup == d.OrderGroup
                                                         && e.EventSequence < d.EventSequence
                                                         && e.DeliveredAt == null && e.GaveUpAt == null && e.DroppedAt == null)
                        && !_db.EngineEvents.Any(e => e.OrderGroup == d.OrderGroup
                                                      && e.Sequence < d.EventSequence
                                                      && e.ExpandedAt == null));
    }

    /// <summary>
    /// One round (review B1): the destinations with something to send, not done with in this
    /// pass and not paused; those with no strike in the last hour first (re-check S1), then, in
    /// each part, the one last tried longest ago first (by the destination's own last try); then,
    /// for each, its one head: the lowest-numbered delivery it may send. A destination with a long
    /// backlog still sends one per round, as every other does. The Platform is not among them: it
    /// has its own place, before them (T25f, <see cref="PlatformHeadAsync"/>).
    /// </summary>
    private async Task<List<(EventDelivery Delivery, bool Struck)>> RoundAsync(
        DateTimeOffset now, IReadOnlySet<string> done, CancellationToken cancellationToken)
    {
        var skip = done.ToList();
        var struckAfter = now - DeliveryDestination.StrikeKeptFor;
        var destinations = await _db.DeliveryDestinations.AsNoTracking()
            .Where(x => (x.NextTryAt == null || x.NextTryAt <= now)
                        && x.Destination != EventDelivery.PlatformDestination
                        && !skip.Contains(x.Destination)
                        && Sendable(now).Any(d => d.Destination == x.Destination))
            .Select(x => new { x.Destination, x.LastTriedAt, Struck = x.LastStrikeAt != null && x.LastStrikeAt > struckAfter })
            .OrderBy(x => x.Struck)
            .ThenBy(x => x.LastTriedAt != null)
            .ThenBy(x => x.LastTriedAt)
            .ThenBy(x => x.Destination)
            .Take(RoundDestinations)
            .ToListAsync(cancellationToken);

        var round = new List<(EventDelivery, bool)>(destinations.Count);
        foreach (var destination in destinations)
        {
            var head = await Sendable(now)
                .Where(d => d.Destination == destination.Destination)
                .OrderBy(d => d.EventSequence)
                .ThenBy(d => d.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (head is not null)
                round.Add((head, destination.Struck));
        }

        return round;
    }

    private enum SendOutcome
    {
        Delivered,
        DeliveredSlowly,
        Failed,
        Dropped,
        LeaseLost
    }

    /// <summary>One delivery's send, and the time it took (none when it is dropped unsent).</summary>
    private async Task<(SendOutcome Outcome, TimeSpan Took)> SendOneAsync(
        EventDelivery delivery, Func<DateTimeOffset> now, CancellationToken cancellationToken)
    {
        // Checked again before the send: the address still proved and not removed, the
        // recipient not deleted nor suspended, the Platform still set.
        string? url;
        string? host;
        if (delivery.CallbackId is { } callbackId)
        {
            var address = await _db.CallbackAddresses.AsNoTracking()
                .Where(c => c.Id == callbackId && c.OwnerSub == delivery.RecipientSub
                            && c.Status == CallbackAddress.Proved && c.RemovedAt == null)
                .Select(c => new { c.Url, c.Host })
                .FirstOrDefaultAsync(cancellationToken);
            url = address?.Url;
            host = address?.Host;
        }
        else
        {
            url = _settings.PlatformUrl;
            host = _settings.PlatformHost;
        }

        // Review C3: a suspended recipient is dropped as a deleted one is. Held pending instead, its
        // delivery would hold back the later ones of its group at the same destination (the
        // Platform's for the other party too) for up to 24 hours. T24 (task document 3.6): the two
        // events a suspended recipient is still told are sent; the event says which it is.
        var recipientActive = await _db.Participants.AsNoTracking()
            .Where(p => p.Sub == delivery.RecipientSub && p.DeletedAt == null)
            .Select(p => (bool?)p.IsActive)
            .FirstOrDefaultAsync(cancellationToken);
        var recipientLive = recipientActive == true
                            || (recipientActive == false && await IsToldWhileSuspendedAsync(delivery.EventId, cancellationToken));
        if (url is null || !recipientLive)
        {
            var platformOff = delivery.CallbackId is null && url is null;
            return (await DropAsync(delivery, platformOff, now(), cancellationToken), TimeSpan.Zero);
        }

        // Review B4: a fault in the call is a failed try, recorded as any other.
        var started = Stopwatch.StartNew();
        OutboundResult result;
        try
        {
            result = await _sender.PostAsync(
                new OutboundCall(url, delivery.Body, EventHeaders.Of(delivery.MessageId, delivery.KeyId, delivery.Signature),
                    OwnHost: delivery.CallbackId is null),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Event delivery {DeliveryId}: the call failed: {FaultType}", delivery.Id, ex.GetType().Name);
            result = new OutboundResult(OutboundOutcome.Failed);
        }

        var took = started.Elapsed + (_hooks.ExtraSendTime?.Invoke(delivery) ?? TimeSpan.Zero);
        var slow = result.Delivered && took > EventDelivery.SlowAnswer;
        var at = now();
        var recorded = await RecordAsync(delivery, result, slow, at, cancellationToken);
        _logger.LogInformation(
            "Event delivery {DeliveryId} to {DestinationKind} {CallbackId} at host {Host}: {Outcome} {StatusCode}{Slow}",
            delivery.Id,
            DestinationKindOf(delivery.CallbackId),
            delivery.CallbackId,
            host,
            result.Outcome,
            result.StatusCode,
            slow ? " (slow: the destination pauses)" : string.Empty);
        if (!recorded)
            return (SendOutcome.LeaseLost, took);
        if (!result.Delivered)
            return (SendOutcome.Failed, took);
        return (slow ? SendOutcome.DeliveredSlowly : SendOutcome.Delivered, took);
    }

    /// <summary>T24 (task document 3.6): whether the delivery's event is one a suspended recipient still gets.</summary>
    private async Task<bool> IsToldWhileSuspendedAsync(Guid eventId, CancellationToken cancellationToken)
        => await _db.EngineEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId, cancellationToken)
            is { IsToldWhileSuspended: true };

    /// <summary>
    /// T25f (review): the start of the Warning line written for a delivery to the Platform dropped
    /// because this copy has the Platform's address off (removed, or a rollback to a release
    /// without it). It is not a give-up, so the give-up line does not count it; this line lets an
    /// alert see it. Other drops (an address gone, a recipient deleted or suspended) stay at
    /// Information.
    /// </summary>
    public const string PlatformDroppedMessageStart = "Event delivery to the Platform dropped: this copy has the Platform's address off";

    private const string PlatformDroppedTemplate = PlatformDroppedMessageStart + "; delivery {DeliveryId}, event {EventId}";

    private async Task<SendOutcome> DropAsync(EventDelivery delivery, bool platformOff, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (!await _lease.TryTakeAsync(_db, at, cancellationToken))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return SendOutcome.LeaseLost;
        }

        await _db.EventDeliveries
            .Where(d => d.Id == delivery.Id && d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.DroppedAt, at), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (platformOff)
            _logger.LogWarning(PlatformDroppedTemplate, delivery.Id, delivery.EventId);
        else
            _logger.LogInformation("Event delivery {DeliveryId} dropped: its address is gone, or its recipient deleted or suspended", delivery.Id);
        return SendOutcome.Dropped;
    }

    /// <summary>
    /// The attempt record, the delivery's new state and the destination's state, in one
    /// transaction that first renews the lease. False: the lease is lost and nothing is saved.
    /// The delivery's update matches only while it is still pending (review B5). A failure, or a
    /// success slower than <see cref="EventDelivery.SlowAnswer"/>, is a strike that pauses the
    /// destination on the retry steps; <see cref="DeliveryDestination.FastAnswersToReset"/>
    /// successes in time in a row reset it (re-check S1).
    /// </summary>
    private async Task<bool> RecordAsync(EventDelivery delivery, OutboundResult result, bool slow, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await _lease.TryTakeAsync(_db, at, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            _db.DeliveryAttempts.Add(DeliveryAttempt.Record(delivery.Id, at, result.StatusCode, OutcomeOf(result.Outcome)));
            await _db.SaveChangesAsync(cancellationToken);

            var tries = delivery.AttemptCount + 1;
            var pending = _db.EventDeliveries
                .Where(d => d.Id == delivery.Id && d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null);
            if (result.Delivered)
            {
                await pending.ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.AttemptCount, tries)
                    .SetProperty(d => d.LastTriedAt, at)
                    .SetProperty(d => d.DeliveredAt, at), cancellationToken);
            }
            else
            {
                var next = at + EventDelivery.RetryAfter(tries);
                await pending.ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.AttemptCount, tries)
                    .SetProperty(d => d.LastTriedAt, at)
                    .SetProperty(d => d.NextAttemptAt, next), cancellationToken);
            }

            await StrikeOrResetAsync(delivery.Destination, strike: !result.Delivered || slow, at, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// The destination's last try, and its pause: one more strike; or, on a success in time, one
    /// more in a row, and a reset at <see cref="DeliveryDestination.FastAnswersToReset"/> (the row
    /// stays: no row is deleted).
    /// </summary>
    private async Task StrikeOrResetAsync(string destination, bool strike, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var state = await _db.DeliveryDestinations.AsNoTracking()
            .Where(x => x.Destination == destination)
            .Select(x => new { x.Failures, x.FastInARow })
            .FirstOrDefaultAsync(cancellationToken);
        if (state is null)
        {
            // Written at expansion; made here only if missing.
            _db.DeliveryDestinations.Add(DeliveryDestination.New(destination));
            await _db.SaveChangesAsync(cancellationToken);
            state = new { Failures = 0, FastInARow = 0 };
        }

        var row = _db.DeliveryDestinations.Where(x => x.Destination == destination);
        if (strike)
        {
            var pausedUntil = at + EventDelivery.RetryAfter(state.Failures + 1);
            await row.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Failures, state.Failures + 1)
                .SetProperty(x => x.NextTryAt, pausedUntil)
                .SetProperty(x => x.LastTriedAt, at)
                .SetProperty(x => x.LastStrikeAt, at)
                .SetProperty(x => x.FastInARow, 0), cancellationToken);
        }
        else if (state.Failures == 0 || state.FastInARow + 1 >= DeliveryDestination.FastAnswersToReset)
        {
            await row.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Failures, 0)
                .SetProperty(x => x.NextTryAt, (DateTimeOffset?)null)
                .SetProperty(x => x.LastTriedAt, at)
                .SetProperty(x => x.FastInARow, 0), cancellationToken);
        }
        else
        {
            // Re-check S1: one fast answer does not clear the strikes; the next strike pauses
            // longer, on the same steps.
            await row.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastTriedAt, at)
                .SetProperty(x => x.FastInARow, state.FastInARow + 1), cancellationToken);
        }
    }

    private static string OutcomeOf(OutboundOutcome outcome) => outcome switch
    {
        OutboundOutcome.Delivered => DeliveryAttempt.Delivered,
        OutboundOutcome.Refused => DeliveryAttempt.Refused,
        OutboundOutcome.Timeout => DeliveryAttempt.Timeout,
        _ => DeliveryAttempt.Failed
    };
}

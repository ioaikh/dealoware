using System.Diagnostics;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
/// Logs name the delivery, the callback ID and the host, never the full address.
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

        // Owner's decision 2 (review A1): the first pass that sees the Platform's address set
        // marks the time from which events go to it.
        DateTimeOffset? platformFrom = null;
        if (_settings.PlatformUrl is not null)
            platformFrom = await _lease.PlatformDeliveriesFromAsync(_db, cancellationToken);

        if (!await _lease.TryTakeAsync(_db, Now(), cancellationToken))
            return DeliveryPassResult.NotHeld;

        // Re-check point 4: a copy with the setting off leaves the events a copy with it on must
        // expand (with their Platform delivery), while such a copy is running.
        DateTimeOffset? leaveFrom = null;
        if (_settings.PlatformUrl is null)
            leaveFrom = await DeliveryLease.LeaveForThePlatformFromAsync(_db, Now(), cancellationToken);

        var (expanded, lost) = await ExpandAsync(Now, platformFrom, leaveFrom, cancellationToken);
        if (lost)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var gaveUp = await GiveUpOldAsync(Now(), cancellationToken);
        if (gaveUp < 0)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var (sent, delivered, dropped, lostInSend) = await SendAsync(Now, clock, cancellationToken);
        return new DeliveryPassResult(true, expanded, gaveUp, sent, delivered, dropped, lostInSend);
    }

    // ---- Expansion (2.4) ----

    /// <summary>
    /// The events not yet expanded, lowest number first, read again for every batch (review B2):
    /// an event that commits late with a lower number than one already expanded is in the next
    /// batch, not passed over. An event whose expansion fails is logged and left for the next
    /// pass (review B4); once it is more than 24 hours old it is marked expanded with no delivery,
    /// so its group moves on (re-check point 3). One another copy claimed is passed over. Events
    /// recorded at or after <paramref name="leaveFrom"/> are left for a copy with the Platform set.
    /// </summary>
    private async Task<(int Expanded, bool Lost)> ExpandAsync(
        Func<DateTimeOffset> now, DateTimeOffset? platformFrom, DateTimeOffset? leaveFrom, CancellationToken cancellationToken)
    {
        var expanded = 0;
        var passedOver = new List<long>();
        while (true)
        {
            var unexpanded = _db.EngineEvents.AsNoTracking()
                .Where(e => e.ExpandedAt == null && !passedOver.Contains(e.Sequence));
            if (leaveFrom is { } leave)
                unexpanded = unexpanded.Where(e => e.CreatedAt < leave);
            var batch = await unexpanded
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
                    outcome = await ExpandOneAsync(engineEvent, now(), platformFrom, cancellationToken);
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

    /// <summary>One event, in one transaction: renew the lease, claim the event, write its deliveries. Null: the lease is lost.</summary>
    private async Task<bool?> ExpandOneAsync(
        EngineEvent engineEvent, DateTimeOffset now, DateTimeOffset? platformFrom, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await _lease.TryTakeAsync(_db, now, cancellationToken))
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return null;
            }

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
    /// that is proved and not removed now. A deleted or suspended recipient gets none.
    /// </summary>
    private async Task<List<EventDelivery>> DeliveriesOfAsync(
        EngineEvent engineEvent, DateTimeOffset now, DateTimeOffset? platformFrom, CancellationToken cancellationToken)
    {
        var parties = await PartiesOfAsync(engineEvent, cancellationToken);
        if (parties.Count == 0)
            return [];

        var subs = parties.Select(p => p.Recipient).ToList();
        // Review C3: a suspended recipient, like a deleted one, gets none.
        var live = await _db.Participants.AsNoTracking()
            .Where(p => subs.Contains(p.Sub) && p.DeletedAt == null && p.IsActive)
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
            var body = EventMessages.Build(messageId, engineEvent, recipient, otherParty, deal);
            var signature = _signer.Sign(body);
            foreach (var callbackId in destinations)
                deliveries.Add(EventDelivery.Create(messageId, engineEvent, recipient, callbackId, body, signature, _signer.KeyId, now));
        }

        return deliveries;
    }

    /// <summary>The recipients and each one's other party: both parties of a negotiation, or a listing's owner.</summary>
    private async Task<List<(string Recipient, string? OtherParty)>> PartiesOfAsync(EngineEvent engineEvent, CancellationToken cancellationToken)
    {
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
            return string.Equals(a, b, StringComparison.Ordinal) ? [(a, null)] : [(a, b), (b, a)];
        }

        if (engineEvent.ArtifactId is { } listingId)
        {
            var owner = await _db.Artifacts.AsNoTracking()
                .Where(l => l.Id == listingId)
                .Select(l => l.OwnerParticipantId)
                .FirstOrDefaultAsync(cancellationToken);
            return owner is null ? [] : [(owner, null)];
        }

        return [];
    }

    // ---- 24 hours (2.5) ----

    /// <summary>Every pending delivery of an event more than 24 hours old is given up. -1: the lease is lost.</summary>
    private async Task<int> GiveUpOldAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var line = now - EventDelivery.TryFor;
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        if (!await _lease.TryTakeAsync(_db, now, cancellationToken))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return -1;
        }

        var gaveUp = await _db.EventDeliveries
            .Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null && d.EventCreatedAt <= line)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.GaveUpAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (gaveUp != 0)
            _logger.LogWarning("Event delivery: {GaveUp} deliveries given up after 24 hours", gaveUp);
        return gaveUp;
    }

    // ---- Sending (2.5) ----

    private async Task<(int Sent, int Delivered, int Dropped, bool Lost)> SendAsync(
        Func<DateTimeOffset> now, Stopwatch clock, CancellationToken cancellationToken)
    {
        // Destinations done with for this pass: a failure or a slow answer there, or (re-check
        // S1) a destination struck in the last hour once the pass has spent its time on those.
        var done = new HashSet<string>(StringComparer.Ordinal);
        var struckSpent = TimeSpan.Zero;
        int sent = 0, delivered = 0, dropped = 0;
        while (clock.Elapsed < SendBudget)
        {
            var round = await RoundAsync(now(), done, cancellationToken);
            if (round.Count == 0)
                break;

            foreach (var (delivery, struck) in round)
            {
                if (clock.Elapsed >= SendBudget)
                    break;
                if (struck && struckSpent >= StruckBudget)
                {
                    done.Add(delivery.Destination);
                    continue;
                }

                var (outcome, took) = await SendOneAsync(delivery, now, cancellationToken);
                if (struck)
                    struckSpent += took;
                switch (outcome)
                {
                    case SendOutcome.LeaseLost:
                        return (sent, delivered, dropped, true);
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
            }
        }

        return (sent, delivered, dropped, false);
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
    /// backlog still sends one per round, as every other does.
    /// </summary>
    private async Task<List<(EventDelivery Delivery, bool Struck)>> RoundAsync(
        DateTimeOffset now, IReadOnlySet<string> done, CancellationToken cancellationToken)
    {
        var skip = done.ToList();
        var struckAfter = now - DeliveryDestination.StrikeKeptFor;
        var destinations = await _db.DeliveryDestinations.AsNoTracking()
            .Where(x => (x.NextTryAt == null || x.NextTryAt <= now)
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
        // recipient not deleted, the Platform still set.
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
        // Platform's for the other party too) for up to 24 hours.
        var recipientLive = await _db.Participants.AsNoTracking()
            .AnyAsync(p => p.Sub == delivery.RecipientSub && p.DeletedAt == null && p.IsActive, cancellationToken);
        if (url is null || !recipientLive)
            return (await DropAsync(delivery, now(), cancellationToken), TimeSpan.Zero);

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
            delivery.CallbackId is null ? "platform" : "callback",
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

    private async Task<SendOutcome> DropAsync(EventDelivery delivery, DateTimeOffset at, CancellationToken cancellationToken)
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

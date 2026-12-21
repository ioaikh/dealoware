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
/// T17 (E7.2, S3, task document 2.4 to 2.6): one delivery pass. Only the copy that holds the
/// lease goes on. It expands new events into deliveries, gives up what is too old, then sends
/// due deliveries, one at a time, in rounds across destinations, for at most
/// <see cref="SendBudget"/>. Every write renews the lease in its own transaction first; a pass
/// that fails to renew stops at once and writes nothing more.
/// <para>
/// Logs name the delivery, the callback ID and the host, never the full address.
/// </para>
/// </summary>
public sealed class EventDeliveryPass
{
    public static readonly TimeSpan SendBudget = TimeSpan.FromSeconds(60);

    /// <summary>How many due deliveries one round reads at most.</summary>
    public const int RoundRead = 1000;

    private const int ExpandBatch = 200;

    private readonly DealowareDbContext _db;
    private readonly IOutboundSender _sender;
    private readonly EventSigner _signer;
    private readonly EventDeliverySettings _settings;
    private readonly DeliveryLease _lease;
    private readonly ILogger<EventDeliveryPass> _logger;

    public EventDeliveryPass(
        DealowareDbContext db,
        IOutboundSender sender,
        EventSigner signer,
        EventDeliverySettings settings,
        DeliveryLease lease,
        ILogger<EventDeliveryPass> logger)
    {
        _db = db;
        _sender = sender;
        _signer = signer;
        _settings = settings;
        _lease = lease;
        _logger = logger;
    }

    /// <summary>One pass at <paramref name="now"/>; record times move on from it with the real time spent.</summary>
    public async Task<DeliveryPassResult> RunAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        DateTimeOffset Now() => now + clock.Elapsed;

        if (!await _lease.TryTakeAsync(_db, Now(), cancellationToken))
            return DeliveryPassResult.NotHeld;

        var (expanded, lost) = await ExpandAsync(Now, cancellationToken);
        if (lost)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var gaveUp = await GiveUpOldAsync(Now(), cancellationToken);
        if (gaveUp < 0)
            return new DeliveryPassResult(true, expanded, 0, 0, 0, 0, true);

        var (sent, delivered, dropped, lostInSend) = await SendAsync(Now, clock, cancellationToken);
        return new DeliveryPassResult(true, expanded, gaveUp, sent, delivered, dropped, lostInSend);
    }

    // ---- Expansion (2.4) ----

    private async Task<(int Expanded, bool Lost)> ExpandAsync(Func<DateTimeOffset> now, CancellationToken cancellationToken)
    {
        var expanded = 0;
        var after = 0L;
        while (true)
        {
            var batch = await _db.EngineEvents.AsNoTracking()
                .Where(e => e.ExpandedAt == null && e.Sequence > after)
                .OrderBy(e => e.Sequence)
                .Take(ExpandBatch)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
                return (expanded, false);

            foreach (var engineEvent in batch)
            {
                after = engineEvent.Sequence;
                var outcome = await ExpandOneAsync(engineEvent, now(), cancellationToken);
                if (outcome is null)
                    return (expanded, true);
                if (outcome.Value)
                    expanded++;
            }
        }
    }

    /// <summary>One event, in one transaction: renew the lease, claim the event, write its deliveries. Null: the lease is lost.</summary>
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

            var claimed = await _db.EngineEvents
                .Where(e => e.Sequence == engineEvent.Sequence && e.ExpandedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpandedAt, now), cancellationToken);
            if (claimed != 1)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return false;
            }

            foreach (var delivery in await DeliveriesOfAsync(engineEvent, now, cancellationToken))
                _db.EventDeliveries.Add(delivery);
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
    /// One message per recipient, to the Platform (when set) and to each of the recipient's
    /// callback addresses that is proved and not removed now. A deleted recipient gets none.
    /// </summary>
    private async Task<List<EventDelivery>> DeliveriesOfAsync(EngineEvent engineEvent, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var parties = await PartiesOfAsync(engineEvent, cancellationToken);
        if (parties.Count == 0)
            return [];

        var subs = parties.Select(p => p.Recipient).ToList();
        var live = await _db.Participants.AsNoTracking()
            .Where(p => subs.Contains(p.Sub) && p.DeletedAt == null)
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
            if (_settings.PlatformUrl is not null)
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
            .Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null
                        && _db.EngineEvents.Any(e => e.Id == d.EventId && e.CreatedAt <= line))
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
        var failed = new HashSet<string>(StringComparer.Ordinal);
        int sent = 0, delivered = 0, dropped = 0;
        while (clock.Elapsed < SendBudget)
        {
            var round = await RoundAsync(now(), failed, cancellationToken);
            if (round.Count == 0)
                break;

            foreach (var delivery in round)
            {
                if (clock.Elapsed >= SendBudget)
                    break;
                var outcome = await SendOneAsync(delivery, now, cancellationToken);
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
                    case SendOutcome.Failed:
                        sent++;
                        failed.Add(delivery.Destination);
                        break;
                }
            }
        }

        return (sent, delivered, dropped, false);
    }

    /// <summary>
    /// One round: for each destination with something due, not failed in this pass and not
    /// paused, the first due delivery of one of its order groups (none earlier of its group and
    /// destination still pending); destinations last tried longest ago first.
    /// </summary>
    private async Task<List<EventDelivery>> RoundAsync(DateTimeOffset now, IReadOnlySet<string> failed, CancellationToken cancellationToken)
    {
        var skip = failed.ToList();
        var due = await _db.EventDeliveries.AsNoTracking()
            .Where(d => d.DeliveredAt == null && d.GaveUpAt == null && d.DroppedAt == null
                        && d.NextAttemptAt <= now
                        && !skip.Contains(d.Destination)
                        && !_db.EventDeliveries.Any(e => e.Destination == d.Destination
                                                         && e.OrderGroup == d.OrderGroup
                                                         && e.EventSequence < d.EventSequence
                                                         && e.DeliveredAt == null && e.GaveUpAt == null && e.DroppedAt == null)
                        && !_db.DeliveryDestinations.Any(x => x.Destination == d.Destination && x.NextTryAt > now))
            .OrderBy(d => d.EventSequence)
            .ThenBy(d => d.Id)
            .Take(RoundRead)
            .ToListAsync(cancellationToken);

        return due
            .GroupBy(d => d.Destination, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(d => d.LastTriedAt ?? DateTimeOffset.MinValue)
            .ThenBy(d => d.EventSequence)
            .ToList();
    }

    private enum SendOutcome
    {
        Delivered,
        Failed,
        Dropped,
        LeaseLost
    }

    private async Task<SendOutcome> SendOneAsync(EventDelivery delivery, Func<DateTimeOffset> now, CancellationToken cancellationToken)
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

        var recipientLive = await _db.Participants.AsNoTracking()
            .AnyAsync(p => p.Sub == delivery.RecipientSub && p.DeletedAt == null, cancellationToken);
        if (url is null || !recipientLive)
            return await DropAsync(delivery, now(), cancellationToken);

        var result = await _sender.PostAsync(
            new OutboundCall(url, delivery.Body, EventHeaders.Of(delivery.MessageId, delivery.KeyId, delivery.Signature),
                OwnHost: delivery.CallbackId is null),
            cancellationToken);

        var at = now();
        var recorded = await RecordAsync(delivery, result, at, cancellationToken);
        _logger.LogInformation(
            "Event delivery {DeliveryId} to {DestinationKind} {CallbackId} at host {Host}: {Outcome} {StatusCode}",
            delivery.Id,
            delivery.CallbackId is null ? "platform" : "callback",
            delivery.CallbackId,
            host,
            result.Outcome,
            result.StatusCode);
        if (!recorded)
            return SendOutcome.LeaseLost;
        return result.Delivered ? SendOutcome.Delivered : SendOutcome.Failed;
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
        _logger.LogInformation("Event delivery {DeliveryId} dropped: its address or recipient is gone", delivery.Id);
        return SendOutcome.Dropped;
    }

    /// <summary>
    /// The attempt record, the delivery's new state and the destination's pause, in one
    /// transaction that first renews the lease. False: the lease is lost and nothing is saved.
    /// </summary>
    private async Task<bool> RecordAsync(EventDelivery delivery, OutboundResult result, DateTimeOffset at, CancellationToken cancellationToken)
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
            if (result.Delivered)
            {
                await _db.EventDeliveries.Where(d => d.Id == delivery.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(d => d.AttemptCount, tries)
                        .SetProperty(d => d.LastTriedAt, at)
                        .SetProperty(d => d.DeliveredAt, at), cancellationToken);
                // A success resets the destination's pause (the row stays: no row is deleted).
                await _db.DeliveryDestinations.Where(x => x.Destination == delivery.Destination)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.Failures, 0)
                        .SetProperty(x => x.NextTryAt, (DateTimeOffset?)null), cancellationToken);
            }
            else
            {
                var next = at + EventDelivery.RetryAfter(tries);
                await _db.EventDeliveries.Where(d => d.Id == delivery.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(d => d.AttemptCount, tries)
                        .SetProperty(d => d.LastTriedAt, at)
                        .SetProperty(d => d.NextAttemptAt, next), cancellationToken);

                var failures = await _db.DeliveryDestinations.AsNoTracking()
                    .Where(x => x.Destination == delivery.Destination)
                    .Select(x => (int?)x.Failures)
                    .FirstOrDefaultAsync(cancellationToken);
                if (failures is { } count)
                {
                    var pausedUntil = at + EventDelivery.RetryAfter(count + 1);
                    await _db.DeliveryDestinations.Where(x => x.Destination == delivery.Destination)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(x => x.Failures, count + 1)
                            .SetProperty(x => x.NextTryAt, pausedUntil), cancellationToken);
                }
                else
                {
                    _db.DeliveryDestinations.Add(DeliveryDestination.Failed(delivery.Destination, at));
                    await _db.SaveChangesAsync(cancellationToken);
                }
            }

            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        finally
        {
            _db.ChangeTracker.Clear();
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

using System.Net;
using System.Text.Json;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Events;

/// <summary>
/// T17 (E7.2, S3): delivers due events to proved callback addresses. A receiver
/// ignores a repeat by the event id. Tries stop 24 hours after the event.
/// Events of one negotiation go in the order they were recorded. One pass
/// holds the delivery lease.
/// </summary>
public static class EventDeliveryPass
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> RunAsync(
        DealowareDbContext db, ICallbackProbe probe, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        if (!await DeliveryLease.TryAcquireAsync(db, at, cancellationToken))
            return 0;

        var due = await db.EngineEvents
            .Where(e => e.DeliveredAt == null && e.ExhaustedAt == null && e.NextAttemptAt != null && e.NextAttemptAt <= at)
            .OrderBy(e => e.CreatedAt)
            .ThenBy(e => e.Id)
            .Take(50)
            .ToListAsync(cancellationToken);

        var delivered = 0;
        foreach (var ev in due)
        {
            if (await WaitingOnEarlierAsync(db, ev, cancellationToken))
                continue;

            if (ev.CreatedAt.AddHours(24) < at)
            {
                ev.MarkExhausted(at);
                await db.SaveChangesAsync(cancellationToken);
                continue;
            }

            var owners = await OwnersAsync(db, ev, cancellationToken);
            var callbacks = await db.CallbackAddresses
                .Where(a => a.Status == "proved" && a.RemovedAt == null && owners.Contains(a.OwnerSub))
                .ToListAsync(cancellationToken);

            var ok = true;
            foreach (var callback in callbacks)
            {
                var outcome = await DeliverOneAsync(db, probe, ev, callback, at, cancellationToken);
                if (outcome != "delivered")
                    ok = false;
            }

            if (ok)
            {
                ev.MarkDelivered(at);
                await db.SaveChangesAsync(cancellationToken);
                delivered++;
            }
            else
            {
                ev.ScheduleRetry(at.AddMinutes(Math.Min(60, 5 * (ev.AttemptCount + 1))));
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        return delivered;
    }

    /// <summary>A later event waits until every earlier one of its negotiation is delivered or given up.</summary>
    private static Task<bool> WaitingOnEarlierAsync(DealowareDbContext db, EngineEvent ev, CancellationToken cancellationToken)
    {
        if (ev.NegotiationId is not { } negotiationId)
            return Task.FromResult(false);

        return db.EngineEvents.AnyAsync(
            earlier => earlier.NegotiationId == negotiationId
                       && earlier.Id != ev.Id
                       && earlier.DeliveredAt == null
                       && earlier.ExhaustedAt == null
                       && (earlier.CreatedAt < ev.CreatedAt
                           || (earlier.CreatedAt == ev.CreatedAt && earlier.Id.CompareTo(ev.Id) < 0)),
            cancellationToken);
    }

    private static async Task<List<string>> OwnersAsync(DealowareDbContext db, EngineEvent ev, CancellationToken cancellationToken)
    {
        if (ev.NegotiationId is { } negotiationId)
        {
            var parties = await db.Negotiations.AsNoTracking()
                .Where(n => n.Id == negotiationId)
                .Select(n => new { n.PartyAParticipantId, n.PartyBParticipantId })
                .FirstOrDefaultAsync(cancellationToken);
            return parties is null ? [] : [parties.PartyAParticipantId, parties.PartyBParticipantId];
        }

        if (ev.ArtifactId is { } artifactId)
        {
            var owner = await db.Artifacts.AsNoTracking()
                .Where(a => a.Id == artifactId)
                .Select(a => a.OwnerParticipantId)
                .FirstOrDefaultAsync(cancellationToken);
            return owner is null ? [] : [owner];
        }

        return [];
    }

    private static async Task<string> DeliverOneAsync(
        DealowareDbContext db, ICallbackProbe probe, EngineEvent ev, CallbackAddress callback, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (!AddressRule.TryParse(callback.Url, out var uri, out _) || uri is null)
            return await RecordAsync(db, ev.Id, callback.Id, at, null, "refused", cancellationToken);

        IPAddress[] ips;
        try
        {
            ips = await Dns.GetHostAddressesAsync(uri.IdnHost, cancellationToken);
        }
        catch
        {
            return await RecordAsync(db, ev.Id, callback.Id, at, null, "failed", cancellationToken);
        }

        if (!AddressRule.Allows(ips))
            return await RecordAsync(db, ev.Id, callback.Id, at, null, "refused", cancellationToken);

        var payload = await PayloadAsync(db, ev, cancellationToken);
        var body = JsonSerializer.Serialize(payload, Json);
        var code = await probe.PostAsync(uri, ips[0], body, DealSignatures.Sign(body), DealSignatures.KeyId, cancellationToken);
        var outcome = code is >= 200 and < 300 ? "delivered" : "failed";
        return await RecordAsync(db, ev.Id, callback.Id, at, code, outcome, cancellationToken);
    }

    private static async Task<object> PayloadAsync(DealowareDbContext db, EngineEvent ev, CancellationToken cancellationToken)
    {
        if (ev.Type == "deal" && ev.NegotiationId is { } negotiationId)
        {
            var deal = await db.DealRecords.AsNoTracking()
                .Where(d => d.NegotiationId == negotiationId)
                .Select(d => new { d.Body, d.Signature, d.KeyId })
                .FirstOrDefaultAsync(cancellationToken);
            return new
            {
                id = ev.Id,
                type = ev.Type,
                time = ev.CreatedAt,
                formatVersion = ev.Version,
                ev.NegotiationId,
                ev.OfferId,
                ev.ArtifactId,
                deal = deal?.Body,
                signature = deal?.Signature,
                keyId = deal?.KeyId
            };
        }

        return new
        {
            id = ev.Id,
            type = ev.Type,
            time = ev.CreatedAt,
            formatVersion = ev.Version,
            ev.NegotiationId,
            ev.OfferId,
            ev.ArtifactId,
            ev.Actor
        };
    }

    private static async Task<string> RecordAsync(
        DealowareDbContext db, Guid eventId, Guid callbackId, DateTimeOffset at, int? code, string outcome, CancellationToken cancellationToken)
    {
        db.DeliveryAttempts.Add(DeliveryAttempt.Record(eventId, callbackId, at, code, outcome));
        await db.SaveChangesAsync(cancellationToken);
        return outcome;
    }
}

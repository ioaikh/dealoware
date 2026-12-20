using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Infrastructure.Events;

/// <summary>T17 (E7.1): stages an event on the current transaction's context.</summary>
public static class EngineEventLog
{
    public static void Add(
        DealowareDbContext db,
        string type,
        DateTimeOffset now,
        string actor,
        Guid? negotiationId = null,
        Guid? offerId = null,
        Guid? artifactId = null)
        => db.EngineEvents.Add(EngineEvent.Record(type, now, actor, negotiationId, offerId, artifactId));
}

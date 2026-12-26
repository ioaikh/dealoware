using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Events;

/// <summary>T17 (E7.1): staging the events of a bulk move, in the order of its statements.</summary>
public static class EngineEventLogExtensions
{
    /// <summary>
    /// One <c>negotiation-expired</c> per expired ID (by the engine: the end time moved it), one
    /// <c>negotiation-closed</c> per closed ID with <paramref name="closedReason"/>, and one
    /// <c>negotiation-resumed</c> per resumed ID, the last two by <paramref name="actor"/>; the
    /// close by <paramref name="closedActor"/> instead when given (the reopen's pause-limit close
    /// is the engine's, as the pause-limit task's is).
    /// </summary>
    public static void StageMoved(
        this IEngineEventLog log,
        NegotiationsMoved moved,
        DateTimeOffset at,
        string actor,
        string closedReason,
        string? closedActor = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(moved);
        foreach (var id in moved.Expired)
            log.Stage(EngineEvent.Record(EngineEvent.NegotiationExpired, at, EngineEvent.ActorEngine, negotiationId: id));
        foreach (var id in moved.Closed)
            log.Stage(EngineEvent.Record(EngineEvent.NegotiationClosed, at, closedActor ?? actor, negotiationId: id, reason: closedReason));
        foreach (var id in moved.Resumed)
            log.Stage(EngineEvent.Record(EngineEvent.NegotiationResumed, at, actor, negotiationId: id));
    }

    /// <summary>A listing event (<c>listing-*</c>), sent to the owner only. T61: <paramref name="reason"/> for <c>listing-held</c> alone.</summary>
    public static void StageListing(this IEngineEventLog log, string type, Guid artifactId, DateTimeOffset at, string actor, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.Stage(EngineEvent.Record(type, at, actor, artifactId: artifactId, reason: reason));
    }
}

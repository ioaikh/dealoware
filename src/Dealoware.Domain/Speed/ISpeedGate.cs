namespace Dealoware.Domain.Speed;

/// <summary>T18 (E6.5): counts a call, or a negotiation start, in the shared database.</summary>
public interface ISpeedGate
{
    /// <summary>
    /// Counts this request against the caller's address and, when
    /// <paramref name="credential"/> is present, against that key.
    /// </summary>
    Task<SpeedDecision> TakeCallAsync(string? credential, string addressSubject, CancellationToken cancellationToken = default);

    /// <summary>Counts one negotiation start for the participant. A refused start is not counted.</summary>
    Task<SpeedDecision> TakeStartAsync(string participantSub, CancellationToken cancellationToken = default);

    /// <summary>T22 (E6.4): counts one doorway action for this participant in the current day.</summary>
    Task<SpeedDecision> TakeDoorwayAsync(string participantSub, int limit, CancellationToken cancellationToken = default);
}

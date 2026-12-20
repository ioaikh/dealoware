namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.1, E7.3): one fact recorded with the change that caused it.
/// The payload is ids only. A counterparty's contact is never stored here.
/// </summary>
public sealed class EngineEvent
{
    public const string TableName = "EngineEvents";

    public const int FormatVersion = 1;

    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public int Version { get; private set; } = FormatVersion;

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid? NegotiationId { get; private set; }

    public Guid? OfferId { get; private set; }

    public Guid? ArtifactId { get; private set; }

    public string Actor { get; private set; } = string.Empty;

    public int AttemptCount { get; private set; }

    public DateTimeOffset? NextAttemptAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public DateTimeOffset? ExhaustedAt { get; private set; }

    private EngineEvent() { }

    public static EngineEvent Record(
        string type,
        DateTimeOffset now,
        string actor,
        Guid? negotiationId = null,
        Guid? offerId = null,
        Guid? artifactId = null)
        => new()
        {
            Id = Guid.NewGuid(),
            Type = type,
            Version = FormatVersion,
            CreatedAt = now.ToUniversalTime(),
            Actor = actor,
            NegotiationId = negotiationId,
            OfferId = offerId,
            ArtifactId = artifactId,
            NextAttemptAt = now.ToUniversalTime()
        };

    public void MarkDelivered(DateTimeOffset now) => DeliveredAt = now.ToUniversalTime();

    public void MarkExhausted(DateTimeOffset now) => ExhaustedAt = now.ToUniversalTime();

    public void ScheduleRetry(DateTimeOffset next)
    {
        AttemptCount++;
        NextAttemptAt = next.ToUniversalTime();
    }
}

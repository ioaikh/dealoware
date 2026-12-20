namespace Dealoware.Domain.Events;

/// <summary>T17 (E7.2): one try at delivering one event to one address.</summary>
public sealed class DeliveryAttempt
{
    public const string TableName = "DeliveryAttempts";

    public Guid Id { get; private set; }

    public Guid EventId { get; private set; }

    public Guid CallbackId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public int? StatusCode { get; private set; }

    public string Outcome { get; private set; } = string.Empty;

    private DeliveryAttempt() { }

    public static DeliveryAttempt Record(Guid eventId, Guid callbackId, DateTimeOffset now, int? statusCode, string outcome)
        => new()
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            CallbackId = callbackId,
            At = now.ToUniversalTime(),
            StatusCode = statusCode,
            Outcome = outcome
        };
}

namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.2): one try of one delivery. The API's login may only read and add rows. No body or
/// header of the answer is kept.
/// </summary>
public sealed class DeliveryAttempt
{
    public const string TableName = "DeliveryAttempts";

    public const string Delivered = "delivered";
    public const string Failed = "failed";
    public const string Refused = "refused";
    public const string Timeout = "timeout";

    public const int MaxOutcomeLength = 20;

    public Guid Id { get; private set; }

    public Guid DeliveryId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public int? StatusCode { get; private set; }

    public string Outcome { get; private set; } = string.Empty;

    private DeliveryAttempt() { }

    public static DeliveryAttempt Record(Guid deliveryId, DateTimeOffset at, int? statusCode, string outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        return new DeliveryAttempt
        {
            Id = Guid.NewGuid(),
            DeliveryId = deliveryId,
            At = at.ToUniversalTime(),
            StatusCode = statusCode,
            Outcome = outcome
        };
    }
}

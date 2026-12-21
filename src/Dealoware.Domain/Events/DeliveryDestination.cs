namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.2): one destination's state across passes. Its row is written when the first delivery
/// to it is, at expansion. After a failure there (or an answer slower than
/// <see cref="EventDelivery.SlowAnswer"/>, a strike), no delivery to it is due before
/// <see cref="NextTryAt"/>, on the same steps as a delivery's retries
/// (<see cref="EventDelivery.RetryAfter"/>); a success in time resets it. So a dead or slow
/// destination with many order groups costs one try per step, not one try every round (task
/// document 2.5). <see cref="LastTriedAt"/> orders the destinations in a round: last tried
/// longest ago first.
/// </summary>
public sealed class DeliveryDestination
{
    public const string TableName = "DeliveryDestinations";

    public string Destination { get; private set; } = string.Empty;

    public int Failures { get; private set; }

    public DateTimeOffset? NextTryAt { get; private set; }

    public DateTimeOffset? LastTriedAt { get; private set; }

    private DeliveryDestination() { }

    /// <summary>A destination's row, written with its first delivery: no failure, never tried.</summary>
    public static DeliveryDestination New(string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return new DeliveryDestination { Destination = destination };
    }

    public static DeliveryDestination Failed(string destination, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return new DeliveryDestination
        {
            Destination = destination,
            Failures = 1,
            NextTryAt = now.ToUniversalTime() + EventDelivery.RetryAfter(1),
            LastTriedAt = now.ToUniversalTime()
        };
    }
}

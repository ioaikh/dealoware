namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.2): the pause of one destination across passes. After a failure there, no delivery to
/// it is due before <see cref="NextTryAt"/>, on the same steps as a delivery's retries
/// (<see cref="EventDelivery.RetryAfter"/>); a success resets it. So a dead destination with many
/// order groups costs one try per step, not one try every pass (task document 2.5).
/// </summary>
public sealed class DeliveryDestination
{
    public const string TableName = "DeliveryDestinations";

    public string Destination { get; private set; } = string.Empty;

    public int Failures { get; private set; }

    public DateTimeOffset? NextTryAt { get; private set; }

    private DeliveryDestination() { }

    public static DeliveryDestination Failed(string destination, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        return new DeliveryDestination
        {
            Destination = destination,
            Failures = 1,
            NextTryAt = now.ToUniversalTime() + EventDelivery.RetryAfter(1)
        };
    }
}

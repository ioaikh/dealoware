namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.2): one destination's state across passes. Its row is written when the first delivery
/// to it is, at expansion. After a failure there (or an answer slower than
/// <see cref="EventDelivery.SlowAnswer"/>, a strike), no delivery to it is due before
/// <see cref="NextTryAt"/>, on the same steps as a delivery's retries
/// (<see cref="EventDelivery.RetryAfter"/>). Only <see cref="FastAnswersToReset"/> successes in
/// time in a row reset it (re-check S1): a receiver that answers slowly and quickly by turns
/// keeps its strikes, and its pauses grow. So a dead or slow destination with many order groups
/// costs one try per step, not one try every round (task document 2.5). In a round, the
/// destinations with no strike in the last <see cref="StrikeKeptFor"/> go first, then those with
/// one (<see cref="LastStrikeAt"/>); within each, last tried longest ago first
/// (<see cref="LastTriedAt"/>).
/// </summary>
public sealed class DeliveryDestination
{
    public const string TableName = "DeliveryDestinations";

    /// <summary>Re-check S1: how many successes in time, in a row, clear a destination's strikes.</summary>
    public const int FastAnswersToReset = 3;

    /// <summary>Re-check S1: how long a strike puts a destination after the others in a round.</summary>
    public static readonly TimeSpan StrikeKeptFor = TimeSpan.FromHours(1);

    public string Destination { get; private set; } = string.Empty;

    public int Failures { get; private set; }

    public DateTimeOffset? NextTryAt { get; private set; }

    public DateTimeOffset? LastTriedAt { get; private set; }

    /// <summary>Successes in time since the last strike (re-check S1).</summary>
    public int FastInARow { get; private set; }

    /// <summary>The last failure or slow answer (re-check S1).</summary>
    public DateTimeOffset? LastStrikeAt { get; private set; }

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
            LastTriedAt = now.ToUniversalTime(),
            LastStrikeAt = now.ToUniversalTime()
        };
    }
}

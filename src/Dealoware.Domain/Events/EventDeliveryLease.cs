namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (S3): the delivery task's lease. One row, seeded by the migration (<see cref="RowId"/>):
/// the copy of the engine that holds it and when it lapses. Taken and renewed by one conditional
/// update; not an engine setting, so the operator's settings page never shows it.
/// </summary>
public sealed class EventDeliveryLease
{
    public const string TableName = "EventDeliveryLease";

    public const int RowId = 1;

    public const int MaxHolderLength = 64;

    /// <summary>How long a taken or renewed lease lasts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    public int Id { get; private set; }

    public string? Holder { get; private set; }

    public DateTimeOffset? LapsesAt { get; private set; }

    /// <summary>
    /// Owner's decision 2 (review A1): the Platform gets only the events recorded at or after
    /// this time. Null until the first pass of a copy with the Platform's address set, which
    /// sets it to the database's clock; never cleared, by a copy with the setting off or any other.
    /// </summary>
    public DateTimeOffset? PlatformDeliveriesFrom { get; private set; }

    private EventDeliveryLease() { }
}

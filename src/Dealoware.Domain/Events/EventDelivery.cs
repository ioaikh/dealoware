namespace Dealoware.Domain.Events;

/// <summary>
/// T17 (E7.2): one message on its way to one destination: the Platform, or one callback address.
/// The body is built and signed once, at expansion, and sent unchanged on every try. A delivery is
/// pending until it is delivered, given up (24 hours after its event) or dropped (its address
/// removed or no longer proved, or its recipient deleted).
/// </summary>
public sealed class EventDelivery
{
    public const string TableName = "EventDeliveries";

    public const string PlatformDestination = "platform";

    public const string CallbackDestinationPrefix = "callback:";

    public const int MaxOrderGroupLength = 40;
    public const int MaxRecipientLength = 200;
    public const int MaxDestinationLength = 60;
    public const int MaxSignatureLength = 128;
    public const int MaxKeyIdLength = 40;

    public const string UniqueIndexName = "IX_EventDeliveries_Event_Recipient_Destination";

    public Guid Id { get; private set; }

    /// <summary>The message's ID, the same for every destination of one recipient.</summary>
    public Guid MessageId { get; private set; }

    public Guid EventId { get; private set; }

    public long EventSequence { get; private set; }

    /// <summary><c>n:{negotiation}</c> or <c>l:{listing}</c>.</summary>
    public string OrderGroup { get; private set; } = string.Empty;

    public string RecipientSub { get; private set; } = string.Empty;

    /// <summary><see cref="PlatformDestination"/> or <c>callback:{id}</c>.</summary>
    public string Destination { get; private set; } = string.Empty;

    public Guid? CallbackId { get; private set; }

    public string Body { get; private set; } = string.Empty;

    public string Signature { get; private set; } = string.Empty;

    public string KeyId { get; private set; } = string.Empty;

    public int AttemptCount { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? LastTriedAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public DateTimeOffset? GaveUpAt { get; private set; }

    public DateTimeOffset? DroppedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Its event's time, copied at expansion, so the 24-hour line is read from the delivery's own
    /// row (and its partial index) in the give-up and in every round.
    /// </summary>
    public DateTimeOffset EventCreatedAt { get; private set; }

    private EventDelivery() { }

    public static string CallbackDestination(Guid callbackId) => CallbackDestinationPrefix + callbackId.ToString("D");

    public static EventDelivery Create(
        Guid messageId,
        EngineEvent engineEvent,
        string recipientSub,
        Guid? callbackId,
        string body,
        string signature,
        string keyId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(engineEvent);
        var at = now.ToUniversalTime();
        return new EventDelivery
        {
            Id = Guid.NewGuid(),
            MessageId = messageId,
            EventId = engineEvent.Id,
            EventSequence = engineEvent.Sequence,
            OrderGroup = engineEvent.OrderGroup,
            RecipientSub = recipientSub,
            Destination = callbackId is { } id ? CallbackDestination(id) : PlatformDestination,
            CallbackId = callbackId,
            Body = body,
            Signature = signature,
            KeyId = keyId,
            AttemptCount = 0,
            NextAttemptAt = at,
            CreatedAt = at,
            EventCreatedAt = engineEvent.CreatedAt.ToUniversalTime()
        };
    }

    public bool IsPending => DeliveredAt is null && GaveUpAt is null && DroppedAt is null;

    /// <summary>
    /// The wait after failed try <paramref name="tries"/> (1 or more): 1, 2, 4, 8, 16 minutes,
    /// then every 30 minutes (task document 2.5). The same steps pause a destination.
    /// </summary>
    public static TimeSpan RetryAfter(int tries) => tries switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(2),
        3 => TimeSpan.FromMinutes(4),
        4 => TimeSpan.FromMinutes(8),
        5 => TimeSpan.FromMinutes(16),
        _ => TimeSpan.FromMinutes(30)
    };

    /// <summary>No try once the event is older than this; pending deliveries are given up.</summary>
    public static readonly TimeSpan TryFor = TimeSpan.FromHours(24);

    /// <summary>
    /// Review B1: an answer slower than this, even a success, is a strike against its
    /// destination, which then pauses on the same steps as after a failure. A slow receiver
    /// costs one slow call per step, not one per round.
    /// </summary>
    public static readonly TimeSpan SlowAnswer = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The partial indexes' condition: a delivery still pending (not delivered, given up or
    /// dropped). The due, head and give-up queries read only these rows.
    /// </summary>
    public const string PendingFilter = "\"DeliveredAt\" IS NULL AND \"GaveUpAt\" IS NULL AND \"DroppedAt\" IS NULL";
}

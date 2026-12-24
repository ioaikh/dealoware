using Dealoware.Infrastructure.Events;

namespace Dealoware.Api.Events;

/// <summary>T17: the services of events, callbacks and outbound calls.</summary>
public static class EventServices
{
    public static IServiceCollection AddEventServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(AddressRuleSettings.From(key => configuration[key]));
        services.AddSingleton<IHostResolver, DnsHostResolver>();
        services.AddSingleton<IOutboundSender, PinnedHttpsSender>();
        services.AddSingleton<CallbackChallengeGate>();
        services.AddSingleton<CallbackAddGate>();
        // T25f: the lease reads the Platform's address (EventDeliverySettings, registered by Program).
        services.AddSingleton<DeliveryLease>();
        services.AddScoped<EventDeliveryPass>();
        services.AddHostedService<EventDeliveryService>();
        return services;
    }
}

/// <summary>
/// T17 (task document 2.4, question 2): the Platform's address, a deployment setting. Empty
/// means off: no Platform deliveries are written. At start only its form is checked (no name
/// lookup on the start path), Dealoware's own names allowed; a bad form stops the start.
/// </summary>
public sealed record EventDeliverySettings(string? PlatformUrl, string? PlatformHost)
{
    public const string PlatformUrlSetting = "DEALOWARE_EVENTS_PLATFORM_URL";

    public const string BadPlatformUrl =
        "DEALOWARE_EVENTS_PLATFORM_URL must be empty or an https address on port 443 with a host name.";

    public static readonly EventDeliverySettings Off = new(null, null);

    /// <exception cref="InvalidOperationException">The address is set and of the wrong form.</exception>
    public static EventDeliverySettings From(Func<string, string?> read, IReadOnlyCollection<string> refusedHosts)
    {
        ArgumentNullException.ThrowIfNull(read);
        var url = read(PlatformUrlSetting);
        if (string.IsNullOrWhiteSpace(url))
            return Off;
        var form = Dealoware.Domain.Events.AddressRule.CheckForm(url.Trim(), refusedHosts, ownNamesAllowed: true);
        if (!form.IsAllowed)
            throw new InvalidOperationException(BadPlatformUrl);
        return new EventDeliverySettings(form.Url!.AbsoluteUri, form.Host);
    }
}

/// <summary>
/// T17 (task document 2.7): at most <see cref="MostAtOnce"/> challenge calls at once on one copy
/// of the engine. Over that the caller gets 503 and nothing is counted.
/// </summary>
public sealed class CallbackChallengeGate : CallGate
{
    public const int MostAtOnce = 4;

    public CallbackChallengeGate() : base(MostAtOnce) { }
}

/// <summary>
/// T17 (task document 2.7, re-check S2): at most <see cref="MostAtOnce"/> adds' lookups at once
/// on one copy of the engine. Over that the caller gets 503 and nothing is counted.
/// </summary>
public sealed class CallbackAddGate : CallGate
{
    public const int MostAtOnce = 4;

    public CallbackAddGate() : base(MostAtOnce) { }
}

/// <summary>A fixed number of slots on one copy of the engine, taken without waiting.</summary>
public abstract class CallGate : IDisposable
{
    private readonly SemaphoreSlim _slots;

    protected CallGate(int slots) => _slots = new SemaphoreSlim(slots, slots);

    /// <summary>A slot, or null when all are taken. Disposing the slot gives it back.</summary>
    public IDisposable? TryEnter() => _slots.Wait(0) ? new Slot(_slots) : null;

    public void Dispose() => _slots.Dispose();

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                slots.Release();
        }
    }
}

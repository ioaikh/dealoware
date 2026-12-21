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
        return services;
    }
}

/// <summary>
/// T17 (task document 2.7): at most <see cref="MostAtOnce"/> challenge calls at once on one copy
/// of the engine. Over that the caller gets 503 and nothing is counted.
/// </summary>
public sealed class CallbackChallengeGate : IDisposable
{
    public const int MostAtOnce = 4;

    private readonly SemaphoreSlim _slots = new(MostAtOnce, MostAtOnce);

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

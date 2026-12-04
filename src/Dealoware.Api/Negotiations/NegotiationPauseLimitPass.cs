using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T13 (spec §9.2, points 3, 4 and 6): one pass of the pause-limit task.
/// </summary>
public static class NegotiationPauseLimitPass
{
    /// <summary>The most due negotiations one read takes (spec §9.2, point 3).</summary>
    public const int ReadSize = 100;

    public static Task<NegotiationPauseLimitResult> RunAsync(
        DealowareDbContext db,
        DateTimeOffset now,
        Action<Exception>? negotiationFault = null,
        CancellationToken cancellationToken = default)
        => throw new NotImplementedException("T13b: the pass is built after its tests.");
}

/// <summary>What one pass did: how many negotiations it ended, and how many faulted.</summary>
public sealed record NegotiationPauseLimitResult(int Ended, int Failed);

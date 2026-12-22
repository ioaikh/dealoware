using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Speed;

/// <summary>How many rows one clean-up pass deleted.</summary>
public sealed record SpeedCleanupResult(int Counters, int IssuedTokens, int Passes = 0);

/// <summary>
/// T18 (task document §2.4): the clean-up of the speed counters and the issued-token records, and
/// (T20) the pass records.
/// Counters whose window started more than <see cref="CounterAge"/> ago, and token records that
/// expired more than <see cref="TokenAge"/> ago, are deleted <see cref="Batch"/> at a time with
/// EF Core's <c>ExecuteDeleteAsync</c>, repeated until none is left. The delete's own condition
/// names the old window, so a counter a request has just moved into the current window is not
/// deleted (on PostgreSQL the condition is checked again on the row's newest version); a request
/// that finds its counter gone inserts it again at 1.
/// </summary>
public static class SpeedCleanup
{
    public static readonly TimeSpan CounterAge = TimeSpan.FromHours(2);

    public static readonly TimeSpan TokenAge = TimeSpan.FromHours(1);

    public const int Batch = 5000;

    /// <summary>
    /// The age past which a counter is deleted: <see cref="CounterAge"/>, or twice the longest
    /// window configured if that is longer (review fix N4), so a counter is never deleted while
    /// its window still runs.
    /// </summary>
    public static TimeSpan CounterAgeFor(int longestWindowSeconds)
        => TimeSpan.FromSeconds(Math.Max(CounterAge.TotalSeconds, 2.0 * Math.Max(0, longestWindowSeconds)));

    public static async Task<SpeedCleanupResult> RunOnceAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken, int longestWindowSeconds = 0)
    {
        var counterCutoff = now - CounterAgeFor(longestWindowSeconds);
        var counters = 0;
        while (true)
        {
            var deleted = await db.SpeedWindows
                .Where(w => w.WindowStartedAt < counterCutoff
                            && db.SpeedWindows.Where(o => o.WindowStartedAt < counterCutoff).Take(Batch)
                                .Any(o => o.Kind == w.Kind && o.Subject == w.Subject))
                .ExecuteDeleteAsync(cancellationToken);
            counters += deleted;
            if (deleted < Batch)
                break;
        }

        var tokenCutoff = now - TokenAge;
        var tokens = 0;
        while (true)
        {
            var deleted = await db.IssuedTokens
                .Where(t => t.ExpiresAt < tokenCutoff
                            && db.IssuedTokens.Where(o => o.ExpiresAt < tokenCutoff).Take(Batch).Any(o => o.Jti == t.Jti))
                .ExecuteDeleteAsync(cancellationToken);
            tokens += deleted;
            if (deleted < Batch)
                break;
        }

        // T20 (task document 2.6, 2.10): the pass records, an hour after their pass expired, as the
        // token records.
        var passes = 0;
        while (true)
        {
            var deleted = await db.PlatformPasses
                .Where(p => p.ExpiresAt < tokenCutoff
                            && db.PlatformPasses.Where(o => o.ExpiresAt < tokenCutoff).Take(Batch).Any(o => o.Jti == p.Jti))
                .ExecuteDeleteAsync(cancellationToken);
            passes += deleted;
            if (deleted < Batch)
                break;
        }

        return new SpeedCleanupResult(counters, tokens, passes);
    }
}

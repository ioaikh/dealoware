using System.Security.Cryptography;
using System.Text;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Speed;

/// <summary>
/// T18 (E6.5): a fixed window per subject, incremented in the database so two
/// copies of the engine share one count. Modelled on the reset-link counter.
/// </summary>
public sealed class SpeedGate : ISpeedGate
{
    private readonly DealowareDbContext _db;

    public SpeedGate(DealowareDbContext db) => _db = db;

    public async Task<SpeedDecision> TakeCallAsync(string? credential, string addressSubject, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var addressLimit = SpeedLimit.From(await SettingAsync(SpeedLimit.AddressPerMinuteKey, cancellationToken), SpeedLimit.AddressPerMinuteDefault);
        var address = await TakeAsync(addressSubject, SpeedWindow.AddressKind, now, SpeedLimit.CallWindow, addressLimit, cancellationToken);
        if (string.IsNullOrWhiteSpace(credential))
            return address;

        var keyLimit = SpeedLimit.From(await SettingAsync(SpeedLimit.KeyPerMinuteKey, cancellationToken), SpeedLimit.KeyPerMinuteDefault);
        var key = await TakeAsync(Hash(credential), SpeedWindow.KeyKind, now, SpeedLimit.CallWindow, keyLimit, cancellationToken);
        if (address.Allowed && key.Allowed)
            return SpeedDecision.Allow();
        if (!address.Allowed && !key.Allowed)
            return new SpeedDecision(false, Math.Max(address.RetryAfterSeconds, key.RetryAfterSeconds));
        return address.Allowed ? key : address;
    }

    public Task<SpeedDecision> TakeDoorwayAsync(string participantSub, int limit, CancellationToken cancellationToken = default)
        => TakeAsync(Hash(participantSub), "doorway", DateTimeOffset.UtcNow, SpeedLimit.StartWindow, limit, cancellationToken);

    public async Task<SpeedDecision> TakeStartAsync(string participantSub, CancellationToken cancellationToken = default)
    {
        var limit = SpeedLimit.From(await SettingAsync(SpeedLimit.StartsPerDayKey, cancellationToken), SpeedLimit.StartsPerDayDefault);
        return await TakeAsync(Hash(participantSub), SpeedWindow.StartsKind, DateTimeOffset.UtcNow, SpeedLimit.StartWindow, limit, cancellationToken);
    }

    private async Task<string?> SettingAsync(string key, CancellationToken cancellationToken)
        => await _db.EngineSettings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<SpeedDecision> TakeAsync(
        string subject, string kind, DateTimeOffset now, TimeSpan window, int limit, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var row = await _db.SpeedWindows.AsNoTracking()
                .FirstOrDefaultAsync(w => w.Subject == subject && w.Kind == kind, cancellationToken);

            if (row is null)
            {
                try
                {
                    _db.SpeedWindows.Add(SpeedWindow.Open(subject, kind, now));
                    await _db.SaveChangesAsync(cancellationToken);
                    Detach();
                    return SpeedDecision.Allow();
                }
                catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
                {
                    Detach();
                    continue;
                }
            }

            if (now >= row.WindowStartedAt + window)
            {
                var reset = await _db.SpeedWindows
                    .Where(w => w.Subject == subject && w.Kind == kind && w.WindowStartedAt == row.WindowStartedAt)
                    .ExecuteUpdateAsync(
                        s => s
                            .SetProperty(w => w.Count, 1)
                            .SetProperty(w => w.WindowStartedAt, now),
                        cancellationToken);
                if (reset == 1)
                    return SpeedDecision.Allow();
                continue;
            }

            if (row.Count >= limit)
                return SpeedDecision.Deny(now, row.WindowStartedAt, window);

            var updated = await _db.SpeedWindows
                .Where(w => w.Subject == subject && w.Kind == kind && w.WindowStartedAt == row.WindowStartedAt && w.Count < limit)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.Count, w => w.Count + 1), cancellationToken);
            if (updated == 1)
                return SpeedDecision.Allow();
        }

        return SpeedDecision.Deny(now, now, window);
    }

    private void Detach()
    {
        foreach (var entry in _db.ChangeTracker.Entries<SpeedWindow>().ToList())
            entry.State = EntityState.Detached;
    }

    private static string Hash(string value)
        => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

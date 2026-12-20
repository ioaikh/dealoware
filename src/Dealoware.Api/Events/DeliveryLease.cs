using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Events;

/// <summary>
/// T17 (S3): one database row so normally one copy of the service delivers.
/// A holder renews it at the start of each pass. Another copy takes it only
/// after five minutes without a renewal.
/// </summary>
public static class DeliveryLease
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(5);

    private static readonly string Holder = Guid.NewGuid().ToString("N");

    public static async Task<bool> TryAcquireAsync(DealowareDbContext db, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        var value = $"{Holder}|{at.Add(Length):O}";
        var cutoff = at.Subtract(Length);
        var taken = await db.EngineSettings
            .Where(s => s.Id == EngineSetting.EventDeliveryLeaseId
                        && (s.Value.StartsWith(Holder + "|") || s.UpdatedAt == null || s.UpdatedAt < cutoff))
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(x => x.Value, value)
                    .SetProperty(x => x.Version, x => x.Version + 1)
                    .SetProperty(x => x.UpdatedAt, at),
                cancellationToken);
        if (taken == 1)
            return true;

        if (await db.EngineSettings.AnyAsync(s => s.Id == EngineSetting.EventDeliveryLeaseId, cancellationToken))
            return false;

        db.EngineSettings.Add(EngineSetting.Create(
            EngineSetting.EventDeliveryLeaseId, EngineSetting.EventDeliveryLeaseKey, value, at));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
        {
            foreach (var entry in db.ChangeTracker.Entries<EngineSetting>().Where(e => e.State == EntityState.Added).ToList())
                entry.State = EntityState.Detached;
            return false;
        }
    }
}

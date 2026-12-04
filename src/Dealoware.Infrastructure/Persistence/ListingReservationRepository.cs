using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T13 (spec §5): the reservations of listings, in the engine's context.</summary>
public sealed class ListingReservationRepository : IListingReservationRepository
{
    private readonly DealowareDbContext _context;

    public ListingReservationRepository(DealowareDbContext context)
    {
        _context = context;
    }

    /// <remarks>
    /// Two saves, so the statements run in the order of spec §4.3, step 5.3, whatever order
    /// EF gives one save's commands: the listing's move first (its tracked copy, changed by
    /// the caller), then the reservation. Both inside the caller's transaction.
    /// </remarks>
    public async Task HoldAsync(ListingReservation reservation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        if (_context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A reservation is held only inside the accept's transaction.");

        await _context.SaveChangesAsync(cancellationToken);
        _context.ListingReservations.Add(reservation);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public Task<int> ReleaseHoldingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = now.ToUniversalTime();
        return _context.ListingReservations
            .Where(r => r.ArtifactId == artifactId && r.ReleasedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleasedAt, at), cancellationToken);
    }
}

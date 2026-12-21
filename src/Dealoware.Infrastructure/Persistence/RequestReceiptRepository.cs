using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T16 (E3.4): the receipts of deal actions sent with an <c>Idempotency-Key</c>.</summary>
public sealed class RequestReceiptRepository : IRequestReceiptRepository
{
    private readonly DealowareDbContext _db;

    public RequestReceiptRepository(DealowareDbContext db) => _db = db;

    public Task<RequestReceipt?> FindAsync(string callerSub, string key, CancellationToken cancellationToken = default)
        => _db.RequestReceipts.AsNoTracking()
            .FirstOrDefaultAsync(r => r.CallerSub == callerSub && r.Key == key, cancellationToken);

    public async Task ClaimAsync(RequestReceipt claim, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claim);
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A receipt is claimed inside the action's transaction.");

        _db.RequestReceipts.Add(claim);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> StillVisibleAsync(RequestReceipt receipt, string callerSub, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.NegotiationId is { } negotiationId
            && !await _db.Negotiations.AsNoTracking().AnyAsync(
                n => n.Id == negotiationId
                     && n.DeletedAt == null
                     && (n.PartyAParticipantId == callerSub || n.PartyBParticipantId == callerSub),
                cancellationToken))
        {
            return false;
        }

        return receipt.OfferId is not { } offerId
               || await _db.Offers.AsNoTracking().AnyAsync(o => o.Id == offerId && o.DeletedAt == null, cancellationToken);
    }
}

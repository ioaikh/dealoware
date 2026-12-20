using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

public sealed class RequestReceiptRepository : IRequestReceiptRepository
{
    private readonly DealowareDbContext _db;

    public RequestReceiptRepository(DealowareDbContext db) => _db = db;

    public Task<RequestReceipt?> FindAsync(string callerSub, string key, CancellationToken cancellationToken = default)
        => _db.RequestReceipts.AsNoTracking()
            .FirstOrDefaultAsync(r => r.CallerSub == callerSub && r.Key == key, cancellationToken);

    public void Stage(RequestReceipt receipt) => _db.RequestReceipts.Add(receipt);

    public Task SaveAsync(CancellationToken cancellationToken = default)
        => _db.SaveChangesAsync(cancellationToken);
}

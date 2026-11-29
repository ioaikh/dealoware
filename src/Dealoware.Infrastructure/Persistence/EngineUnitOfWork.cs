namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// One transaction for an engine write (T10 spec §11): begin, run, save,
/// commit; or roll back, with nothing of the write kept.
/// </summary>
public interface IEngineUnitOfWork
{
    /// <summary>
    /// Runs <paramref name="writeAsync"/> inside one transaction. When it
    /// returns true, the context's changes are saved and the transaction
    /// commits. When it returns false (a claim matched nothing) or throws,
    /// the transaction rolls back and the context forgets every change it
    /// was tracking. Returns what <paramref name="writeAsync"/> returned.
    /// </summary>
    Task<bool> ExecuteAsync(
        Func<CancellationToken, Task<bool>> writeAsync,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// The engine's write transaction, in PostgreSQL's default isolation, read
/// committed, as the admin unit of work uses (spec §11.4). Modelled on
/// <c>AdminAuditUnitOfWork</c>, without audit rows. A claim made inside it
/// holds its row until the commit or the roll back.
/// </summary>
public sealed class EngineUnitOfWork : IEngineUnitOfWork
{
    private readonly DealowareDbContext _db;

    public EngineUnitOfWork(DealowareDbContext db)
    {
        _db = db;
    }

    public async Task<bool> ExecuteAsync(
        Func<CancellationToken, Task<bool>> writeAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writeAsync);

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await writeAsync(cancellationToken).ConfigureAwait(false))
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
        catch
        {
            // Forget the changes first, then roll back without the request's
            // token. A failed rollback (a broken connection, an aborted
            // request) must not replace the original error, which the 409
            // middleware matches on; disposing the transaction rolls back too.
            _db.ChangeTracker.Clear();
            try
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Keep the original error.
            }

            throw;
        }

        _db.ChangeTracker.Clear();
        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return false;
    }
}

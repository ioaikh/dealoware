using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T17: a transaction that takes no lock until its first write. On PostgreSQL that is any
/// transaction. On SQLite a plain begin takes the database's write lock at once, so a path that
/// used to save on its own (the expiry on read) and now saves twice in one transaction begins it
/// deferred: another writer can still go first until this one writes, as before.
/// </summary>
public sealed class LateTransaction : IAsyncDisposable
{
    private readonly DealowareDbContext _db;
    private readonly IDbContextTransaction _transaction;
    private readonly SqliteTransaction? _sqlite;
    private readonly bool _opened;

    private LateTransaction(DealowareDbContext db, IDbContextTransaction transaction, SqliteTransaction? sqlite, bool opened)
    {
        _db = db;
        _transaction = transaction;
        _sqlite = sqlite;
        _opened = opened;
    }

    public static async Task<LateTransaction> BeginAsync(DealowareDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!db.Database.IsSqlite())
            return new LateTransaction(db, await db.Database.BeginTransactionAsync(cancellationToken), null, opened: false);

        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var opened = false;
        if (connection.State != ConnectionState.Open)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
            opened = true;
        }

        var sqlite = connection.BeginTransaction(deferred: true);
        var transaction = await db.Database.UseTransactionAsync(sqlite, cancellationToken);
        return new LateTransaction(db, transaction!, sqlite, opened);
    }

    public Task CommitAsync(CancellationToken cancellationToken) => _transaction.CommitAsync(cancellationToken);

    public async Task RollbackAsync()
    {
        try
        {
            await _transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // Keep the caller's error; disposing rolls back what is left.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        if (_sqlite is not null)
            await _sqlite.DisposeAsync();
        if (_opened)
            await _db.Database.CloseConnectionAsync();
    }
}

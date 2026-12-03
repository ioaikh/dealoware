using Microsoft.Data.Sqlite;
using Npgsql;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// Classifies database faults by provider error code, never by message text, but for
/// SQLite's naming of a unique index's columns, which it gives only in its message
/// (<see cref="IsUniqueViolationOfIndex"/>).
/// </summary>
public static class DatabaseErrors
{
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintUnique = 2067;

    /// <summary>
    /// True only for a unique or primary-key violation: PostgreSQL SQLSTATE
    /// 23505, SQLite SQLITE_CONSTRAINT_UNIQUE / SQLITE_CONSTRAINT_PRIMARYKEY.
    /// Any other fault (other constraints, deadlocks, lost connections) is false.
    /// </summary>
    public static bool IsUniqueViolation(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return true;
            }

            if (current is SqliteException
                {
                    SqliteErrorCode: SqliteConstraint,
                    SqliteExtendedErrorCode: SqliteConstraintPrimaryKey or SqliteConstraintUnique
                })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// T13 (spec §4.3): true only for a unique violation of the one index named. PostgreSQL
    /// names it: matched by <see cref="PostgresException.ConstraintName"/>. SQLite does not name
    /// the index; its message names the table and the columns, which are matched exactly
    /// (<paramref name="sqliteTableAndColumns"/>, as <c>Table.Column</c>), after its unique
    /// code. Every other unique violation, and every other fault, is false: this never widens
    /// <see cref="IsUniqueViolation"/>.
    /// </summary>
    public static bool IsUniqueViolationOfIndex(Exception exception, string indexName, string sqliteTableAndColumns)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
                return string.Equals(postgres.ConstraintName, indexName, StringComparison.Ordinal);

            if (current is SqliteException { SqliteErrorCode: SqliteConstraint, SqliteExtendedErrorCode: SqliteConstraintUnique } sqlite)
                return SqliteUniqueColumns(sqlite.Message) == sqliteTableAndColumns;
        }

        return false;
    }

    /// <summary>The columns of SQLite's unique-violation message: <c>... UNIQUE constraint failed: T.a, T.b'.</c></summary>
    private static string? SqliteUniqueColumns(string message)
    {
        const string Lead = "UNIQUE constraint failed: ";
        var start = message.IndexOf(Lead, StringComparison.Ordinal);
        if (start < 0)
            return null;

        var rest = message[(start + Lead.Length)..];
        var end = rest.IndexOf('\'');
        return (end < 0 ? rest : rest[..end]).TrimEnd('.', ' ');
    }

    /// <summary>
    /// True only when PostgreSQL stopped a transaction because it collided
    /// with another one: SQLSTATE 40P01 (deadlock detected) or 40001
    /// (serialization failure). The transaction is rolled back; nothing of it
    /// is stored, and the same request can be made again.
    /// </summary>
    public static bool IsTransactionCollision(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException
                {
                    SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure
                })
            {
                return true;
            }
        }

        return false;
    }
}

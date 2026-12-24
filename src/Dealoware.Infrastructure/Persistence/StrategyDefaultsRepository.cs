using System.Data.Common;
using System.Globalization;
using Dealoware.Domain.Strategies;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T62 (task document 2.8, 2.14, 2.15, 3.6): the profile defaults. The caller's row is found from
/// its sub through <c>Participants.Sub</c> in the statement itself (never by parsing the sub), and
/// keyed by the participant's row. Every write is one <c>INSERT … SELECT … ON CONFLICT
/// ("ParticipantId") DO UPDATE</c> statement, which PostgreSQL and SQLite (3.24 and later) both
/// take: a first save racing another never meets a key violation, and on PostgreSQL a write that
/// meets a row another transaction holds waits for it and updates the row as committed. The
/// values go as typed parameters (PostgreSQL) or as the model stores them (SQLite: times as the
/// sortable UTC text, decimals as text). The row's insert stores version 1, so a person with no
/// row (version 0 in the answer) is told from one with a row; each update moves the version by one.
/// </summary>
public sealed class StrategyDefaultsRepository : IStrategyDefaultsRepository
{
    private const string Table = "\"ParticipantStrategyDefaults\"";

    private const string Columns =
        "(\"ParticipantId\", \"EndsAfterMinutes\", \"LowestValue\", \"HighestValue\", \"Currency\", \"NoLimit\", \"Version\", \"CreatedAt\", \"UpdatedAt\")";

    /// <summary>The caller's participant row, active and not deleted, as the row's key.</summary>
    private const string FromCaller =
        "SELECT p.\"Id\", @end, @low, @high, @cur, @bits, 1, @now, @now FROM \"Participants\" AS p "
        + "WHERE p.\"Sub\" = @sub AND p.\"IsActive\" = TRUE AND p.\"DeletedAt\" IS NULL";

    private readonly DealowareDbContext _db;

    public StrategyDefaultsRepository(DealowareDbContext db)
    {
        _db = db;
    }

    public Task<ParticipantStrategyDefaults?> GetAsync(string sub, CancellationToken cancellationToken = default)
        => (from d in _db.ParticipantStrategyDefaults.AsNoTracking()
            join p in _db.Participants.AsNoTracking() on d.ParticipantId equals p.Id
            where p.Sub == sub
            select d).FirstOrDefaultAsync(cancellationToken);

    public Task<int> SaveAsync(string sub, ParameterDefaults values, ParameterColumns columns, uint readVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (columns == ParameterColumns.None)
            return Task.FromResult(0);

        var bits = 0;
        var sets = new List<string>();
        if (columns.HasFlag(ParameterColumns.EndTime))
        {
            sets.Add("\"EndsAfterMinutes\" = excluded.\"EndsAfterMinutes\"");
            bits |= StrategyParameters.EndTimeBit;
        }

        if (columns.HasFlag(ParameterColumns.LowestValue))
        {
            sets.Add("\"LowestValue\" = excluded.\"LowestValue\"");
            bits |= StrategyParameters.LowestValueBit;
        }

        if (columns.HasFlag(ParameterColumns.HighestValue))
        {
            sets.Add("\"HighestValue\" = excluded.\"HighestValue\"");
            bits |= StrategyParameters.HighestValueBit;
        }

        if (columns.HasFlag(ParameterColumns.Currency))
            sets.Add("\"Currency\" = excluded.\"Currency\"");

        // Only the columns saved and their bits: NoLimit = (NoLimit & ~mask) | bits.
        sets.Add($"\"NoLimit\" = ({Table}.\"NoLimit\" & @keep) | excluded.\"NoLimit\"");
        sets.Add($"\"Version\" = {Table}.\"Version\" + 1");
        sets.Add("\"UpdatedAt\" = excluded.\"UpdatedAt\"");

        // Only while the row is the one read: version 0 (none read) inserts only while there is
        // none, and a row inserted since conflicts and fails the version check (no row is ever at
        // version 0); a version read updates only that version.
        var sql = $"INSERT INTO {Table} {Columns} {FromCaller} "
                  + $"AND (@read = 0 OR EXISTS (SELECT 1 FROM {Table} AS d WHERE d.\"ParticipantId\" = p.\"Id\")) "
                  + $"ON CONFLICT (\"ParticipantId\") DO UPDATE SET {string.Join(", ", sets)} "
                  + $"WHERE {Table}.\"Version\" = @read";
        var saved = new ParameterDefaults(
            columns.HasFlag(ParameterColumns.EndTime) ? values.EndsAfterMinutes : null,
            columns.HasFlag(ParameterColumns.LowestValue) ? values.LowestValue : null,
            columns.HasFlag(ParameterColumns.HighestValue) ? values.HighestValue : null,
            columns.HasFlag(ParameterColumns.Currency) ? values.Currency : null,
            values.NoLimit & bits);
        var parameters = ValueParameters(sub, saved, now);
        parameters.Add(Integer("keep", ~bits));
        parameters.Add(BigInt("read", readVersion));
        return SaveLastAsync(sql, parameters, cancellationToken);
    }

    /// <summary>
    /// Task document 2.8: the defaults row is written last in an assignment, after the copy rows:
    /// the copies (and, at the start, the negotiation) the unit of work tracks are written first,
    /// in the same transaction, so the order holds on the wire, not only in the code.
    /// </summary>
    private async Task<int> SaveLastAsync(string sql, List<DbParameter> parameters, CancellationToken cancellationToken)
    {
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await _db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken).ConfigureAwait(false);
    }

    public Task<int> ReplaceAsync(string sub, ParameterDefaults values, uint? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);

        // With a version: a person with no row is at version 0, so the insert runs only for 0, or
        // when a row exists (then the update's own check decides).
        var sql = $"INSERT INTO {Table} {Columns} {FromCaller} "
                  + $"AND (@expected IS NULL OR @expected = 0 OR EXISTS (SELECT 1 FROM {Table} AS d WHERE d.\"ParticipantId\" = p.\"Id\")) "
                  + "ON CONFLICT (\"ParticipantId\") DO UPDATE SET "
                  + "\"EndsAfterMinutes\" = excluded.\"EndsAfterMinutes\", \"LowestValue\" = excluded.\"LowestValue\", "
                  + "\"HighestValue\" = excluded.\"HighestValue\", \"Currency\" = excluded.\"Currency\", \"NoLimit\" = excluded.\"NoLimit\", "
                  + $"\"Version\" = {Table}.\"Version\" + 1, \"UpdatedAt\" = excluded.\"UpdatedAt\" "
                  + $"WHERE @expected IS NULL OR {Table}.\"Version\" = @expected";
        var parameters = ValueParameters(sub, values with { NoLimit = values.NoLimit & StrategyParameters.AllBits }, now);
        parameters.Add(BigInt("expected", expectedVersion is { } v ? v : null));
        return _db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken);
    }

    public Task<bool> IsActiveAsync(string sub, CancellationToken cancellationToken = default)
        => _db.Participants.AsNoTracking().AnyAsync(p => p.Sub == sub && p.IsActive && p.DeletedAt == null, cancellationToken);

    private bool Postgres => _db.Database.IsNpgsql();

    private List<DbParameter> ValueParameters(string sub, ParameterDefaults values, DateTimeOffset now)
    {
        var at = StrategyRules.ToStoredInstant(now);
        return
        [
            Text("sub", sub),
            Integer("end", values.EndsAfterMinutes),
            Decimal("low", values.LowestValue),
            Decimal("high", values.HighestValue),
            Text("cur", values.Currency),
            Integer("bits", values.NoLimit),
            Postgres
                ? new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = at.UtcDateTime }
                : new SqliteParameter("now", at.ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture)),
        ];
    }

    private DbParameter Text(string name, string? value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value }
            : new SqliteParameter(name, (object?)value ?? DBNull.Value);

    private DbParameter Integer(string name, int? value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = (object?)value ?? DBNull.Value }
            : new SqliteParameter(name, (object?)value ?? DBNull.Value);

    private DbParameter BigInt(string name, long? value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = (object?)value ?? DBNull.Value }
            : new SqliteParameter(name, (object?)value ?? DBNull.Value);

    private DbParameter Decimal(string name, decimal? value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Numeric) { Value = (object?)value ?? DBNull.Value }
            : new SqliteParameter(name, (object?)value ?? DBNull.Value);
}

using System.Data.Common;
using System.Globalization;
using Dealoware.Domain.Strategies;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T63b (task document 2.6, 2.7, 2.15, 3.6): a person's own default choices, one row per
/// participant, found from the caller's sub through <c>Participants.Sub</c> in the statement
/// itself and keyed by the participant's row. The mark and the goal are each one
/// <c>INSERT … SELECT … ON CONFLICT ("ParticipantId") DO UPDATE</c> statement that sets only its
/// own column, as T62's profile defaults are written (<see cref="StrategyDefaultsRepository"/>):
/// on PostgreSQL a write that meets a row another transaction holds waits for it and updates the
/// row as committed. The unmark is a conditional update where the row names that original. The
/// values go as typed parameters (PostgreSQL) or as the model stores them (SQLite: IDs as upper
/// case text, times as the sortable UTC text).
/// </summary>
public sealed class DefaultChoicesRepository : IDefaultChoicesRepository
{
    private const string Table = "\"ParticipantDefaultChoices\"";

    private const string Columns = "(\"ParticipantId\", \"DefaultStrategyId\", \"Goal\", \"CreatedAt\", \"UpdatedAt\")";

    /// <summary>The caller's participant row, active and not deleted, as the row's key.</summary>
    private const string FromCaller =
        "FROM \"Participants\" AS p WHERE p.\"Sub\" = @sub AND p.\"IsActive\" = TRUE AND p.\"DeletedAt\" IS NULL";

    private readonly DealowareDbContext _db;

    public DefaultChoicesRepository(DealowareDbContext db)
    {
        _db = db;
    }

    public Task<ParticipantDefaultChoices?> GetAsync(string sub, CancellationToken cancellationToken = default)
        => (from c in _db.ParticipantDefaultChoices.AsNoTracking()
            join p in _db.Participants.AsNoTracking() on c.ParticipantId equals p.Id
            where p.Sub == sub
            select c).FirstOrDefaultAsync(cancellationToken);

    public Task<int> MarkAsync(string sub, Guid strategyId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var sql = $"INSERT INTO {Table} {Columns} SELECT p.\"Id\", @strategy, NULL, @now, @now {FromCaller} "
                  + "ON CONFLICT (\"ParticipantId\") DO UPDATE SET "
                  + "\"DefaultStrategyId\" = excluded.\"DefaultStrategyId\", \"UpdatedAt\" = excluded.\"UpdatedAt\"";
        return _db.Database.ExecuteSqlRawAsync(sql, [Text("sub", sub), Id("strategy", strategyId), Time("now", now)], cancellationToken);
    }

    public Task<int> UnmarkAsync(string sub, Guid strategyId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var at = StrategyRules.ToStoredInstant(now);
        return _db.ParticipantDefaultChoices
            .Where(c => c.DefaultStrategyId == strategyId
                        && _db.Participants.Any(p => p.Id == c.ParticipantId && p.Sub == sub))
            .ExecuteUpdateAsync(set => set
                .SetProperty(c => c.DefaultStrategyId, (Guid?)null)
                .SetProperty(c => c.UpdatedAt, at),
                cancellationToken);
    }

    public Task<int> SetGoalAsync(string sub, string? goal, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var sql = $"INSERT INTO {Table} {Columns} SELECT p.\"Id\", NULL, @goal, @now, @now {FromCaller} "
                  + "ON CONFLICT (\"ParticipantId\") DO UPDATE SET "
                  + "\"Goal\" = excluded.\"Goal\", \"UpdatedAt\" = excluded.\"UpdatedAt\"";
        return _db.Database.ExecuteSqlRawAsync(sql, [Text("sub", sub), Text("goal", goal), Time("now", now)], cancellationToken);
    }

    public Task<Strategy?> GetMarkedOriginalAsync(string sub, CancellationToken cancellationToken = default)
        => (from c in _db.ParticipantDefaultChoices.AsNoTracking()
            join p in _db.Participants.AsNoTracking() on c.ParticipantId equals p.Id
            join s in _db.Strategies.AsNoTracking() on c.DefaultStrategyId equals (Guid?)s.Id
            where p.Sub == sub && s.OwnerParticipantId == sub && s.IsActive
            select s).FirstOrDefaultAsync(cancellationToken);

    public Task<NegotiationSideGoal?> GetSideGoalAsync(Guid negotiationId, string sub, CancellationToken cancellationToken = default)
        => (from n in _db.Negotiations.AsNoTracking()
            where n.Id == negotiationId && (n.PartyAParticipantId == sub || n.PartyBParticipantId == sub)
            join g in _db.NegotiationSideGoals.AsNoTracking() on n.Id equals g.NegotiationId
            where g.Side == (n.PartyAParticipantId == sub ? NegotiationSideGoal.SideA : NegotiationSideGoal.SideB)
            select g).FirstOrDefaultAsync(cancellationToken);

    private bool Postgres => _db.Database.IsNpgsql();

    private DbParameter Text(string name, string? value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value }
            : new SqliteParameter(name, (object?)value ?? DBNull.Value);

    private DbParameter Id(string name, Guid value)
        => Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value }
            : new SqliteParameter(name, ListingSearchStore.SqliteId(value));

    private DbParameter Time(string name, DateTimeOffset value)
    {
        var at = StrategyRules.ToStoredInstant(value);
        return Postgres
            ? new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = at.UtcDateTime }
            : new SqliteParameter(name, at.ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture));
    }
}

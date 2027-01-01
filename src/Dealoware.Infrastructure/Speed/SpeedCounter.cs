using System.Data.Common;
using System.Globalization;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Dealoware.Infrastructure.Speed;

/// <summary>One counter a request takes: its kind, its subject and its window's length.</summary>
public sealed record SpeedTake(string Kind, string Subject, int WindowSeconds);

/// <summary>
/// One counter as the statement left it: its count in the current window, the window's start,
/// and the database's time of the write, so the seconds to the window's end follow from the
/// database's own clock.
/// </summary>
public sealed record SpeedCount(string Kind, string Subject, int Count, DateTimeOffset WindowStartedAt, DateTimeOffset DatabaseNow, int WindowSeconds)
{
    /// <summary>The window's end on the database's clock.</summary>
    public DateTimeOffset WindowEndsAt => WindowStartedAt.AddSeconds(WindowSeconds);

    /// <summary>
    /// Whole seconds to the window's end, from 1 to the window's length (the 429's
    /// <c>Retry-After</c>). Review fix N2: <c>now()</c> is the statement's transaction start, so a
    /// row another statement has just moved into the next window can end more than a window after
    /// it; the wait is never longer than one window.
    /// </summary>
    public int SecondsLeft => Math.Clamp((int)Math.Ceiling((WindowEndsAt - DatabaseNow).TotalSeconds), 1, Math.Max(1, WindowSeconds));
}

/// <summary>
/// The counter could not be written, or no counter connection was free in time.
/// <see cref="StatementSent"/> is false only when no connection was obtained, so the statement
/// never reached the database (re-check fix: only then may the copy's memory give the count back).
/// </summary>
public sealed class SpeedCounterUnavailableException(string message, Exception? inner = null, bool statementSent = true) : Exception(message, inner)
{
    /// <summary>False when no counter connection was obtained: the statement was never sent.</summary>
    public bool StatementSent { get; } = statementSent;
}

/// <summary>
/// T18 (E6.5, NFR-8, task document §2.4): the counters every copy shares, taken in one statement.
/// </summary>
public interface ISpeedCounter
{
    /// <summary>
    /// Takes every counter of one request in one <c>INSERT ... ON CONFLICT ... RETURNING</c>
    /// statement, its rows in one order (kind, then subject). Throws
    /// <see cref="SpeedCounterUnavailableException"/> when the statement fails, takes more than
    /// its time, or no counter connection is free in time.
    /// </summary>
    Task<IReadOnlyList<SpeedCount>> TakeAsync(IReadOnlyList<SpeedTake> takes, CancellationToken cancellationToken);

    /// <summary>
    /// T22 (task document 2.7): the count of one counter in its current window, read and nothing
    /// added: 0 when the row is missing or its window is an earlier one. On the counter's own
    /// connections; not a counting statement (<see cref="Statements"/> does not move). Throws
    /// <see cref="SpeedCounterUnavailableException"/> when the read fails.
    /// </summary>
    Task<int> PeekAsync(string kind, string subject, int windowSeconds, CancellationToken cancellationToken);

    /// <summary>The values of the engine settings rows named, read on the counter's own connections.</summary>
    Task<IReadOnlyDictionary<string, string>> ReadSettingsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken);

    /// <summary>Counting statements sent since the copy started (tests count them: T18-09).</summary>
    long Statements { get; }
}

/// <summary>
/// The counter on a data source of its own (task document §2.4): the engine's database, with
/// <c>synchronous_commit</c> off, at most <see cref="MaxConnections"/> connections, and each
/// statement limited to <see cref="StatementSeconds"/> seconds. At most 8 counting statements at
/// once per copy, so the counter never takes a connection the endpoints need: a statement waits
/// <see cref="ConnectionWaitSeconds"/> second for one of the 8 places, and then, when no open
/// connection is idle, at most <see cref="ConnectionOpenSeconds"/> seconds for a new one to open.
/// Its statements run outside any transaction of the request, by ADO.NET, not EF Core, so
/// they are not the endpoints' statements. The database is the one the engine's
/// <see cref="DealowareDbContext"/> is set up for (read once, on first use), so a test host that
/// replaces the context's database counts in that database too. On SQLite (tests and local
/// development) the same statement runs on its own connection to the same database.
/// </summary>
public sealed class SpeedCounter : ISpeedCounter, IAsyncDisposable, IDisposable
{
    /// <summary>
    /// The counter's pool per copy: 8 (16 before the owner's decision of 22 December 2026, option
    /// (a): one copy and smaller pools, so that two copies at once fit a small database server;
    /// <see cref="Persistence.DatabaseConnectionGate"/> reads this constant).
    /// </summary>
    public const int MaxConnections = 8;

    /// <summary>The wait for one of the <see cref="MaxConnections"/> places, when all are taken (a flood).</summary>
    public const int ConnectionWaitSeconds = 1;

    /// <summary>
    /// T67: the limit on opening a new connection, apart from the wait for a place. The counter
    /// opens connections all day, not only after a quiet time: for its first call, for more calls
    /// at once than there are idle connections, and because the pool closes idle ones over
    /// <see cref="MinConnections"/>. One limit of a second covered the wait and the opening, so an
    /// opening slower than that was a 503 with the database healthy (shown in tests). What made one
    /// so slow on the live service is not proven; likely a short stall, such as a lost packet or a
    /// small copy out of processor time. Only a statement that already has a place waits this long,
    /// so at most <see cref="MaxConnections"/> at once do when the database does not answer.
    /// </summary>
    public const int ConnectionOpenSeconds = 3;

    /// <summary>
    /// T67: the connection the pool keeps open once it has opened one. With none kept, the pool
    /// (which closes as many connections as it mostly saw idle in the last five minutes) replaced
    /// even a connection in steady use every five minutes or so. Within
    /// <see cref="MaxConnections"/>, so the connections in all stay as they were; one, because each
    /// one kept is a connection the database server holds all day for every copy.
    /// </summary>
    public const int MinConnections = 1;

    public const int StatementSeconds = 2;

    /// <summary>The PostgreSQL option that lets a counter write return before it reaches the disk.</summary>
    public const string SynchronousCommitOff = "-c synchronous_commit=off";

    private readonly IServiceScopeFactory _scopes;
    private readonly SemaphoreSlim _setUp = new(1, 1);

    /// <summary>
    /// The places, as many as the pool's connections, so a statement that has one never waits in
    /// the pool itself. Not disposed: a statement may still give its place back while the copy stops.
    /// </summary>
    private readonly SemaphoreSlim _places = new(MaxConnections, MaxConnections);

    /// <summary>The places themselves, for the tests that take every one of them.</summary>
    internal SemaphoreSlim Places => _places;

    private NpgsqlDataSource? _postgres;
    private string? _sqlite;
    private long _statements;

    public SpeedCounter(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
    }

    public long Statements => Interlocked.Read(ref _statements);

    /// <summary>The counter's own PostgreSQL data source (null on SQLite or before first use): T18-10 reads its settings.</summary>
    public NpgsqlDataSource? PostgresDataSource => _postgres;

    /// <summary>The counter's data source on PostgreSQL, made from the engine's connection string.</summary>
    public static NpgsqlDataSource CreatePostgresDataSource(string engineConnectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(engineConnectionString)
        {
            Pooling = true,
            MaxPoolSize = MaxConnections,
            MinPoolSize = MinConnections,
            Timeout = ConnectionOpenSeconds,
            CommandTimeout = StatementSeconds,
            Options = SynchronousCommitOff,
        };
        return NpgsqlDataSource.Create(builder.ConnectionString);
    }

    // ---- The statements -------------------------------------------------------------------------

    /// <summary>
    /// PostgreSQL: the rows in the order given, each at 1 when new, one more in its current window,
    /// or 1 again in a later window; <c>ChangedAt</c> the database's time.
    /// </summary>
    public const string PostgresTakeSql =
        "INSERT INTO \"SpeedWindows\" AS w (\"Kind\", \"Subject\", \"WindowStartedAt\", \"Count\", \"ChangedAt\") "
        + "SELECT u.k, u.s, to_timestamp(floor(extract(epoch FROM now()) / u.ws) * u.ws), 1, now() "
        + "FROM unnest(@kinds::text[], @subjects::text[], @windows::integer[]) WITH ORDINALITY AS u(k, s, ws, o) "
        + "ORDER BY u.o "
        + "ON CONFLICT (\"Kind\", \"Subject\") DO UPDATE SET "
        + "\"Count\" = CASE WHEN w.\"WindowStartedAt\" >= EXCLUDED.\"WindowStartedAt\" THEN w.\"Count\" + 1 ELSE 1 END, "
        + "\"WindowStartedAt\" = GREATEST(w.\"WindowStartedAt\", EXCLUDED.\"WindowStartedAt\"), "
        + "\"ChangedAt\" = EXCLUDED.\"ChangedAt\" "
        + "RETURNING w.\"Kind\", w.\"Subject\", w.\"Count\", w.\"WindowStartedAt\", w.\"ChangedAt\"";

    /// <summary>SQLite's text for a window's start (the model's sortable UTC format).</summary>
    private static readonly string SqliteWindowStart = SqliteWindowStartOf("column3");

    /// <summary>SQLite's text for the start of the window of length <paramref name="windowSeconds"/> (an SQL expression).</summary>
    private static string SqliteWindowStartOf(string windowSeconds) =>
        $"strftime('%Y-%m-%dT%H:%M:%S', (CAST(strftime('%s', 'now') AS INTEGER) / {windowSeconds}) * {windowSeconds}, 'unixepoch') || '.0000000Z'";

    private const string SqliteNow = "strftime('%Y-%m-%dT%H:%M:%f', 'now') || '0000Z'";

    /// <summary>SQLite: the same statement over a list of values (<c>WHERE true</c> lets the parser read the upsert).</summary>
    public static string SqliteTakeSql(int rows)
    {
        var values = string.Join(", ", Enumerable.Range(0, rows).Select(i => $"(@k{i}, @s{i}, @w{i})"));
        return "INSERT INTO \"SpeedWindows\" (\"Kind\", \"Subject\", \"WindowStartedAt\", \"Count\", \"ChangedAt\") "
               + $"SELECT column1, column2, {SqliteWindowStart}, 1, {SqliteNow} FROM (VALUES {values}) WHERE true "
               + "ON CONFLICT (\"Kind\", \"Subject\") DO UPDATE SET "
               + "\"Count\" = CASE WHEN \"WindowStartedAt\" >= excluded.\"WindowStartedAt\" THEN \"Count\" + 1 ELSE 1 END, "
               + "\"WindowStartedAt\" = max(\"WindowStartedAt\", excluded.\"WindowStartedAt\"), "
               + "\"ChangedAt\" = excluded.\"ChangedAt\" "
               + "RETURNING \"Kind\", \"Subject\", \"Count\", \"WindowStartedAt\", \"ChangedAt\"";
    }

    /// <summary>
    /// T22 (task document 2.7): PostgreSQL's read of one counter: its count when its window is the
    /// current one on the database's clock, 0 when it is an earlier one; no row when there is none.
    /// </summary>
    public const string PostgresPeekSql =
        "SELECT CASE WHEN \"WindowStartedAt\" >= to_timestamp(floor(extract(epoch FROM now()) / @window) * @window) THEN \"Count\" ELSE 0 END "
        + "FROM \"SpeedWindows\" WHERE \"Kind\" = @kind AND \"Subject\" = @subject";

    /// <summary>T22: SQLite's read of one counter, as <see cref="PostgresPeekSql"/>.</summary>
    public static readonly string SqlitePeekSql =
        $"SELECT CASE WHEN \"WindowStartedAt\" >= {SqliteWindowStartOf("@window")} THEN \"Count\" ELSE 0 END "
        + "FROM \"SpeedWindows\" WHERE \"Kind\" = @kind AND \"Subject\" = @subject";

    /// <summary>The rows of one statement in the one order: kind, then subject (ordinal), each once.</summary>
    public static IReadOnlyList<SpeedTake> InOrder(IEnumerable<SpeedTake> takes)
        => takes
            .GroupBy(t => (t.Kind, t.Subject))
            .Select(g => g.First())
            .OrderBy(t => t.Kind, StringComparer.Ordinal)
            .ThenBy(t => t.Subject, StringComparer.Ordinal)
            .ToList();

    public async Task<IReadOnlyList<SpeedCount>> TakeAsync(IReadOnlyList<SpeedTake> takes, CancellationToken cancellationToken)
    {
        var ordered = InOrder(takes);
        if (ordered.Count == 0)
            return [];
        foreach (var take in ordered)
        {
            if (take.Kind.Length > SpeedWindow.KindMax || take.Subject.Length > SpeedWindow.SubjectMax || take.WindowSeconds < 1)
                throw new ArgumentException("A counter's kind, subject or window is out of range.", nameof(takes));
        }

        await EnsureSetUpAsync(cancellationToken);
        Interlocked.Increment(ref _statements);
        try
        {
            if (_postgres is null)
                return await TakeOnSqliteAsync(ordered, cancellationToken);
            try
            {
                return await TakeOnPostgresAsync(ordered, cancellationToken);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                // Review fix N1: the clean-up's delete of old rows can meet this statement's
                // locks in another order; the database then ends one of the two. Once more.
                Interlocked.Increment(ref _statements);
                return await TakeOnPostgresAsync(ordered, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new SpeedCounterUnavailableException("The speed counter could not be written.", ex);
        }
    }

    private async Task<IReadOnlyList<SpeedCount>> TakeOnPostgresAsync(IReadOnlyList<SpeedTake> ordered, CancellationToken cancellationToken)
    {
        using var place = await OpenOrNotSentAsync(() => PlaceAsync(cancellationToken), cancellationToken);
        await using var connection = await OpenOrNotSentAsync(() => _postgres!.OpenConnectionAsync(cancellationToken).AsTask(), cancellationToken);
        await using var command = new NpgsqlCommand(PostgresTakeSql, connection);
        command.Parameters.Add(new NpgsqlParameter<string[]>("kinds", ordered.Select(t => t.Kind).ToArray()));
        command.Parameters.Add(new NpgsqlParameter<string[]>("subjects", ordered.Select(t => t.Subject).ToArray()));
        command.Parameters.Add(new NpgsqlParameter<int[]>("windows", ordered.Select(t => t.WindowSeconds).ToArray()));
        var counts = new List<SpeedCount>(ordered.Count);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            counts.Add(Read(ordered, reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetFieldValue<DateTimeOffset>(3), reader.GetFieldValue<DateTimeOffset>(4)));
        }

        return counts;
    }

    private async Task<IReadOnlyList<SpeedCount>> TakeOnSqliteAsync(IReadOnlyList<SpeedTake> ordered, CancellationToken cancellationToken)
    {
        await using var connection = await OpenOrNotSentAsync(() => OpenSqliteAsync(cancellationToken), cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = SqliteTakeSql(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            command.Parameters.AddWithValue($"@k{i}", ordered[i].Kind);
            command.Parameters.AddWithValue($"@s{i}", ordered[i].Subject);
            command.Parameters.AddWithValue($"@w{i}", ordered[i].WindowSeconds);
        }

        var counts = new List<SpeedCount>(ordered.Count);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            counts.Add(Read(ordered, reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                ParseSqliteTime(reader.GetString(3)), ParseSqliteTime(reader.GetString(4))));
        }

        return counts;
    }

    /// <summary>
    /// The statement's place or its connection. When either is not obtained (no place was free in a
    /// second, the connection did not open in its time, or the database cannot be reached), the
    /// statement was never sent, and the fault says so.
    /// </summary>
    private static async Task<T> OpenOrNotSentAsync<T>(Func<Task<T>> open, CancellationToken cancellationToken)
    {
        try
        {
            return await open();
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new SpeedCounterUnavailableException("No speed counter connection was free in time.", ex, statementSent: false);
        }
    }

    /// <summary>
    /// One of the places, held until disposed: taken before the connection and given back after it.
    /// Throws <see cref="TimeoutException"/> when none is free within <see cref="ConnectionWaitSeconds"/>.
    /// </summary>
    private async Task<IDisposable> PlaceAsync(CancellationToken cancellationToken)
    {
        if (!await _places.WaitAsync(TimeSpan.FromSeconds(ConnectionWaitSeconds), cancellationToken))
            throw new TimeoutException("Every speed counter connection is in use.");
        return new Place(_places);
    }

    private sealed class Place(SemaphoreSlim places) : IDisposable
    {
        public void Dispose() => places.Release();
    }

    private static SpeedCount Read(IReadOnlyList<SpeedTake> ordered, string kind, string subject, int count, DateTimeOffset started, DateTimeOffset now)
    {
        var take = ordered.First(t => t.Kind == kind && t.Subject == subject);
        return new SpeedCount(kind, subject, count, started.ToUniversalTime(), now.ToUniversalTime(), take.WindowSeconds);
    }

    private static DateTimeOffset ParseSqliteTime(string text)
        => DateTimeOffset.ParseExact(text, SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public async Task<int> PeekAsync(string kind, string subject, int windowSeconds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(subject);
        if (kind.Length > SpeedWindow.KindMax || subject.Length > SpeedWindow.SubjectMax || windowSeconds < 1)
            throw new ArgumentException("A counter's kind, subject or window is out of range.", nameof(kind));

        await EnsureSetUpAsync(cancellationToken);
        try
        {
            using var place = _postgres is not null ? await PlaceAsync(cancellationToken) : null;
            DbConnection connection = _postgres is not null
                ? await _postgres.OpenConnectionAsync(cancellationToken)
                : await OpenSqliteAsync(cancellationToken);
            await using (connection)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = _postgres is not null ? PostgresPeekSql : SqlitePeekSql;
                if (command is NpgsqlCommand npgsql)
                {
                    npgsql.Parameters.Add(new NpgsqlParameter<string>("kind", kind));
                    npgsql.Parameters.Add(new NpgsqlParameter<string>("subject", subject));
                    npgsql.Parameters.Add(new NpgsqlParameter<int>("window", windowSeconds));
                }
                else
                {
                    var sqlite = (SqliteCommand)command;
                    sqlite.Parameters.AddWithValue("@kind", kind);
                    sqlite.Parameters.AddWithValue("@subject", subject);
                    sqlite.Parameters.AddWithValue("@window", windowSeconds);
                }

                var value = await command.ExecuteScalarAsync(cancellationToken);
                return value is null or DBNull ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new SpeedCounterUnavailableException("The speed counter could not be read.", ex);
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadSettingsAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (keys.Count == 0)
            return values;

        await EnsureSetUpAsync(cancellationToken);
        try
        {
            using var place = _postgres is not null ? await PlaceAsync(cancellationToken) : null;
            DbConnection connection = _postgres is not null
                ? await _postgres.OpenConnectionAsync(cancellationToken)
                : await OpenSqliteAsync(cancellationToken);
            await using (connection)
            {
                await using var command = connection.CreateCommand();
                var names = new List<string>();
                for (var i = 0; i < keys.Count; i++)
                {
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = $"@k{i}";
                    parameter.Value = keys[i];
                    command.Parameters.Add(parameter);
                    names.Add($"@k{i}");
                }

                command.CommandText = $"SELECT \"Key\", \"Value\" FROM \"EngineSettings\" WHERE \"Key\" IN ({string.Join(", ", names)})";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    values[reader.GetString(0)] = reader.GetString(1);
            }
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException)
        {
            throw new SpeedCounterUnavailableException("The speed settings could not be read.", ex);
        }

        return values;
    }

    private async Task<SqliteConnection> OpenSqliteAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_sqlite);
        await connection.OpenAsync(cancellationToken);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    private async Task EnsureSetUpAsync(CancellationToken cancellationToken)
    {
        if (_postgres is not null || _sqlite is not null)
            return;

        await _setUp.WaitAsync(cancellationToken);
        try
        {
            if (_postgres is not null || _sqlite is not null)
                return;

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            var connectionString = db.Database.GetConnectionString()
                                   ?? throw new SpeedCounterUnavailableException("The engine has no connection string.");
            if (db.Database.IsNpgsql())
                _postgres = CreatePostgresDataSource(connectionString);
            else
                _sqlite = connectionString;
        }
        finally
        {
            _setUp.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_postgres is not null)
            await _postgres.DisposeAsync();
        _setUp.Dispose();
    }

    public void Dispose()
    {
        _postgres?.Dispose();
        _setUp.Dispose();
    }
}

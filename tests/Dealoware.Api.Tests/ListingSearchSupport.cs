using System.Data.Common;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// The T11 tests' own host: a database of its own on PostgreSQL (the CI PostgreSQL job), so
/// that the counts of a refill pass are not mixed with other classes' rows; isolated
/// in-memory SQLite otherwise.
/// </summary>
public sealed class ListingSearchWebApplicationFactory : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search";
}

/// <summary>The state of one listing row that T11 writes: its three texts, its mark and its versions.</summary>
public sealed record ListingSearchRow(
    string? Names,
    string? Descriptions,
    string? Properties,
    uint? Mark,
    uint Version,
    uint ContentVersion,
    DateTimeOffset? UpdatedAt,
    string Intent)
{
    /// <summary>The mark equals the version (T11 spec §9.3).</summary>
    public bool InStep => Mark == Version;
}

/// <summary>
/// A database of a T11 test's own, made by the engine's migrations: on PostgreSQL when
/// <c>DB_HOST</c> is set (dropped and made again under its name), else in-memory SQLite.
/// </summary>
public sealed class ListingSearchDatabase : IAsyncDisposable
{
    private readonly SqliteConnection? _keeper;
    private readonly string? _postgres;
    private readonly string? _sqlite;

    private ListingSearchDatabase(SqliteConnection? keeper, string? sqlite, string? postgres)
    {
        _keeper = keeper;
        _sqlite = sqlite;
        _postgres = postgres;
    }

    public static bool OnPostgres => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DB_HOST"));

    public bool IsPostgres => _postgres is not null;

    /// <summary>A new database, its schema made by every migration.</summary>
    public static async Task<ListingSearchDatabase> CreateAsync(string postgresName)
    {
        ListingSearchDatabase database;
        if (OnPostgres)
        {
            await RecreatePostgresAsync(postgresName);
            database = new ListingSearchDatabase(null, null, PostgresConnectionString(postgresName));
        }
        else
        {
            var connectionString = $"Data Source=ListingSearch_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            var keeper = new SqliteConnection(connectionString);
            await keeper.OpenAsync();
            database = new ListingSearchDatabase(keeper, connectionString, null);
        }

        await using var db = database.Context();
        await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
        return database;
    }

    /// <summary>A context on this database, with the interceptors given.</summary>
    public DealowareDbContext Context(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<DealowareDbContext>();
        if (_postgres is not null)
            options.UseNpgsql(_postgres);
        else
            options.UseSqlite(_sqlite!);
        options.AddInterceptors(interceptors);
        return new DealowareDbContext(options.Options);
    }

    public async ValueTask DisposeAsync()
    {
        if (_keeper is not null)
            await _keeper.DisposeAsync();
        if (_postgres is not null)
        {
            await using var pooled = new NpgsqlConnection(_postgres);
            NpgsqlConnection.ClearPool(pooled);
        }
    }

    public static string PostgresConnectionString(string database)
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var connectionString, database));
        return connectionString;
    }

    public static async Task RecreatePostgresAsync(string database)
    {
        Assert.Matches("^[a-z][a-z0-9_]*$", database);
        await using var server = new NpgsqlConnection(PostgresConnectionString("postgres"));
        await server.OpenAsync();
        foreach (var sql in new[] { $"DROP DATABASE IF EXISTS {database} WITH (FORCE)", $"CREATE DATABASE {database}" })
        {
            await using var cmd = new NpgsqlCommand(sql, server);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>The shared steps of the T11 tests.</summary>
internal static class ListingSearchSupport
{
    /// <summary>The row's texts, mark and versions, read as stored.</summary>
    public static async Task<ListingSearchRow> RowAsync(DealowareDbContext db, Guid id)
    {
        var texts = await db.Set<ArtifactSearchText>().AsNoTracking().SingleAsync(s => s.Id == id);
        var row = await db.Artifacts.AsNoTracking()
            .Where(a => a.Id == id)
            .Select(a => new { a.SearchTextVersion, a.Version, a.ContentVersion, a.UpdatedAt, a.Intent })
            .SingleAsync();
        return new ListingSearchRow(
            texts.SearchNames, texts.SearchDescriptions, texts.SearchProperties,
            row.SearchTextVersion, row.Version, row.ContentVersion, row.UpdatedAt, row.Intent);
    }

    /// <summary>
    /// A listing as the previous release writes it: only its columns named, so the three texts
    /// and the mark are null, with one entity and, when given, one property.
    /// </summary>
    public static async Task InsertAsThePreviousReleaseAsync(
        DealowareDbContext db,
        Guid id,
        string owner,
        string name,
        string intent = "sell",
        (string Name, string Value)? property = null,
        string createdAt = "2026-11-20T08:00:00.0000000Z")
    {
        // The time as a literal in the form SQLite keeps (and PostgreSQL reads): a parameter
        // would not go through the model's SQLite time converter.
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}Z$", createdAt);
        // The content rows' IDs follow from the listing's, so the same listing written in two
        // databases is the same rows.
        var entity = Derived(id, 1);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Locations\") "
            + "VALUES ({0}, {1}, {2}, '" + createdAt + "', NULL, NULL, '[]')",
            id, owner, intent);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"SubjectEntities\" (\"Id\", \"Name\", \"Description\", \"ArtifactId\", \"Facts\") VALUES ({0}, {1}, 'As written before', {2}, '[]')",
            entity, name, id);
        if (property is { } p)
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"EntityProperties\" (\"Id\", \"Name\", \"Type\", \"Value\", \"SubjectEntityId\") VALUES ({0}, {1}, 'string', {2}, {3})",
                Derived(id, 2), p.Name, p.Value, entity);
        }
    }

    private static Guid Derived(Guid id, byte n)
    {
        var bytes = System.Security.Cryptography.MD5.HashData([.. id.ToByteArray(), n]);
        return new Guid(bytes);
    }

    /// <summary>
    /// What the previous release does to a listing it edits: the entity's name changed and the
    /// version and time moved, with the mark left behind.
    /// </summary>
    public static async Task RenameAsThePreviousReleaseAsync(DealowareDbContext db, Guid id, string name, DateTimeOffset at)
    {
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"SubjectEntities\" SET \"Name\" = {0} WHERE \"ArtifactId\" = {1}", name, id);
        await db.Artifacts.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version + 1).SetProperty(a => a.UpdatedAt, at));
    }

    /// <summary>Runs the refill pass until nothing is stale, so a test starts from a known state.</summary>
    public static async Task SettleAsync(DealowareDbContext db)
    {
        var result = await SearchTextRefill.RunAsync(db);
        Assert.Equal(0, result.StaleLeft);
    }

    /// <summary>
    /// No statement selects one of the three text columns: none stands in a select list, the
    /// text between a SELECT and its FROM. Search's find statement names them only in its
    /// condition, where they are matched and not loaded (T11 spec §5.7, §9.5).
    /// </summary>
    public static void AssertNoTextColumnSelected(IEnumerable<string> statements)
    {
        foreach (var statement in statements)
        {
            foreach (System.Text.RegularExpressions.Match select in System.Text.RegularExpressions.Regex.Matches(
                         statement, @"\bSELECT\b(.*?)\bFROM\b",
                         System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                foreach (var column in new[] { ListingSearchRules.NamesColumn, ListingSearchRules.DescriptionsColumn, ListingSearchRules.PropertiesColumn })
                    Assert.False(select.Groups[1].Value.Contains(column, StringComparison.Ordinal), $"A statement selects {column}: {statement}");
            }
        }
    }

    /// <summary>The statements' text holds none of the three text columns.</summary>
    public static void AssertNoTextColumn(IEnumerable<string> statements)
    {
        foreach (var statement in statements)
        {
            foreach (var column in new[] { ListingSearchRules.NamesColumn, ListingSearchRules.DescriptionsColumn, ListingSearchRules.PropertiesColumn })
                Assert.False(statement.Contains(column, StringComparison.Ordinal), $"A statement reads {column}: {statement}");
        }
    }
}

/// <summary>
/// Runs <see cref="Hook"/> on the same connection and transaction just before a statement whose
/// text holds <see cref="Marker"/> is sent, as another write landing at that point would. The
/// hook's own statements are not seen here.
/// </summary>
public sealed class ListingSearchHookInterceptor : DbCommandInterceptor
{
    private bool _inHook;

    public string Marker { get; set; } = "\u0000";

    /// <summary>Called with the statement about to be sent; null does nothing.</summary>
    public Func<DbCommand, Task>? Hook { get; set; }

    /// <summary>How many statements with <see cref="Marker"/> were sent, and what each changed when it was a write.</summary>
    public List<int> WriteResults { get; } = [];

    public int Seen { get; private set; }

    private async Task BeforeAsync(DbCommand command)
    {
        if (_inHook || !command.CommandText.Contains(Marker, StringComparison.Ordinal))
            return;
        Seen++;
        if (Hook is null)
            return;
        _inHook = true;
        try
        {
            await Hook(command);
        }
        finally
        {
            _inHook = false;
        }
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(command);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (!_inHook && command.CommandText.Contains(Marker, StringComparison.Ordinal))
            WriteResults.Add(result);
        return ValueTask.FromResult(result);
    }

    /// <summary>Runs <paramref name="sql"/> on the statement's own connection and transaction.</summary>
    public static async Task ExecuteBesideAsync(DbCommand command, string sql)
    {
        await using var beside = command.Connection!.CreateCommand();
        beside.Transaction = command.Transaction;
        beside.CommandText = sql;
        await beside.ExecuteNonQueryAsync();
    }
}

/// <summary>Counts the statements sent, with their text, and the transactions begun.</summary>
public sealed class ListingSearchCountingInterceptor : DbCommandInterceptor
{
    public ListingSearchTransactionCounter TransactionCounter { get; } = new();

    public int Transactions => TransactionCounter.Count;

    public List<string> Statements { get; } = [];

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Statements.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Statements.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Statements.Add(command.CommandText);
        return ValueTask.FromResult(result);
    }

    public void Reset()
    {
        TransactionCounter.Count = 0;
        Statements.Clear();
    }
}

/// <summary>Counts the transactions begun.</summary>
public sealed class ListingSearchTransactionCounter : DbTransactionInterceptor
{
    public int Count { get; set; }

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        Count++;
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
    {
        Count++;
        return ValueTask.FromResult(result);
    }
}

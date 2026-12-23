using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Dealoware.Domain.Admin;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Npgsql;

// Inferred cause (no hang dump): HostFactoryResolver.HostingListener
// (DiagnosticListener) deadlocks when WebApplicationFactory<Program>
// CreateHost/Dispose overlap. The password-reset collection was a third
// parallel TestServer. Restore collection parallelism once a dump confirms it.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 (spec §9.4): no test host runs the search-text refill pass by itself. The setting
/// is made once for the whole test run, as an environment setting, so that the many
/// factories that start the API need no change each. Tests call the pass directly; the
/// one test that checks the API host runs it clears the setting for its own host.
/// </summary>
internal static class SearchTextRefillOffForTests
{
    [ModuleInitializer]
    internal static void TurnOff()
    {
        Environment.SetEnvironmentVariable(Dealoware.Api.Search.SearchTextRefillService.DisabledSetting, "true");
        // The search warm-up at start, likewise: a test host sends no statement of its own accord.
        Environment.SetEnvironmentVariable(Dealoware.Api.Search.ListingSearchWarmUpService.DisabledSetting, "true");
        // T13 (spec §9.2, point 2): the pause-limit task, likewise; tests call its pass with the time they choose.
        Environment.SetEnvironmentVariable(Dealoware.Api.Negotiations.NegotiationPauseLimitService.DisabledSetting, "true");
        // T15 (E3.9): the end-time task, likewise; tests call its pass with the time they choose.
        Environment.SetEnvironmentVariable(Dealoware.Api.Negotiations.NegotiationExpiryService.DisabledSetting, "true");
        // T18 (task document §2.4): the speed clean-up, likewise; tests call its pass with the time they choose.
        Environment.SetEnvironmentVariable(Dealoware.Api.Speed.SpeedCleanupService.DisabledSetting, "true");
        // T17 (task document 2.5): the delivery task, likewise; tests run its pass with the time they choose.
        Environment.SetEnvironmentVariable(Dealoware.Api.Events.EventDeliveryService.DisabledSetting, "true");
        // T62 (task document 2.9): the strategy fill, likewise; tests call the fill directly.
        Environment.SetEnvironmentVariable(Dealoware.Api.Strategies.StrategyFillService.DisabledSetting, "true");
    }
}

/// <summary>
/// T17 (task document 2.9): a signing key made for this test run (none is committed), so every
/// test host and every API process a test starts has one. The start-up tests that check the
/// refusal clear it for their own process.
/// </summary>
internal static class TestEventSigningKey
{
    /// <summary>The ID of the test run's signing key.</summary>
    internal const string KeyId = "test-run";

    [ModuleInitializer]
    internal static void Set()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Dealoware.Infrastructure.Events.EventSigningKeys.KeySetting)))
            return;
        Environment.SetEnvironmentVariable(
            Dealoware.Infrastructure.Events.EventSigningKeys.KeySetting,
            Dealoware.Infrastructure.Events.EventSigningKeys.NewPrivateKeyPem());
        Environment.SetEnvironmentVariable(Dealoware.Infrastructure.Events.EventSigningKeys.KeyIdSetting, KeyId);
    }
}

/// <summary>
/// Custom WebApplicationFactory with isolated in-memory SQLite database.
/// Each factory instance gets its own database to prevent race conditions
/// when tests run in parallel.
/// </summary>
public class IsolatedWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection? _keeper;
    private readonly string? _sqliteConnectionString;
    private readonly string? _postgresConnectionString;

    /// <summary>Stable per-factory keys so a restarted host can decrypt the same rows.</summary>
    public string TotpKey { get; }

    public string RecoveryHmacKey { get; }

    public string IpHmacKey { get; }

    public CollectingLoggerProvider LogCollector { get; } = new();

    public CountingDbCommandInterceptor CommandCounter { get; } = new();

    /// <summary>T18: the SQLite store's connection string (null on PostgreSQL), so another host can share it.</summary>
    public string? SqliteConnectionString => _sqliteConnectionString;

    public IsolatedWebApplicationFactory()
        : this(
            sqliteConnectionString: null,
            totpKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            recoveryHmacKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ipHmacKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
    {
    }

    /// <param name="sqliteConnectionString">
    /// File-backed store for SC-6 restart tests. Null uses isolated in-memory SQLite,
    /// or the process DB_* PostgreSQL when <c>DB_HOST</c> is set (CI postgres job).
    /// </param>
    internal IsolatedWebApplicationFactory(
        string? sqliteConnectionString,
        string totpKey,
        string recoveryHmacKey,
        string ipHmacKey)
    {
        TotpKey = totpKey;
        RecoveryHmacKey = recoveryHmacKey;
        IpHmacKey = ipHmacKey;

        if (!string.IsNullOrWhiteSpace(sqliteConnectionString))
        {
            _sqliteConnectionString = sqliteConnectionString;
        }
        else if (TryBuildTestPostgresConnectionString(out var postgres, PostgresDatabaseName))
        {
            EnsurePostgresDatabase(postgres);
            _postgresConnectionString = postgres;
        }
        else
        {
            var dbName = $"TestDb_{Guid.NewGuid():N}";
            _keeper = new SqliteConnection($"Data Source={dbName};Mode=Memory;Cache=Shared");
            _keeper.Open();
            using var pragma = _keeper.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
            pragma.ExecuteNonQuery();
            _sqliteConnectionString = _keeper.ConnectionString;
        }
    }

    /// <summary>
    /// Optional dedicated PostgreSQL database so a fixture with its own CoreOwner
    /// config does not share rows with other collections on DB_NAME.
    /// </summary>
    protected virtual string? PostgresDatabaseName => null;

    /// <summary>Extra EF interceptors for a fixture that has to make the database misbehave.</summary>
    protected virtual IEnumerable<IInterceptor> ExtraDbInterceptors => [];

    /// <summary>
    /// How long a pooled PostgreSQL connection may sit idle before it is closed, and how often
    /// the pool looks. The tests run one at a time, but some fixtures have a database of their own
    /// and the rest share the default one; each database has its own pool, and a parallel
    /// burst (40 requests in the reset tests) leaves that many idle connections behind.
    /// Npgsql's default keeps them for 300 seconds, long enough for the idle connections of
    /// several classes to fill postgres:16's 100 slots; the logins test,
    /// which signs in as roles without SUPERUSER, then gets "remaining connection slots are
    /// reserved" (53300). Short values close them a few seconds after their test.
    /// </summary>
    internal const int TestPoolIdleLifetimeSeconds = 5;

    internal const int TestPoolPruningIntervalSeconds = 1;

    /// <summary>
    /// CI postgres:16 has no TLS. Build a throwaway SSL Mode=Disable string from DB_*, with
    /// the short idle lifetime above.
    /// </summary>
    internal static bool TryBuildTestPostgresConnectionString(out string connectionString)
        => TryBuildTestPostgresConnectionString(out connectionString, databaseOverride: null);

    internal static bool TryBuildTestPostgresConnectionString(
        out string connectionString,
        string? databaseOverride)
    {
        var host = Environment.GetEnvironmentVariable("DB_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            connectionString = string.Empty;
            return false;
        }

        var port = Environment.GetEnvironmentVariable("DB_PORT");
        if (string.IsNullOrWhiteSpace(port))
            port = "5432";
        var database = string.IsNullOrWhiteSpace(databaseOverride)
            ? Environment.GetEnvironmentVariable("DB_NAME")
            : databaseOverride;
        if (string.IsNullOrWhiteSpace(database))
            database = "dealoware_ci";
        var username = Environment.GetEnvironmentVariable("DB_USERNAME");
        if (string.IsNullOrWhiteSpace(username))
            username = "dealoware_ci";
        var password = Environment.GetEnvironmentVariable("DB_PASSWORD") ?? string.Empty;
        connectionString =
            $"Host={host};Port={port};Database={database};Username={username};Password={password};SSL Mode=Disable"
            + $";Connection Idle Lifetime={TestPoolIdleLifetimeSeconds};Connection Pruning Interval={TestPoolPruningIntervalSeconds}";
        return true;
    }

    private static void EnsurePostgresDatabase(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var database = builder.Database;
        if (string.IsNullOrWhiteSpace(database)
            || !Regex.IsMatch(database, "^[a-z][a-z0-9_]*$"))
        {
            throw new InvalidOperationException("PostgreSQL test database name is not a safe identifier.");
        }

        builder.Database = "postgres";
        using var conn = new NpgsqlConnection(builder.ConnectionString);
        conn.Open();
        using (var exists = conn.CreateCommand())
        {
            exists.CommandText = "SELECT 1 FROM pg_database WHERE datname = @n";
            exists.Parameters.AddWithValue("n", database);
            if (exists.ExecuteScalar() is not null)
            {
                return;
            }
        }

        using var create = conn.CreateCommand();
        create.CommandText = "CREATE DATABASE " + database;
        create.ExecuteNonQuery();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The shipped settings hold no owner address, so every test host names one: the
        // placeholder, unless a subclass set its own before calling this.
        if (builder.GetSetting(TestCoreOwner.ConfigurationKey) is null)
        {
            builder.UseSetting(TestCoreOwner.ConfigurationKey, TestCoreOwner.Email);
        }

        // Runtime-generated key so Production test hosts pass IIpHasher fail-closed.
        builder.UseSetting(IpHasher.KeyEnvironmentVariable, IpHmacKey);
        builder.UseSetting(TotpSecretProtector.KeyEnvironmentVariable, TotpKey);
        builder.UseSetting(AdminRecoveryCodeHasher.KeyEnvironmentVariable, RecoveryHmacKey);

        builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(LogCollector);
        });

        // After the app registers its provider (SQLite or Npgsql), replace it. The
        // default is isolated in-memory SQLite. When DB_HOST is set (postgres CI job)
        // use that server with SSL Mode=Disable. An explicit sqlite path (SC-6) wins.
        builder.ConfigureTestServices(services =>
        {
            foreach (var descriptor in services
                         .Where(d => d.ServiceType == typeof(DbContextOptions<DealowareDbContext>)
                                     || d.ServiceType == typeof(DbContextOptions)
                                     || d.ServiceType == typeof(IDbContextOptionsConfiguration<DealowareDbContext>)
                                     || d.ServiceType == typeof(DealowareDbContext))
                         .ToList())
            {
                services.Remove(descriptor);
            }

            services.AddDbContext<DealowareDbContext>(options =>
            {
                options.AddInterceptors(CommandCounter);
                options.AddInterceptors(ExtraDbInterceptors);
                if (_postgresConnectionString is not null)
                {
                    options.UseNpgsql(_postgresConnectionString);
                    return;
                }

                options.UseSqlite(_sqliteConnectionString);
                options.AddInterceptors(new SqliteBusyTimeoutInterceptor());
            });

            foreach (var descriptor in services
                         .Where(d => d.ServiceType == typeof(IAdminMailSender)
                                     || d.ServiceType == typeof(ITurnstileVerifier)
                                     || d.ServiceType == typeof(IAdminClock)
                                     || d.ServiceType == typeof(FakeTurnstileVerifier)
                                     || d.ServiceType == typeof(TestAdminClock)
                                     || d.ServiceType == typeof(FakeAdminClock)
                                     || d.ServiceType == typeof(RecordingMailSender))
                         .ToList())
            {
                services.Remove(descriptor);
            }

            services.AddSingleton<RecordingMailSender>();
            services.AddSingleton<IAdminMailSender>(sp => sp.GetRequiredService<RecordingMailSender>());
            services.AddSingleton<FakeTurnstileVerifier>();
            services.AddSingleton<ITurnstileVerifier>(sp => sp.GetRequiredService<FakeTurnstileVerifier>());
            services.AddSingleton<FakeAdminClock>();
            services.AddSingleton<TestAdminClock>(sp => sp.GetRequiredService<FakeAdminClock>());
            services.AddSingleton<IAdminClock>(sp => sp.GetRequiredService<FakeAdminClock>());
        });
    }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Origin",
            AdminHostOptions.ProductionAdminOrigin);
    }

    private static void ReplaceSingleton<TService, TImpl>(IServiceCollection services)
        where TService : class
        where TImpl : class, TService
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(TService)).ToList())
        {
            services.Remove(descriptor);
        }

        services.AddSingleton<TImpl>();
        services.AddSingleton<TService>(sp => sp.GetRequiredService<TImpl>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _keeper?.Dispose();

            // The fixture is done with its database: close its pool's idle connections now,
            // rather than leave them for the next classes' slots.
            if (_postgresConnectionString is not null)
            {
                using var pooled = new NpgsqlConnection(_postgresConnectionString);
                NpgsqlConnection.ClearPool(pooled);
            }
        }
    }
}

/// <summary>
/// Collection definition for tests that use IsolatedWebApplicationFactory.
/// All test classes in this collection share the same factory instance
/// and run serially within the collection.
/// Password-reset tests stay in this collection as a class fixture so they
/// are not a third parallel xUnit collection next to WebAppTests and AdminAuthTests.
/// </summary>
[CollectionDefinition("WebAppTests")]
public class WebAppTestCollection : ICollectionFixture<IsolatedWebApplicationFactory>
{
}

[CollectionDefinition("AdminAuthTests")]
public class AdminAuthTestCollection : ICollectionFixture<IsolatedWebApplicationFactory>
{
}

/// <summary>
/// Password-reset suite sets CoreOwner through test config, not appsettings.
/// </summary>
public sealed class PasswordResetWebApplicationFactory : IsolatedWebApplicationFactory
{
    public const string OwnerEmail = "owner@example.test";

    protected override string? PostgresDatabaseName => "dealoware_ci_pwreset";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CoreOwner:Email", OwnerEmail);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// Bootstrap suite: a CoreOwner with no rows yet, set through test config, on
/// its own PostgreSQL database so first-time setup never meets a seeded owner.
/// </summary>
public sealed class BootstrapWebApplicationFactory : IsolatedWebApplicationFactory
{
    public const string OwnerEmail = "owner@example.test";

    protected override string? PostgresDatabaseName => "dealoware_ci_bootstrap";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("CoreOwner:Email", OwnerEmail);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>File-backed host used only by SC-6 restart tests. Not a collection fixture.</summary>
public sealed class SharedStoreWebApplicationFactory : IsolatedWebApplicationFactory
{
    public SharedStoreWebApplicationFactory(
        string sqliteConnectionString,
        string totpKey,
        string recoveryHmacKey,
        string ipHmacKey)
        : base(sqliteConnectionString, totpKey, recoveryHmacKey, ipHmacKey)
    {
    }
}

/// <summary>
/// Counts EF commands so owner vs non-owner reset-request DB work can be compared, and
/// keeps the text of each (T11-38, and later T11-14 and T11-35): the statement only,
/// never a parameter's value.
/// </summary>
public sealed class CountingDbCommandInterceptor : DbCommandInterceptor
{
    private int _count;
    private readonly ConcurrentQueue<string> _statements = new();

    public int Count => Volatile.Read(ref _count);

    /// <summary>The text of every statement sent since the last <see cref="Reset"/>, in order.</summary>
    public IReadOnlyList<string> Statements => _statements.ToArray();

    public void Reset()
    {
        Volatile.Write(ref _count, 0);
        _statements.Clear();
    }

    private void Hit(DbCommand command)
    {
        Interlocked.Increment(ref _count);
        _statements.Enqueue(command.CommandText);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Hit(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Hit(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Hit(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Hit(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        Hit(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Hit(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}

/// <summary>Per-connection busy_timeout so parallel redeem/attempt updates wait instead of failing.</summary>
file sealed class SqliteBusyTimeoutInterceptor : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout=5000;";
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA busy_timeout=5000;";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

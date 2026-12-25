using Dealoware.Infrastructure;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Dealoware.Api;

/// <summary>
/// One-shot migrate entrypoint: <c>dotnet Dealoware.Api.dll migrate</c>
/// (or <c>dotnet run --project src/Dealoware.Api -- migrate</c>).
/// Uses the same DB_* / connection-string path as the API. Inject
/// <c>dealoware_migrate</c> credentials for this task only — this path may
/// CREATE / INSERT <c>__EFMigrationsHistory</c> (baseline stamp + later
/// migrations). The long-lived API (<c>dealoware_app</c>) is DML-only and
/// SELECT-only on the history table and must not run this path.
/// <para>
/// Before the migrations, on PostgreSQL outside Development (the API's own rule), it refuses
/// the master, a superuser or the owner of the database
/// (<see cref="DatabaseRoles.RequireMigrateLoginAsync"/>): run as the master, it would make
/// the master own the tables. It then exits 1 and applies nothing.
/// </para>
/// <para>
/// Then, under the same rule, it checks the database server's connection limit against the
/// engine's pools at a deploy's worst moment (<see cref="DatabaseConnectionGate"/>, T18's release
/// gate): it prints one line, <c>migrate: connections: usable U (...), needed N (...): ok</c>, or
/// the same with <c>failed (TOO FEW: ...)</c>, and then exits 1 and applies nothing.
/// </para>
/// <para>
/// After the migrations, on PostgreSQL, it applies H3 design §7 step 6b as the owner of
/// the tables (<see cref="DatabaseRoles.ApplyAppGrantsAsync"/>): the exact rights of
/// <c>dealoware_app</c> on every table, from <see cref="DatabaseTableGrants"/>. It exits 1
/// if that fails, for example when <c>dbroles</c> has not created the logins yet.
/// </para>
/// <para>
/// Right after the migrations it runs the search-text refill pass (T11 spec §9.4,
/// <see cref="RefillSearchTextAsync"/>), so the listings are searchable before the new
/// version starts. It exits 1 if the pass fails, or leaves stale listings that were last
/// changed before it started.
/// </para>
/// <para>
/// T62 (task document 2.9, 3.7): then the fill of the strategy copies
/// (<see cref="FillStrategyCopiesAsync"/>), so every Open or Paused negotiation an older release
/// started gets its own copy of the seller's listing copy before the new version serves. It
/// exits 1 if the fill fails.
/// </para>
/// </summary>
public static class DatabaseMigrateCommand
{
    public const string CommandName = "migrate";

    public static bool IsMigrateArgs(string[] args)
        => args.Length > 0
           && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The login check runs on PostgreSQL outside Development, the same rule as the API's
    /// privilege check. Development is <c>ASPNETCORE_ENVIRONMENT</c> or
    /// <c>DOTNET_ENVIRONMENT</c>, as for <c>dbroles</c>.
    /// </summary>
    public static bool ShouldCheckLogin(bool isPostgres, Func<string, string?> getEnv)
    {
        ArgumentNullException.ThrowIfNull(getEnv);
        return isPostgres
               && !string.Equals(getEnv("ASPNETCORE_ENVIRONMENT")?.Trim(), "Development", StringComparison.OrdinalIgnoreCase)
               && !string.Equals(getEnv("DOTNET_ENVIRONMENT")?.Trim(), "Development", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The connection check (<see cref="DatabaseConnectionGate"/>) runs under the same rule as the
    /// login check: on PostgreSQL unless <c>ASPNETCORE_ENVIRONMENT</c> or <c>DOTNET_ENVIRONMENT</c>
    /// says Development. That is close to, not exactly, the rule under which the engine sets its
    /// strict main pool size (<see cref="DatabaseProviderSelector.StrictMainPoolMaxSize"/>): the
    /// engine asks <c>IsDevelopment()</c>, where <c>ASPNETCORE_ENVIRONMENT</c> wins over
    /// <c>DOTNET_ENVIRONMENT</c>. The two differ only when the variables disagree, and then
    /// migrate skips the check; production's tasks set <c>ASPNETCORE_ENVIRONMENT=Production</c>.
    /// </summary>
    public static bool ShouldCheckConnections(bool isPostgres, Func<string, string?> getEnv)
        => ShouldCheckLogin(isPostgres, getEnv);

    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
            ?? Environment.GetEnvironmentVariable("DEALOWARE_CONNECTION_STRING")
            ?? "Data Source=dealoware.db";

        builder.Services.AddInfrastructure(connectionString);

        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();

        return await RunAsync(db, Console.Out, Environment.GetEnvironmentVariable, DatabaseConnectionGate.Production)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The migrate step on a database context already set up. <see cref="RunAsync(string[])"/>
    /// passes <see cref="DatabaseConnectionGate.Production"/>; tests pass another sum, to make it
    /// exceed a test server's limit.
    /// </summary>
    internal static async Task<int> RunAsync(
        DealowareDbContext db,
        TextWriter output,
        Func<string, string?> getEnv,
        DatabaseConnectionGate.Needs connectionNeeds)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(getEnv);
        ArgumentNullException.ThrowIfNull(connectionNeeds);

        if (ShouldCheckLogin(db.Database.IsNpgsql(), getEnv)
            && !await DatabaseRoles.RequireMigrateLoginAsync(
                (Npgsql.NpgsqlConnection)db.Database.GetDbConnection(), output).ConfigureAwait(false))
        {
            return 1;
        }

        // T18 (task document 5.4, the release gate; the owner's decisions of 22 Dec 2026): enough
        // connections for two copies' pools at once (one copy, pinned, plus one during a
        // blue-green deploy), before anything is written.
        if (ShouldCheckConnections(db.Database.IsNpgsql(), getEnv)
            && !await DatabaseConnectionGate.RequireEnoughAsync(
                (Npgsql.NpgsqlConnection)db.Database.GetDbConnection(), output, connectionNeeds).ConfigureAwait(false))
        {
            return 1;
        }

        await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db).ConfigureAwait(false);

        await output.WriteLineAsync("Database migrations applied.").ConfigureAwait(false);

        if (await RefillSearchTextAsync(db, output).ConfigureAwait(false) != 0)
        {
            return 1;
        }

        // T63c (task document 2.5): the built-in platform default strategies, before anything reads them.
        if (await SeedPlatformDefaultsAsync(db, output).ConfigureAwait(false) != 0)
        {
            return 1;
        }

        // T62 (task document 2.9): every open negotiation gets its own copy before the release serves.
        if (await FillStrategyCopiesAsync(db, output).ConfigureAwait(false) != 0)
        {
            return 1;
        }

        // T63f (task document 2.13): then every open negotiation's side without a copy gets its default.
        if (await GiveStrategyDefaultsAsync(db, output).ConfigureAwait(false) != 0)
        {
            return 1;
        }

        if (db.Database.IsNpgsql()
            && !await DatabaseRoles.ApplyAppGrantsAsync(
                (Npgsql.NpgsqlConnection)db.Database.GetDbConnection(), output).ConfigureAwait(false))
        {
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// T11 (spec §9.4): the refill pass, as the migrate step runs it. It always prints the
    /// pass's line, <c>Search text refilled: Listings=n, StaleLeft=m, StaleNew=k, SizesStale=s</c> (T18 added the last), and
    /// returns 1 on a fault (printed by its type only, never its text) or when
    /// <c>StaleLeft</c> is not 0; otherwise 0. <c>StaleNew</c> never fails the step: those
    /// rows are what an older release wrote while it still served, and the engine's own
    /// pass takes them.
    /// </summary>
    public static async Task<int> RefillSearchTextAsync(DealowareDbContext db, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);

        SearchTextRefillResult result;
        try
        {
            result = await SearchTextRefill.RunAsync(db, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await output.WriteLineAsync($"Search text refill failed: {ex.GetType().Name}").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync(result.Line).ConfigureAwait(false);
        return result.StaleLeft == 0 ? 0 : 1;
    }

    /// <summary>
    /// T63c (task document 2.5): the seed of the built-in platform default strategies, as the
    /// migrate step runs it (<see cref="PlatformDefaultSeed"/>). It prints the seed's line,
    /// <c>Platform default strategies seeded: Inserted=n</c> (a count only), and returns 0; on a
    /// fault it prints <c>Platform default seed failed: </c> and the fault's type only, never its
    /// text, and returns 1. A run again inserts nothing.
    /// </summary>
    public static async Task<int> SeedPlatformDefaultsAsync(DealowareDbContext db, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);

        PlatformDefaultSeedResult result;
        try
        {
            result = await PlatformDefaultSeed.RunAsync(db, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await output.WriteLineAsync($"Platform default seed failed: {ex.GetType().Name}").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync(result.Line).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// T62 (task document 2.9, 3.7): the fill of the strategy copies, as the migrate step runs it.
    /// It prints the fill's line, <c>Strategy copies filled: Negotiations=n, Copies=m</c>, and
    /// T62e's line for the originals' end times, <c>Strategy end times converted: Originals=n,
    /// Clamped=m</c> (counts only, never an ID), and returns 0; on a fault it prints
    /// <c>Strategy copy fill failed: </c> and the fault's type only, never its text, and returns
    /// 1. A run again skips what is already filled. <c>DEALOWARE_STRATEGY_FILL_DISABLED</c> turns
    /// off only the engine's background run, never this one.
    /// </summary>
    public static async Task<int> FillStrategyCopiesAsync(DealowareDbContext db, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);

        StrategyFillResult result;
        try
        {
            result = await StrategyFill.RunAsync(db, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await output.WriteLineAsync($"Strategy copy fill failed: {ex.GetType().Name}").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync(result.Line).ConfigureAwait(false);
        await output.WriteLineAsync(result.ConversionLine).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// T63f (E5.8, task document 2.13): the default fill's full pass, as the migrate step runs it
    /// (<see cref="DefaultStrategyFill"/>), after T62's fill and the seed: every Open or Paused
    /// negotiation, marked or not, each side without a copy given its default copy, and a not-set
    /// bit beside a value cleared. It prints <c>Strategy defaults given: Negotiations=n, Copies=m</c>
    /// (counts only, never an ID) and returns 0; on a fault it prints
    /// <c>Strategy defaults fill failed: </c> and the fault's type only, never its text, and
    /// returns 1. A run again gives nothing to a side that has a copy.
    /// <c>DEALOWARE_STRATEGY_FILL_DISABLED</c> turns off only the engine's background run, never
    /// this one.
    /// </summary>
    public static async Task<int> GiveStrategyDefaultsAsync(DealowareDbContext db, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(output);

        DefaultStrategyFillResult result;
        try
        {
            result = await DefaultStrategyFill.RunAsync(db, full: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await output.WriteLineAsync($"Strategy defaults fill failed: {ex.GetType().Name}").ConfigureAwait(false);
            return 1;
        }

        await output.WriteLineAsync(result.Line).ConfigureAwait(false);
        return 0;
    }
}

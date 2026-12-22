using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit.Abstractions;
using Roles = Dealoware.Api.Tests.DatabaseRolesPostgresTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18 gate on a real PostgreSQL 16 (the CI PostgreSQL job; skipped without <c>DB_HOST</c>): the
/// migrate step, as <c>dealoware_migrate</c> on a new database set up by <c>dbroles</c>, reads the
/// server's connection limit before anything is written. It uses
/// <see cref="DatabaseRolesPostgresTests"/>' set-up: the two logins are server-wide, and the
/// assembly runs one test at a time, so the two classes never meet.
/// </summary>
public class MigrateConnectionGatePostgresTests(ITestOutputHelper log)
{
    private static readonly DatabaseConnectionGate.Needs Production = DatabaseConnectionGate.Production;

    private static string? ProductionEnv(string name) => name == "ASPNETCORE_ENVIRONMENT" ? "Production" : null;

    private static string? DevelopmentEnv(string name) => name == "ASPNETCORE_ENVIRONMENT" ? "Development" : null;

    [PostgresOnlyFact]
    public async Task TheServer_HasEnoughConnections_TheStepPrintsItsLine_AndGoesOn()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);
        var server = await ServerLimitsAsync();
        log.WriteLine($"Server: max_connections {server.MaxConnections}, superuser_reserved_connections {server.SuperuserReserved}, reserved_connections {server.Reserved?.ToString() ?? "absent"}");

        using var output = new StringWriter();
        int code;
        int peak;
        await using (var db = MigrateContext(setup))
        {
            // The migrate step's own connections, sampled from the server while it runs.
            using var stop = new CancellationTokenSource();
            var sampler = PeakMigrateBackendsAsync(stop.Token);
            code = await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, Production);
            stop.Cancel();
            peak = await sampler;
        }

        var text = output.ToString();
        log.WriteLine(text);
        Assert.Equal(0, code);

        var expected = "migrate: " + DatabaseConnectionGate.Evaluate(server, Production).Step + ": ok";
        var lines = Lines(text);
        Assert.Equal(
            [
                "migrate: connect: ok",
                "migrate: the login is not a superuser, the master or the owner of the database: ok",
                expected,
                "Database migrations applied.",
            ],
            lines.Take(4));
        Assert.Contains("migrate: every step ok", lines);
        setup.AssertNothingSensitive(text);
        log.WriteLine($"The connections line: {expected}");
        log.WriteLine($"Peak backends of {DatabaseRoles.MigrateRole} during the step: {peak}");

        // CI's test server (ci.yml raises it to 300; PostgreSQL 16 reserves 3 for its superuser and 0 otherwise).
        if (server is { MaxConnections: 300, SuperuserReserved: 3, Reserved: 0 })
        {
            Assert.Equal(
                "migrate: connections: usable 297 (max_connections 300 - superuser_reserved_connections 3 - reserved_connections 0), "
                + "needed 84 (2 copies x (main pool 20 + speed counter 16) + migrate 1 + restore check 1 + margin 10): ok",
                expected);
        }

        Assert.InRange(peak, 1, DatabaseConnectionGate.MigrateConnections);
    }

    [PostgresOnlyFact]
    public async Task TooFew_PrintsTheNumbers_Exits1_AndAppliesNothing()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);
        var server = await ServerLimitsAsync();
        // A sum no test server meets: the same parts with more copies than its limit holds.
        var needs = Production with { Copies = server.MaxConnections / (Production.MainPool + Production.CounterPool) + 1 };
        Assert.True(needs.Total > server.Usable);

        using var output = new StringWriter();
        int code;
        await using (var db = MigrateContext(setup))
            code = await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, needs);

        var text = output.ToString();
        log.WriteLine(text);
        Assert.Equal(1, code);
        var lines = Lines(text);
        Assert.Equal(
            [
                "migrate: connect: ok",
                "migrate: the login is not a superuser, the master or the owner of the database: ok",
                "migrate: " + DatabaseConnectionGate.Evaluate(server, needs).Step + ": failed (" + DatabaseConnectionGate.TooFewReason + ")",
                "migrate: stopped at the first failure; nothing after it ran",
            ],
            lines);
        Assert.Contains($"usable {server.Usable} (max_connections {server.MaxConnections} - ", lines[2], StringComparison.Ordinal);
        Assert.Contains($"needed {needs.Total} ({needs.Copies} copies x (main pool 20 + speed counter 16) + migrate 1 + restore check 1 + margin 10): failed (TOO FEW: nothing was changed", lines[2], StringComparison.Ordinal);
        Assert.DoesNotContain("Database migrations applied.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Search text refilled", text, StringComparison.Ordinal);
        setup.AssertNothingSensitive(text);

        // Nothing was written: no history table, no table at all.
        await using var super = await Roles.OpenSuperAsync(Roles.Database);
        Assert.True(await Roles.ScalarAsync<bool>(super, "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL"));
        Assert.Equal(0L, await Roles.ScalarAsync<long>(super, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
    }

    [PostgresOnlyFact]
    public async Task InDevelopment_TheCheckIsSkipped()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);

        using var output = new StringWriter();
        int code;
        await using (var db = MigrateContext(setup))
            code = await DatabaseMigrateCommand.RunAsync(db, output, DevelopmentEnv, Production with { Copies = 100_000 });

        var text = output.ToString();
        log.WriteLine(text);
        Assert.Equal(0, code);
        Assert.DoesNotContain("connections:", text, StringComparison.Ordinal);
        Assert.Equal("Database migrations applied.", Lines(text)[0]);
        Assert.Contains("migrate: every step ok", Lines(text));
    }

    [PostgresOnlyFact]
    public async Task ASettingThatCannotBeRead_FailsClosed()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);

        // The server ends the session after it was opened: the first SHOW fails.
        using var output = new StringWriter();
        await using var connection = new NpgsqlConnection(setup.ConnectionString(DatabaseRoles.MigrateRole, setup.MigratePassword));
        await connection.OpenAsync();
        await using (var super = await Roles.OpenSuperAsync(Roles.Database))
        {
            await using var kill = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", super);
            kill.Parameters.AddWithValue("pid", connection.ProcessID);
            Assert.True((bool)(await kill.ExecuteScalarAsync())!);
        }

        var ex = await Record.ExceptionAsync(async () =>
            Assert.False(await DatabaseConnectionGate.RequireEnoughAsync(connection, output, Production)));

        var text = output.ToString();
        log.WriteLine(text);
        Assert.Null(ex);
        var lines = Lines(text);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("migrate: connections: the server's connection limit could not be read: failed (", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("; the check fails closed: nothing was changed and the release stops here)", lines[0], StringComparison.Ordinal);
        Assert.Equal("migrate: stopped at the first failure; nothing after it ran", lines[1]);
        setup.AssertNothingSensitive(text);
    }

    [PostgresOnlyFact]
    public async Task TheReader_ReadsTheThreeSettings_AsTheServerHasThem()
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        var read = await DatabaseConnectionGate.ReadAsync(super);
        var expected = await ServerLimitsAsync();

        Assert.Equal(expected, read);
        // reserved_connections came with PostgreSQL 16; an older server has none, read as absent.
        var version = int.Parse(await Roles.ScalarAsync<string>(super, "SHOW server_version_num"));
        if (version >= 160000)
            Assert.NotNull(read.Reserved);
        else
            Assert.Null(read.Reserved);
    }

    /// <summary>The context as the migrate task makes it: from a connection string, not a connection object.</summary>
    private static DealowareDbContext MigrateContext(Roles.Setup setup)
        => new(new DbContextOptionsBuilder<DealowareDbContext>()
            .UseNpgsql(setup.ConnectionString(DatabaseRoles.MigrateRole, setup.MigratePassword)).Options);

    /// <summary>The server's settings, read here with current_setting, apart from the code under test.</summary>
    private static async Task<DatabaseConnectionGate.ServerLimits> ServerLimitsAsync()
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        await using var cmd = new NpgsqlCommand(
            "SELECT current_setting('max_connections')::int, current_setting('superuser_reserved_connections')::int, "
            + "current_setting('reserved_connections', true)::int", super);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new DatabaseConnectionGate.ServerLimits(
            reader.GetInt32(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetInt32(2));
    }

    private static async Task<int> PeakMigrateBackendsAsync(CancellationToken stop)
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        var peak = 0;
        while (!stop.IsCancellationRequested)
        {
            await using (var cmd = new NpgsqlCommand(
                             "SELECT count(*) FROM pg_stat_activity WHERE usename = @user AND datname = @db", super))
            {
                cmd.Parameters.AddWithValue("user", DatabaseRoles.MigrateRole);
                cmd.Parameters.AddWithValue("db", Roles.Database);
                peak = Math.Max(peak, (int)(long)(await cmd.ExecuteScalarAsync(CancellationToken.None))!);
            }

            try
            {
                await Task.Delay(5, stop);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return peak;
    }

    private static string[] Lines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

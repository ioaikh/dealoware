using System.Data;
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

    private const string LoginLine = "migrate: the login is not a superuser, the master or the owner of the database: ok";

    [PostgresOnlyFact]
    public async Task TheServer_HasEnoughConnections_TheStepPrintsItsLine_AndGoesOn()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);
        var server = await ServerLimitsAsync();
        log.WriteLine($"Server: max_connections {server.MaxConnections}, superuser_reserved_connections {server.SuperuserReserved}, reserved_connections {server.Reserved?.ToString() ?? "absent"}");

        // The migrate step's own connections, proved two ways. (1) The server enforces it: the
        // migrate login may hold at most MigrateConnections at once while the step runs, so a
        // second connection of the step would be refused (53300) and the step would fail. No
        // timing is involved; the wait first lets dbroles' own migrate session end.
        await WaitForNoMigrateBackendsAsync();
        await SetMigrateConnectionLimitAsync(DatabaseConnectionGate.MigrateConnections);
        using var output = new StringWriter();
        int code;
        int peak;
        try
        {
            await using var db = MigrateContext(setup);
            // (2) Sampled from the server, for the log: the sampler takes its first sample before
            // the step starts and its last after the step ends, while the step's one connection
            // (opened by the login check and held to the end) is still open, so it cannot miss it.
            using var stop = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sampler = PeakMigrateBackendsAsync(started, stop.Token);
            await started.Task;
            code = await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, Production);
            Assert.Equal(ConnectionState.Open, db.Database.GetDbConnection().State);
            stop.Cancel();
            peak = await sampler;
        }
        finally
        {
            await SetMigrateConnectionLimitAsync(-1);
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
                + "needed 52 (2 copies x (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10): ok",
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
        var rightsBefore = await RolesAndRightsAsync();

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
        Assert.Contains($"needed {needs.Total} ({needs.Copies} copies x (main pool 12 + speed counter 8) + migrate 1 + restore check 1 + margin 10): failed (TOO FEW: nothing was changed", lines[2], StringComparison.Ordinal);
        Assert.DoesNotContain("Database migrations applied.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Search text refilled", text, StringComparison.Ordinal);
        setup.AssertNothingSensitive(text);

        // Nothing was written: no history table, no table at all, and the roles and every right
        // exactly as before the step.
        await using var super = await Roles.OpenSuperAsync(Roles.Database);
        Assert.True(await Roles.ScalarAsync<bool>(super, "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL"));
        Assert.Equal(0L, await Roles.ScalarAsync<long>(super, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
        var rightsAfter = await RolesAndRightsAsync();
        Assert.Contains(rightsBefore, r => r.StartsWith($"role {DatabaseRoles.MigrateRole} ", StringComparison.Ordinal));
        Assert.Contains(rightsBefore, r => r.StartsWith($"role {DatabaseRoles.AppRole} ", StringComparison.Ordinal));
        Assert.Contains(rightsBefore, r => r.StartsWith("schema public ", StringComparison.Ordinal));
        Assert.Equal(rightsBefore, rightsAfter);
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
    public async Task ASettingThatCannotBeRead_ThroughTheMigrateStep_Exits1_AndAppliesNothing()
    {
        var setup = await Roles.NewDatabaseAsync();
        Assert.True((await Roles.ApplyAsync(setup)).Ok);

        // The step itself (RunAsync), not the gate alone: right after the login check's line, the
        // server ends the step's session and waits until it is gone, so the gate's first SHOW fails.
        await using var super = await Roles.OpenSuperAsync(database: null);
        int code;
        var ended = false;
        NpgsqlConnection? step = null;
        using var output = new LineWatcher(line =>
        {
            if (line != LoginLine)
                return;
            using var kill = new NpgsqlCommand("SELECT pg_terminate_backend(@pid, 10000)", super);
            kill.Parameters.AddWithValue("pid", step!.ProcessID);
            ended = (bool)kill.ExecuteScalar()!;
        });
        await using (var db = MigrateContext(setup))
        {
            step = (NpgsqlConnection)db.Database.GetDbConnection();
            code = await DatabaseMigrateCommand.RunAsync(db, output, ProductionEnv, Production);
        }

        var text = output.ToString();
        log.WriteLine(text);
        Assert.True(ended, "the step's session was ended after the login check");
        Assert.Equal(1, code);
        var lines = Lines(text);
        Assert.Equal(4, lines.Length);
        Assert.Equal("migrate: connect: ok", lines[0]);
        Assert.Equal(LoginLine, lines[1]);
        Assert.StartsWith("migrate: connections: the server's connection limit could not be read: failed (", lines[2], StringComparison.Ordinal);
        Assert.EndsWith("; the check fails closed: nothing was changed and the release stops here)", lines[2], StringComparison.Ordinal);
        Assert.Equal("migrate: stopped at the first failure; nothing after it ran", lines[3]);
        Assert.DoesNotContain("Database migrations applied.", text, StringComparison.Ordinal);
        setup.AssertNothingSensitive(text);

        await using var check = await Roles.OpenSuperAsync(Roles.Database);
        Assert.True(await Roles.ScalarAsync<bool>(check, "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NULL"));
        Assert.Equal(0L, await Roles.ScalarAsync<long>(check, "SELECT count(*) FROM pg_tables WHERE schemaname = 'public'"));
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

    /// <summary>
    /// The most backends of the migrate login seen at once, every 5 ms. It signals
    /// <paramref name="started"/> after its first sample and takes one more after
    /// <paramref name="stop"/>, so the step runs wholly between a first and a last sample. A
    /// connection opened and closed between two samples could be missed; the role's connection
    /// limit in the test that uses this is the proof that does not depend on timing.
    /// </summary>
    private static async Task<int> PeakMigrateBackendsAsync(TaskCompletionSource started, CancellationToken stop)
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        var peak = 0;
        while (true)
        {
            var last = stop.IsCancellationRequested;
            peak = Math.Max(peak, await MigrateBackendsAsync(super, anyDatabase: false));
            started.TrySetResult();
            if (last)
                return peak;

            try
            {
                await Task.Delay(5, stop);
            }
            catch (OperationCanceledException)
            {
                // One more sample, then done.
            }
        }
    }

    private static async Task<int> MigrateBackendsAsync(NpgsqlConnection super, bool anyDatabase)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE usename = @user AND (@any OR datname = @db)", super);
        cmd.Parameters.AddWithValue("user", DatabaseRoles.MigrateRole);
        cmd.Parameters.AddWithValue("any", anyDatabase);
        cmd.Parameters.AddWithValue("db", Roles.Database);
        return (int)(long)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Waits until no session of the migrate login is left (dbroles' own ends as its client closes).</summary>
    private static async Task WaitForNoMigrateBackendsAsync()
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (await MigrateBackendsAsync(super, anyDatabase: true) > 0)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "a session of the migrate login did not end");
            await Task.Delay(20);
        }
    }

    /// <summary>The migrate login's connection limit (-1: none). The roles are made again by each test's set-up.</summary>
    private static async Task SetMigrateConnectionLimitAsync(int limit)
    {
        await using var super = await Roles.OpenSuperAsync(database: null);
        await using (var cmd = new NpgsqlCommand($"ALTER ROLE {DatabaseRoles.MigrateRole} CONNECTION LIMIT {limit}", super))
            await cmd.ExecuteNonQueryAsync();
        Assert.Equal(limit, await Roles.ScalarAsync<int>(super,
            $"SELECT rolconnlimit FROM pg_roles WHERE rolname = '{DatabaseRoles.MigrateRole}'"));
    }

    /// <summary>
    /// The test's logins and every right in the test database, one line each, sorted: the roles'
    /// attributes and memberships, the database's and every schema's owner and rights, every
    /// relation's owner and rights, and the default rights.
    /// </summary>
    private static async Task<List<string>> RolesAndRightsAsync()
    {
        const string sql =
            """
            WITH names AS (SELECT unnest(@names::text[]) AS rolname),
                 roles AS (SELECT r.* FROM pg_roles r JOIN names n USING (rolname))
            SELECT 'role ' || r.rolname || ' super=' || r.rolsuper || ' inherit=' || r.rolinherit
                   || ' createrole=' || r.rolcreaterole || ' createdb=' || r.rolcreatedb || ' login=' || r.rolcanlogin
                   || ' replication=' || r.rolreplication || ' bypassrls=' || r.rolbypassrls || ' connlimit=' || r.rolconnlimit
                   || ' validuntil=' || coalesce(r.rolvaliduntil::text, '') || ' config=' || coalesce(array_to_string(r.rolconfig, ','), '')
            FROM roles r
            UNION ALL
            SELECT 'member ' || m.roleid::regrole || ' <- ' || m.member::regrole || ' admin=' || m.admin_option
                   || ' inherit=' || m.inherit_option || ' set=' || m.set_option
            FROM pg_auth_members m
            WHERE m.roleid IN (SELECT oid FROM roles) OR m.member IN (SELECT oid FROM roles)
            UNION ALL
            SELECT 'database ' || d.datname || ' owner=' || d.datdba::regrole || ' acl=' || coalesce(d.datacl::text, '')
            FROM pg_database d WHERE d.datname = current_database()
            UNION ALL
            SELECT 'schema ' || s.nspname || ' owner=' || s.nspowner::regrole || ' acl=' || coalesce(s.nspacl::text, '')
            FROM pg_namespace s WHERE s.nspname NOT LIKE 'pg\_%' AND s.nspname <> 'information_schema'
            UNION ALL
            SELECT 'relation ' || c.oid::regclass || ' kind=' || c.relkind::text || ' owner=' || c.relowner::regrole
                   || ' acl=' || coalesce(c.relacl::text, '')
            FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace
            WHERE s.nspname NOT LIKE 'pg\_%' AND s.nspname <> 'information_schema'
            UNION ALL
            SELECT 'default ' || a.defaclrole::regrole || ' in ' || coalesce(a.defaclnamespace::regnamespace::text, '')
                   || ' ' || a.defaclobjtype::text || ' acl=' || coalesce(a.defaclacl::text, '')
            FROM pg_default_acl a
            ORDER BY 1
            """;
        await using var super = await Roles.OpenSuperAsync(Roles.Database);
        await using var cmd = new NpgsqlCommand(sql, super);
        cmd.Parameters.AddWithValue("names", new[] { DatabaseRoles.AppRole, DatabaseRoles.MigrateRole, Roles.Master });
        var rows = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(reader.GetString(0));
        return rows;
    }

    /// <summary>A writer that runs <c>afterLine</c> after each line is written, before the step goes on.</summary>
    private sealed class LineWatcher(Action<string?> afterLine) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            Write(value);
            WriteLine();
            afterLine(value);
        }

        public override Task WriteLineAsync(string? value)
        {
            WriteLine(value);
            return Task.CompletedTask;
        }
    }

    private static string[] Lines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

using System.Globalization;
using Dealoware.Infrastructure.Speed;
using Npgsql;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T18's release gate for the connection pools (task document 5.4, "The main pool"), enforced by
/// the <c>migrate</c> step itself (the owner's decision of 22 Dec 2026). Before any migration or
/// role step writes anything, it reads the database server's connection limit and compares what
/// is usable with what the engine can hold at the worst moment of a release. Too few: it prints
/// the numbers with <c>TOO FEW</c>, and <c>migrate</c> exits 1 with nothing changed, so the release
/// stops at its migrate step and the copies already running keep serving.
/// <para>
/// Usable = <c>max_connections</c> − <c>superuser_reserved_connections</c> −
/// <c>reserved_connections</c> (PostgreSQL 16; read as 0 on a server that has no such setting).
/// Needed = copies × (main pool + speed counter pool) + migrate + restore check + margin.
/// </para>
/// </summary>
public static class DatabaseConnectionGate
{
    /// <summary>
    /// The engine's copies at once, at worst: production runs one engine service (it also serves
    /// the admin console) at one copy at steady state, because the infra pins the service's
    /// autoscaling to <c>maxTaskCount</c> 1 (the infra pin, checked in the infra repo's CI; the
    /// owner's decision of 22 December 2026, option (a)); and its deployment is blue-green with
    /// <c>maximumPercent</c> 200, so a deploy starts one more copy before the old one stops: two
    /// at once. Should the pin ever allow more copies, this number must follow it, or the check
    /// passes while the copies could exceed the server's limit.
    /// </summary>
    public const int DeployCopies = 2;

    /// <summary>
    /// The <c>migrate</c> step's own connections: one. Every part of it (the login check, this
    /// check, the migrations, the search-text refill and the rights) runs on the one connection
    /// of its <see cref="DealowareDbContext"/>, one statement after another; the process starts no
    /// hosted service and never takes the speed counter. EF Core opens a second, short connection
    /// to the server's maintenance database only to create a database that does not exist yet,
    /// which a release never does.
    /// </summary>
    public const int MigrateConnections = 1;

    /// <summary>
    /// The restore check's connections on this server: one. The restore test runs <c>dbcheck</c>
    /// against the live database with one unpooled connection (<c>DatabaseCheckCommand</c>,
    /// <c>Pooling=false</c>); its other run is against a copy restored to another server.
    /// </summary>
    public const int RestoreCheckConnections = 1;

    /// <summary>
    /// Room for what the sum does not name: RDS's own <c>rdsadmin</c> sessions, which count
    /// against <c>max_connections</c>; an operator's <c>psql</c> session; the <c>dbroles</c>
    /// one-shot; and a connection the server has not yet freed after its client left.
    /// </summary>
    public const int Margin = 10;

    /// <summary>
    /// The parts of the sum. <see cref="Production"/> is the only set production uses; tests pass
    /// another to make the sum exceed a test server's limit. Nothing in configuration sets it.
    /// </summary>
    public sealed record Needs(int Copies, int MainPool, int CounterPool, int Migrate, int RestoreCheck, int Margin)
    {
        public int Total => Copies * (MainPool + CounterPool) + Migrate + RestoreCheck + Margin;

        public string Describe()
            => string.Create(CultureInfo.InvariantCulture,
                $"needed {Total} ({Copies} copies x (main pool {MainPool} + speed counter {CounterPool}) + migrate {Migrate} + restore check {RestoreCheck} + margin {Margin})");
    }

    /// <summary>
    /// The sum for production, from the constants that set the pools. The main pool is
    /// <see cref="DatabaseProviderSelector.StrictMainPoolMaxSize"/>: production's engine connects
    /// through <c>DB_*</c> (<c>DB_HOST</c> set), and on that path the selector always sets the
    /// pool to that size; a connection string's own size is read only when <c>DB_HOST</c> is not
    /// set. The migrate task cannot see the service's settings in any case (its own task, its own
    /// login). The counter's pool is <see cref="SpeedCounter.MaxConnections"/>, set whatever the
    /// connection string says.
    /// </summary>
    public static Needs Production { get; } = new(
        DeployCopies,
        DatabaseProviderSelector.StrictMainPoolMaxSize,
        SpeedCounter.MaxConnections,
        MigrateConnections,
        RestoreCheckConnections,
        Margin);

    /// <summary>The server's three settings; <paramref name="Reserved"/> is null where the server has no such setting.</summary>
    public sealed record ServerLimits(int MaxConnections, int SuperuserReserved, int? Reserved)
    {
        public int Usable => MaxConnections - SuperuserReserved - (Reserved ?? 0);

        public string Describe()
            => string.Create(CultureInfo.InvariantCulture,
                $"usable {Usable} (max_connections {MaxConnections} - superuser_reserved_connections {SuperuserReserved} - reserved_connections {Reserved ?? 0}{(Reserved is null ? " (not on this server)" : "")})");
    }

    /// <summary>The decision and the step's text (without the writer's prefix and result).</summary>
    public sealed record Verdict(bool Enough, string Step);

    /// <summary>The reason printed with <c>failed</c> when the server has too few connections.</summary>
    public const string TooFewReason =
        "TOO FEW: nothing was changed and the release stops here; the owner decides between a larger "
        + "database class (its max_connections follows its memory) and smaller pools";

    /// <summary>Pure decision: enough when the usable connections are at least the sum, margin included.</summary>
    public static Verdict Evaluate(ServerLimits server, Needs needs)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(needs);
        return new Verdict(server.Usable >= needs.Total, $"connections: {server.Describe()}, {needs.Describe()}");
    }

    /// <summary>
    /// Reads the server's limit on <paramref name="connection"/> (opened if needed) and prints one
    /// line: <c>migrate: connections: usable U (...), needed N (...): ok</c>, or the same with
    /// <c>failed (TOO FEW: ...)</c>. A setting that cannot be read fails closed: one line saying so,
    /// with an error code or a type, never the driver's message. On failure the writer's last line
    /// says nothing after it ran.
    /// </summary>
    /// <returns>True when the server has enough connections.</returns>
    public static async Task<bool> RequireEnoughAsync(
        NpgsqlConnection connection,
        TextWriter output,
        Needs needs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(needs);
        var steps = new DatabaseStepWriter(output, "migrate");

        ServerLimits server;
        try
        {
            server = await ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await steps.ReportAsync(
                "connections: the server's connection limit could not be read",
                $"{DatabaseStepWriter.Describe(ex)}; the check fails closed: nothing was changed and the release stops here")
                .ConfigureAwait(false);
            return steps.Finish(false);
        }

        var verdict = Evaluate(server, needs);
        await steps.ReportAsync(verdict.Step, verdict.Enough ? null : TooFewReason).ConfigureAwait(false);
        return verdict.Enough || steps.Finish(false);
    }

    /// <summary>The three settings, by <c>SHOW</c>; <c>reserved_connections</c> may be missing (before PostgreSQL 16).</summary>
    public static async Task<ServerLimits> ReadAsync(NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var max = ParseSetting(await ShowAsync(connection, "max_connections", cancellationToken).ConfigureAwait(false));
        var superuser = ParseSetting(await ShowAsync(connection, "superuser_reserved_connections", cancellationToken).ConfigureAwait(false));
        int? reserved;
        try
        {
            reserved = ParseSetting(await ShowAsync(connection, "reserved_connections", cancellationToken).ConfigureAwait(false));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedObject)
        {
            reserved = null;
        }

        return new ServerLimits(max, superuser, reserved);
    }

    /// <summary>A setting's text as a whole number of connections, or a step failure.</summary>
    public static int ParseSetting(string? text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw new DatabaseStepException("a connection setting is not a whole number");
        return value;
    }

    private static async Task<string?> ShowAsync(NpgsqlConnection connection, string setting, CancellationToken cancellationToken)
    {
        // The names are fixed above; SHOW takes no parameter.
        await using var cmd = new NpgsqlCommand("SHOW " + setting, connection);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }
}

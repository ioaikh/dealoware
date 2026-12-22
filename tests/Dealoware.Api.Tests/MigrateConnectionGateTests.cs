using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Tests;

/// <summary>
/// T18 gate (task document 5.4, the release gate, enforced by <c>migrate</c> since the owner's
/// decision of 22 Dec 2026): the sum, the server's usable connections, the line, and when the
/// check runs. No database needed; the PostgreSQL side is <see cref="MigrateConnectionGatePostgresTests"/>.
/// </summary>
public class MigrateConnectionGateTests
{
    private static readonly DatabaseConnectionGate.Needs Production = DatabaseConnectionGate.Production;

    [Fact]
    public void Production_TakesThePoolsFromTheConstantsThatSetThem()
    {
        Assert.Equal(DatabaseConnectionGate.DeployCopies, Production.Copies);
        Assert.Equal(DatabaseProviderSelector.StrictMainPoolMaxSize, Production.MainPool);
        Assert.Equal(SpeedCounter.MaxConnections, Production.CounterPool);
        Assert.Equal(DatabaseConnectionGate.MigrateConnections, Production.Migrate);
        Assert.Equal(DatabaseConnectionGate.RestoreCheckConnections, Production.RestoreCheck);
        Assert.Equal(DatabaseConnectionGate.Margin, Production.Margin);

        // Pinned: a change to a pool or a part of the sum changes this test and the release note.
        Assert.Equal(2, Production.Copies);
        Assert.Equal(20, Production.MainPool);
        Assert.Equal(16, Production.CounterPool);
        Assert.Equal(1, Production.Migrate);
        Assert.Equal(1, Production.RestoreCheck);
        Assert.Equal(10, Production.Margin);
        Assert.Equal(2 * (20 + 16) + 1 + 1 + 10, Production.Total);
        Assert.Equal(84, Production.Total);
    }

    [Theory]
    // Production's server: max_connections at most about 112 on db.t3.micro.
    [InlineData(112, 3, 0, 109, true)]
    [InlineData(112, 3, null, 109, true)]
    // PostgreSQL's default of 100 (the CI rehearsals) and CI's test server (300).
    [InlineData(100, 3, 0, 97, true)]
    [InlineData(300, 3, 0, 297, true)]
    // The edge: usable equal to the sum is enough; one fewer is not.
    [InlineData(87, 3, 0, 84, true)]
    [InlineData(86, 3, 0, 83, false)]
    [InlineData(86, 3, null, 83, false)]
    // reserved_connections is taken off.
    [InlineData(90, 3, 3, 84, true)]
    [InlineData(90, 3, 4, 83, false)]
    // A server with no room at all.
    [InlineData(5, 3, 2, 0, false)]
    public void Usable_IsMaxLessBothReserves_AndEnoughWhenAtLeastTheSum(
        int max, int superuser, int? reserved, int usable, bool enough)
    {
        var server = new DatabaseConnectionGate.ServerLimits(max, superuser, reserved);

        Assert.Equal(usable, server.Usable);
        Assert.Equal(enough, DatabaseConnectionGate.Evaluate(server, Production).Enough);
    }

    [Fact]
    public void TheLine_NamesEveryNumber()
    {
        var verdict = DatabaseConnectionGate.Evaluate(new DatabaseConnectionGate.ServerLimits(112, 3, 0), Production);

        Assert.True(verdict.Enough);
        Assert.Equal(
            "connections: usable 109 (max_connections 112 - superuser_reserved_connections 3 - reserved_connections 0), "
            + "needed 84 (2 copies x (main pool 20 + speed counter 16) + migrate 1 + restore check 1 + margin 10)",
            verdict.Step);
    }

    [Fact]
    public void TheLine_SaysWhenTheServerHasNoReservedConnectionsSetting()
    {
        var verdict = DatabaseConnectionGate.Evaluate(new DatabaseConnectionGate.ServerLimits(100, 3, null), Production);

        Assert.True(verdict.Enough);
        Assert.StartsWith(
            "connections: usable 97 (max_connections 100 - superuser_reserved_connections 3 - reserved_connections 0 (not on this server)), needed 84 ",
            verdict.Step, StringComparison.Ordinal);
    }

    [Fact]
    public void TooFew_SaysNothingChanged_AndWhatTheOwnerDecides()
    {
        Assert.StartsWith("TOO FEW: ", DatabaseConnectionGate.TooFewReason, StringComparison.Ordinal);
        Assert.Contains("nothing was changed", DatabaseConnectionGate.TooFewReason, StringComparison.Ordinal);
        Assert.Contains("the owner decides", DatabaseConnectionGate.TooFewReason, StringComparison.Ordinal);
        Assert.Contains("a larger database class", DatabaseConnectionGate.TooFewReason, StringComparison.Ordinal);
        Assert.Contains("smaller pools", DatabaseConnectionGate.TooFewReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("100", 100)]
    [InlineData("0", 0)]
    [InlineData("5000", 5000)]
    public void ASetting_IsAWholeNumber(string text, int expected)
        => Assert.Equal(expected, DatabaseConnectionGate.ParseSetting(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData(" 5")]
    [InlineData("1e3")]
    [InlineData("12.5")]
    [InlineData("99999999999")]
    public void ASettingThatIsNotAWholeNumber_FailsClosed(string? text)
    {
        var ex = Assert.Throws<DatabaseStepException>(() => DatabaseConnectionGate.ParseSetting(text));
        Assert.Equal("a connection setting is not a whole number", ex.Message);
    }

    [Theory]
    [InlineData(true, "Production", null, true)]
    [InlineData(true, null, null, true)]
    [InlineData(true, "Staging", "Production", true)]
    [InlineData(true, "Development", null, false)]
    [InlineData(true, null, "Development", false)]
    [InlineData(true, " development ", null, false)]
    [InlineData(false, "Production", null, false)]
    [InlineData(false, null, null, false)]
    public void TheCheck_RunsOnPostgresOutsideDevelopment_AsTheLoginCheck(bool postgres, string? aspnet, string? dotnet, bool expected)
    {
        var env = new Dictionary<string, string?> { ["ASPNETCORE_ENVIRONMENT"] = aspnet, ["DOTNET_ENVIRONMENT"] = dotnet };
        Assert.Equal(expected, DatabaseMigrateCommand.ShouldCheckConnections(postgres, n => env.GetValueOrDefault(n)));
        Assert.Equal(DatabaseMigrateCommand.ShouldCheckLogin(postgres, n => env.GetValueOrDefault(n)),
            DatabaseMigrateCommand.ShouldCheckConnections(postgres, n => env.GetValueOrDefault(n)));
    }

    [Fact]
    public async Task AServerThatCannotBeReached_FailsClosed_WithOneClearLine()
    {
        using var output = new StringWriter();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        const string password = "not-a-real-password-for-the-gate-test";
        await using var connection = new Npgsql.NpgsqlConnection(new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = 1, Database = "dealoware", Username = "dealoware", Password = password, Timeout = 5,
        }.ConnectionString);

        Assert.False(await DatabaseConnectionGate.RequireEnoughAsync(connection, output, Production, timeout.Token));

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("migrate: connections: the server's connection limit could not be read: failed (", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("; the check fails closed: nothing was changed and the release stops here)", lines[0], StringComparison.Ordinal);
        Assert.Equal("migrate: stopped at the first failure; nothing after it ran", lines[1]);
        Assert.DoesNotContain(password, output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheMigrateStep_ChecksTheConnectionsAfterTheLogin_BeforeTheMigrations_AndStops()
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!, "src/Dealoware.Api/DatabaseMigrateCommand.cs"));
        var login = source.IndexOf("await DatabaseRoles.RequireMigrateLoginAsync(", StringComparison.Ordinal);
        var gate = source.IndexOf("await DatabaseConnectionGate.RequireEnoughAsync(", StringComparison.Ordinal);
        var stop = source.IndexOf("return 1;", gate, StringComparison.Ordinal);
        var migrations = source.IndexOf("await DatabaseSchemaBootstrap.ApplyMigrationsAsync(", StringComparison.Ordinal);

        Assert.True(login >= 0 && gate > login && migrations > gate, "the connection check must come after the login check and before the migrations");
        Assert.True(stop > gate && stop < migrations, "too few connections must stop migrate before the migrations");
        Assert.Contains("ShouldCheckConnections(db.Database.IsNpgsql(), getEnv)", source, StringComparison.Ordinal);
        // The command line's path passes production's sum; nothing in configuration changes it.
        Assert.Contains(
            "RunAsync(db, Console.Out, Environment.GetEnvironmentVariable, DatabaseConnectionGate.Production)",
            source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnSqlite_TheCheckIsSkipped_EvenOutsideDevelopment()
    {
        await using var connection = new SqliteConnection("Data Source=MigrateConnectionGate_Sqlite;Mode=Memory;Cache=Shared");
        await connection.OpenAsync();
        await using var db = new DealowareDbContext(new DbContextOptionsBuilder<DealowareDbContext>().UseSqlite(connection).Options);
        using var output = new StringWriter();
        var env = new Dictionary<string, string?> { ["ASPNETCORE_ENVIRONMENT"] = "Production" };

        // A sum no server could meet: the check would refuse it if it ran.
        var code = await DatabaseMigrateCommand.RunAsync(db, output, n => env.GetValueOrDefault(n), Production with { Copies = 100_000 });

        Assert.Equal(0, code);
        Assert.DoesNotContain("connections:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("Database migrations applied.", output.ToString(), StringComparison.Ordinal);
    }
}

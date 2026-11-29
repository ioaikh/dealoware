using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.SearchProof;

/// <summary>
/// The scratch PostgreSQL database of the proof. Its connection string is read from the
/// setting <see cref="ConnectionSetting"/>, never from the command line, and is never written
/// to any output.
/// </summary>
public sealed class ProofDatabase
{
    /// <summary>The environment setting that holds the connection string of the scratch database.</summary>
    public const string ConnectionSetting = "PROOF_DB";

    /// <summary>The five tables that hold a listing.</summary>
    public static readonly IReadOnlyList<string> ListingTables = ["Artifacts", "SubjectEntities", "EntityProperties", "ArtifactValues", "TimePeriods"];

    public string ConnectionString { get; }

    public ProofDatabase(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            // Long statements: the fill, the index builds and the counts run for minutes.
            CommandTimeout = 0,
            // A failure must never echo a value of the connection.
            IncludeErrorDetail = false
        };
        ConnectionString = builder.ConnectionString;
    }

    public static ProofDatabase FromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable(ConnectionSetting);
        if (string.IsNullOrWhiteSpace(value))
            throw new ProofException($"Set {ConnectionSetting} to the connection string of the scratch PostgreSQL database.");
        return new ProofDatabase(value);
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    public DealowareDbContext Context()
        => new(new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken = default, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await ExecuteAsync(connection, sql, cancellationToken, parameters);
    }

    public static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken = default, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<T> ScalarAsync<T>(string sql, CancellationToken cancellationToken = default, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await ScalarAsync<T>(connection, sql, cancellationToken, parameters);
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, CancellationToken cancellationToken = default, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return (T)Convert.ChangeType(result!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The rows of <paramref name="sql"/>, each as its columns.</summary>
    public static async Task<List<object?[]>> RowsAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken = default, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters)
            command.Parameters.Add(new NpgsqlParameter(name, value));
        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }
}

/// <summary>A step of the proof that cannot go on; its message holds no private value.</summary>
public sealed class ProofException(string message) : Exception(message);

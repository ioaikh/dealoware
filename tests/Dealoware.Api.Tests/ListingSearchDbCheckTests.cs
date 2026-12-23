using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11-57 (spec §12.4): the database check and the refill. The restore test compares the
/// live database, read some minutes after the cutoff, with its copy restored to the cutoff.
/// The refill pass writes the search columns without moving <c>UpdatedAt</c>, so the
/// check's hash of a listing leaves them out. Runs in the PostgreSQL CI job, by this class's
/// name; <c>dbcheck</c> is PostgreSQL only.
/// </summary>
public class ListingSearchDbCheckTests
{
    private const string PostgresOnly = "The database check runs on PostgreSQL only; DB_HOST is not set.";
    private const string Live = "dealoware_t11a_check_live";
    private const string Copy = "dealoware_t11a_check_copy";

    private static readonly DateTimeOffset Cutoff = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Kept = Guid.Parse("7a11a057-0000-4000-8000-000000000001");
    private static readonly Guid Renamed = Guid.Parse("7a11a057-0000-4000-8000-000000000002");

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_57_AListingRefilledAfterTheCutoff_HasTheSameHashOnBothSides_AndTheOutputKeepsItsShape()
    {
        foreach (var database in new[] { Live, Copy })
        {
            await ListingSearchDatabase.RecreatePostgresAsync(database);
            await using var db = Context(database);
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(db);
            // Two listings as the previous release writes them, before the cutoff: stale.
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, Kept, "owner-kept", "Heirloom clock",
                property: ("maker", "Ansonia"), createdAt: "2026-11-30T09:00:00.0000000Z");
            await ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, Renamed, "owner-renamed", "Oak bench",
                createdAt: "2026-11-30T09:05:00.0000000Z");
        }

        // On the live database, after the cutoff, the refill pass fills both. The copy holds
        // them as they were at the cutoff.
        await using (var db = Context(Live))
        {
            Assert.Equal(new SearchTextRefillResult(2, 0, 0), await SearchTextRefill.RunAsync(db));
            Assert.True((await ListingSearchSupport.RowAsync(db, Kept)).InStep);
        }

        var live = await CheckAsync(Live);
        var copy = await CheckAsync(Copy);
        Assert.Equal(copy.ToJson(), live.ToJson());
        var listings = live.Tables.Single(t => t.Table == "Artifacts");
        Assert.Equal(2, listings.Rows);
        Assert.Equal(2, listings.Known.Count);

        // The hash is of every column but the five search columns and the three size columns
        // (T18 spec §2.8): on the copy, with no search text and no sizes, the same as the row's
        // columns without them, read one by one.
        var expected = Sha256(await RowWithoutSearchColumnsAsync(Copy, Kept));
        Assert.Contains(listings.Known, k => k.RowSha256 == expected);

        // A listing whose name is changed after the cutoff drops out of the live side, as before.
        await using (var db = Context(Live))
        {
            await ListingSearchSupport.RenameAsThePreviousReleaseAsync(db, Renamed, "Oak garden bench", Cutoff.AddMinutes(7));
            await SearchTextRefill.RunAsync(db);
        }

        live = await CheckAsync(Live);
        var liveListings = live.Tables.Single(t => t.Table == "Artifacts");
        var copyListings = copy.Tables.Single(t => t.Table == "Artifacts");
        Assert.Single(liveListings.Known);
        Assert.Equal(2, copyListings.Known.Count);
        Assert.All(liveListings.Known, k => Assert.Contains(k, copyListings.Known));

        // The output keeps its shape: the same tables, the same fields, hashes only.
        Assert.Equal(DatabaseCheck.CreatedColumns.Count, live.Tables.Count);
        using var doc = JsonDocument.Parse(live.ToJson());
        Assert.Equal(["check", "cutoff", "migration", "tables"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        foreach (var table in doc.RootElement.GetProperty("tables").EnumerateArray())
        {
            Assert.Equal(["table", "createdColumn", "changedColumns", "hardDeletes", "rows", "uncutRows", "known"], table.EnumerateObject().Select(p => p.Name));
            foreach (var known in table.GetProperty("known").EnumerateArray())
                Assert.Equal(["keySha256", "rowSha256"], known.EnumerateObject().Select(p => p.Name));
        }

        Assert.DoesNotContain("Heirloom", live.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T11_57_TheCheck_LeavesOutOfAListingsHashExactlyTheFiveSearchColumnsAndTheThreeSizeColumns()
    {
        // T18 adds the three size columns the refill pass writes without moving UpdatedAt.
        // T62 adds the Negotiations entry (StrategyStartMigrationTests); the listings' is looked up by its key.
        Assert.Equal(
            ["SearchDescriptions", "SearchNames", "SearchProperties", "SearchTextVersion", "SearchWords", "StoredBytes", "StoredParts", "StoredSizeVersion"],
            DatabaseCheck.UnhashedColumns["Artifacts"].Order(StringComparer.Ordinal));
    }

    // ---- Helpers -------------------------------------------------------------------------------

    /// <summary>The row's text from its columns but the search and size ones, built here column by column.</summary>
    private static async Task<string> RowWithoutSearchColumnsAsync(string database, Guid id)
    {
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(database));
        await connection.OpenAsync();
        var columns = new List<string>();
        await using (var cmd = new NpgsqlCommand(
                         "SELECT attname FROM pg_attribute WHERE attrelid = '\"Artifacts\"'::regclass AND attnum > 0 AND NOT attisdropped ORDER BY attnum",
                         connection))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                columns.Add(reader.GetString(0));
        }

        var kept = columns.Where(c => !ListingSearchRules.RefilledColumns.Contains(c)).Select(c => $"t.\"{c}\"");
        await using var tx = await DatabaseCheck.BeginReadOnlyAsync(connection);
        await using var row = new NpgsqlCommand(
            $"SELECT ROW({string.Join(", ", kept)})::text FROM \"Artifacts\" t WHERE t.\"Id\" = @id", connection, tx);
        row.Parameters.AddWithValue("id", id);
        return (string)(await row.ExecuteScalarAsync())!;
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static DealowareDbContext Context(string database)
        => new(new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(ListingSearchDatabase.PostgresConnectionString(database)).Options);

    private static async Task<DatabaseCheckResult> CheckAsync(string database)
    {
        await using var connection = new NpgsqlConnection(ListingSearchDatabase.PostgresConnectionString(database));
        return await DatabaseCheck.RunAsync(connection, Cutoff);
    }
}

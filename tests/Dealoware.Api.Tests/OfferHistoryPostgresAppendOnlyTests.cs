using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T16 (E3.7, decision 7 of 20 December 2026): the migration's trigger on PostgreSQL. An entry
/// is added; an update, a delete and an emptying of the table raise, for the test server's own
/// login too, as for the admin audit log (<see cref="AdminAuditPostgresAppendOnlyTests"/>). The
/// API's login and the owner login are in <see cref="DatabaseRolesPostgresTests"/>. PostgreSQL only.
/// </summary>
public class OfferHistoryPostgresAppendOnlyTests
{
    private const string DatabaseName = "dealoware_ci_offer_history_append_only";

    [PostgresOnlyFact("The trigger is PostgreSQL's; DB_HOST is not set, so there is no PostgreSQL server.")]
    public async Task OfferHistory_AddWorks_UpdateDeleteTruncateRaise()
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var baseCs), "DB_HOST is required.");
        var serverCsb = new NpgsqlConnectionStringBuilder(baseCs);
        var testCsb = new NpgsqlConnectionStringBuilder(baseCs) { Database = DatabaseName };

        await using (var server = new NpgsqlConnection(serverCsb.ConnectionString))
        {
            await server.OpenAsync();
            await using var exists = server.CreateCommand();
            exists.CommandText = "SELECT 1 FROM pg_database WHERE datname = @n";
            exists.Parameters.AddWithValue("n", DatabaseName);
            if (await exists.ExecuteScalarAsync() is null)
            {
                await using var create = server.CreateCommand();
                create.CommandText = $"""CREATE DATABASE "{DatabaseName}" """;
                await create.ExecuteNonQueryAsync();
            }
        }

        var options = new DbContextOptionsBuilder<DealowareDbContext>().UseNpgsql(testCsb.ConnectionString).Options;
        await using (var migrate = new DealowareDbContext(options))
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(migrate);

        var entry = OfferHistoryEntry.Record(
            Guid.NewGuid(), Guid.NewGuid(), OfferHistoryEntry.Placed, OfferHistoryEntry.EngineActor,
            10.50m, "USD", "as sent", DateTimeOffset.UtcNow);
        await using (var db = new DealowareDbContext(options))
        {
            db.OfferHistory.Add(entry);
            await db.SaveChangesAsync();
        }

        foreach (var sql in new[]
                 {
                     $"""UPDATE "OfferHistory" SET "Terms" = 'changed' WHERE "Id" = '{entry.Id}'""",
                     $"""DELETE FROM "OfferHistory" WHERE "Id" = '{entry.Id}'""",
                     """TRUNCATE TABLE "OfferHistory" """
                 })
        {
            await using var db = new DealowareDbContext(options);
            var ex = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync(sql));
            Assert.NotNull(ex);
            Assert.Contains(OfferHistoryEntry.AppendOnlyMessage, ex.Message, StringComparison.Ordinal);
        }

        await using (var db = new DealowareDbContext(options))
        {
            var stored = await db.OfferHistory.AsNoTracking().SingleAsync(e => e.Id == entry.Id);
            Assert.Equal("as sent", stored.Terms);
        }
    }
}

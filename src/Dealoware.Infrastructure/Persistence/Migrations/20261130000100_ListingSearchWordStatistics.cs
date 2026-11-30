using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T11f (T11 spec §10.2, §12.1): the word list's statistics target, on PostgreSQL only, from
/// <see cref="ListingSearchRules.PostgresStatisticsStatements"/>. Nothing else: no column, no
/// index, no row. On SQLite it does nothing.
/// <para>
/// It does not analyze the table: on a large table an analysis is heavy. The routine (auto)
/// analysis applies the target by itself, at any time, or an operator's
/// <c>ANALYZE "Artifacts"</c> does. Either holds a sample of 300 × the target listings, at most
/// the whole table, in memory: about 340 MB to 1 GB once the table passes about 300,000
/// listings. The sample follows the largest target on the table, so every column of
/// <c>Artifacts</c> is analysed over it (spec §10.2, §10.4 point 10).
/// </para>
/// <para>
/// Setting the target takes a ShareUpdateExclusiveLock on the table: it blocks no read or
/// write, but it can wait behind a running manual <c>ANALYZE</c> or an anti-wraparound vacuum
/// (spec §12.1). Safe to run twice.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class ListingSearchWordStatistics : Migration
{
    public const string MigrationId = "20261130000100_ListingSearchWordStatistics";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (!IsPostgres(migrationBuilder))
            return;

        foreach (var sql in ListingSearchRules.PostgresStatisticsStatements)
            migrationBuilder.Sql(sql);
    }

    /// <summary>Back to the database's default target.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (IsPostgres(migrationBuilder))
            migrationBuilder.Sql(ListingSearchRules.ResetWordListStatisticsSql);
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

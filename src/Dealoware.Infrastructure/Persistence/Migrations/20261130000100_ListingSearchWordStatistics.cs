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
/// It does not analyze the table. On a large table an analysis is heavy, and at this target
/// it holds a sample of the listings in memory (spec §10.2): the routine analysis of the table,
/// or an operator's <c>ANALYZE "Artifacts"</c>, applies the target. Setting the target waits
/// for no read or write of the table. Safe to run twice.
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

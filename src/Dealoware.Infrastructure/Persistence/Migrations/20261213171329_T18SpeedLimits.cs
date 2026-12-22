using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T18 (E6.5, E6.6, task document §2.13): the speed counters, the issued tokens, the index of the
/// daily start limit, and the listing's two stored sizes with their mark. Additions only; no row
/// is written or changed.
/// <list type="bullet">
/// <item><c>SpeedWindows</c>: one row per kind and subject, keyed by the pair, which the counting
/// statement's <c>ON CONFLICT</c> names; its window's start indexed for the clean-up.</item>
/// <item><c>IssuedTokens</c>: one row per token issued, keyed by its <c>jti</c>; its expiry indexed
/// for the clean-up.</item>
/// <item><c>IX_Negotiations_PartyAParticipantId_CreatedAt</c>: the caller's starts in the last 24
/// hours (NEG-9), one index read.</item>
/// <item><c>Artifacts.StoredBytes</c>, <c>StoredParts</c> and <c>StoredSizeVersion</c>, each nullable
/// with no default, so an insert of the previous release leaves the listing stale for its sizes,
/// and the refill pass fills them (owner's decision 4 (a)).</item>
/// </list>
/// On PostgreSQL only, raw SQL from the one class, as T11's index 7: the sizes' stale-rows index
/// (<see cref="ListingSearchRules.PostgresSizeStatements"/>). The previous release maps none of this;
/// its migrate step refuses a database that holds a table it does not know, so a rollback skips
/// that step. Incremental after the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T18SpeedLimits : Migration
{
    public const string MigrationId = "20261213171329_T18SpeedLimits";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SpeedWindows",
            columns: table => new
            {
                Kind = table.Column<string>(maxLength: 16, nullable: false),
                Subject = table.Column<string>(maxLength: 64, nullable: false),
                WindowStartedAt = table.Column<DateTimeOffset>(nullable: false),
                Count = table.Column<int>(nullable: false),
                ChangedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SpeedWindows", x => new { x.Kind, x.Subject });
            });

        migrationBuilder.CreateTable(
            name: "IssuedTokens",
            columns: table => new
            {
                Jti = table.Column<string>(maxLength: 64, nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                KeyId = table.Column<Guid>(nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_IssuedTokens", x => x.Jti);
            });

        migrationBuilder.CreateIndex(
            name: "IX_SpeedWindows_WindowStartedAt",
            table: "SpeedWindows",
            column: "WindowStartedAt");

        migrationBuilder.CreateIndex(
            name: "IX_IssuedTokens_ExpiresAt",
            table: "IssuedTokens",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_Negotiations_PartyAParticipantId_CreatedAt",
            table: "Negotiations",
            columns: new[] { "PartyAParticipantId", "CreatedAt" });

        migrationBuilder.AddColumn<long>(
            name: ListingSearchRules.StoredBytesColumn,
            table: ListingSearchRules.Table,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: ListingSearchRules.StoredPartsColumn,
            table: ListingSearchRules.Table,
            nullable: true);

        migrationBuilder.AddColumn<uint>(
            name: ListingSearchRules.StoredSizeVersionColumn,
            table: ListingSearchRules.Table,
            nullable: true);

        if (!IsPostgres(migrationBuilder))
            return;

        foreach (var sql in ListingSearchRules.PostgresSizeStatements)
            migrationBuilder.Sql(sql);
    }

    /// <summary>
    /// Takes it all away again: on PostgreSQL first the raw index, then the model's part. The
    /// columns go by plain SQL that both providers run, as in T11's migration: EF's DropColumn
    /// needs a table rebuild on SQLite, and these migrations carry no target model to rebuild
    /// from. Once the index is gone, none of the three columns is in an index or a key.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (IsPostgres(migrationBuilder))
        {
            foreach (var sql in ListingSearchRules.PostgresSizeUndoStatements)
                migrationBuilder.Sql(sql);
        }

        migrationBuilder.DropIndex(name: "IX_Negotiations_PartyAParticipantId_CreatedAt", table: "Negotiations");
        migrationBuilder.DropTable(name: "SpeedWindows");
        migrationBuilder.DropTable(name: "IssuedTokens");

        foreach (var column in ListingSearchRules.SizeColumns.Reverse())
            migrationBuilder.Sql($"ALTER TABLE \"{ListingSearchRules.Table}\" DROP COLUMN \"{column}\";");
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T21 (E5.1, E5.2, task document 3.6, 3.7): the guardrails on a strategy and the copies
/// attached to listings and negotiations. Additions only; no row is written or changed; no raw
/// SQL and no trigger.
/// <list type="bullet">
/// <item><c>Strategies</c>: the eight guardrail columns and <c>Version</c>. The values, the unit,
/// the limit on rounds, the end time and the terms are nullable with no default. The two flags
/// (<c>AcceptNeedsOwner</c> true, <c>StricterAfterDeal</c> false) and <c>Version</c> (0) are not
/// null with a database default, so the previous release, which does not name them, still
/// inserts valid strategies, and every row made before T21 reads "no limit set, and every accept
/// asks the owner".</item>
/// <item><c>AttachedStrategies</c>: one row per copy, keyed by its ID, with its target (kind and
/// ID), the original's ID and version (no foreign key), its own name, body, guardrails and
/// version, and its times and detach reason. <c>IX_AttachedStrategies_Live</c>: one live copy
/// per side and target (unique where <c>DetachedAt</c> is null); <c>IX_AttachedStrategies_Side</c>:
/// the side's copies on a target by version; <c>IX_AttachedStrategies_Source_Live</c>: the live
/// copies of an original. The table is new, so its unique index binds only what the new code
/// writes. It is not append-only: an edit and a detach update their row; the engine never
/// deletes one.</item>
/// </list>
/// The previous release maps no copy; its migrate step refuses a database that holds a table it
/// does not know, so a rollback skips that step. Incremental after the frozen 15-table stamp:
/// nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T21StrategyGuardrails : Migration
{
    public const string MigrationId = "20261213204731_T21StrategyGuardrails";

    private static readonly string[] StrategyColumns =
    [
        "LowestValue", "HighestValue", "Currency", "MaxRounds", "LatestEndAt",
        "AcceptNeedsOwner", "AcceptedTerms", "StricterAfterDeal", "Version"
    ];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "LowestValue",
            table: "Strategies",
            type: "decimal(18,2)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "HighestValue",
            table: "Strategies",
            type: "decimal(18,2)",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Currency",
            table: "Strategies",
            maxLength: 3,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "MaxRounds",
            table: "Strategies",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LatestEndAt",
            table: "Strategies",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "AcceptNeedsOwner",
            table: "Strategies",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "AcceptedTerms",
            table: "Strategies",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "StricterAfterDeal",
            table: "Strategies",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<uint>(
            name: "Version",
            table: "Strategies",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.CreateTable(
            name: "AttachedStrategies",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                OwnerParticipantId = table.Column<string>(maxLength: 256, nullable: false),
                TargetKind = table.Column<int>(nullable: false),
                TargetId = table.Column<Guid>(nullable: false),
                SourceStrategyId = table.Column<Guid>(nullable: false),
                SourceVersion = table.Column<uint>(nullable: false),
                Name = table.Column<string>(maxLength: 500, nullable: true),
                StrategyBody = table.Column<string>(maxLength: 10000, nullable: true),
                LowestValue = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                HighestValue = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Currency = table.Column<string>(maxLength: 3, nullable: true),
                MaxRounds = table.Column<int>(nullable: true),
                LatestEndAt = table.Column<DateTimeOffset>(nullable: true),
                AcceptNeedsOwner = table.Column<bool>(nullable: false, defaultValue: true),
                AcceptedTerms = table.Column<string>(nullable: true),
                StricterAfterDeal = table.Column<bool>(nullable: false, defaultValue: false),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                AttachedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: true),
                DetachedAt = table.Column<DateTimeOffset>(nullable: true),
                DetachReason = table.Column<string>(maxLength: 24, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AttachedStrategies", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AttachedStrategies_Live",
            table: "AttachedStrategies",
            columns: new[] { "OwnerParticipantId", "TargetKind", "TargetId" },
            unique: true,
            filter: "\"DetachedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_AttachedStrategies_Side",
            table: "AttachedStrategies",
            columns: new[] { "OwnerParticipantId", "TargetKind", "TargetId", "Version" });

        migrationBuilder.CreateIndex(
            name: "IX_AttachedStrategies_Source_Live",
            table: "AttachedStrategies",
            column: "SourceStrategyId",
            filter: "\"DetachedAt\" IS NULL");
    }

    /// <summary>
    /// Takes it all away again: the new table with its indexes, then the nine columns by plain
    /// SQL that both providers run, as T18's and T20's migrations do (EF's DropColumn needs a
    /// table rebuild on SQLite). None of the nine is in an index or a key.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AttachedStrategies");

        foreach (var column in StrategyColumns)
            migrationBuilder.Sql($"ALTER TABLE \"Strategies\" DROP COLUMN \"{column}\";");
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T62 (E5.1, E5.2, task document 3.6, 3.7): the copy at the start, the parameters' columns and a
/// person's default parameters. Additions only; no row is written or changed; no raw SQL and no
/// trigger.
/// <list type="bullet">
/// <item><c>Negotiations</c>: <c>StrategyCopiedAtStart</c>, the marker, not null with a database
/// default false, so the previous release, which does not name it, still inserts valid rows, and
/// every row made before T62 reads "not copied at the start". <c>IX_Negotiations_StrategyNotCopied</c>
/// on <c>Status</c>, filtered on the marker false, for the fill.</item>
/// <item><c>AttachedStrategies</c>: <c>SourceCopyId</c> (the listing copy a start copy was made
/// from, no foreign key) and <c>EndsAfterMinutes</c> (a listing copy's end time as a duration),
/// both nullable.</item>
/// <item><c>Strategies</c>: <c>EndsAfterMinutes</c> (the end time's default as a duration),
/// nullable, and <c>NoLimitDefaults</c>, not null with a database default 0.</item>
/// <item><c>ParticipantStrategyDefaults</c>: one row per participant who saved default
/// parameters, keyed by the participant's row and removed with it (cascade).</item>
/// </list>
/// The previous release maps none of them; its migrate step refuses a database that holds a
/// migration it does not know, so a rollback skips that step. The fill of the negotiations open at
/// the release is not part of the migration: the migrate step runs it after the migrations, and
/// the engine runs it too (task document 2.9). Incremental after the frozen 15-table stamp:
/// nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T62StrategyCopyAtStart : Migration
{
    public const string MigrationId = "20261223152343_T62StrategyCopyAtStart";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "StrategyCopiedAtStart",
            table: "Negotiations",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "SourceCopyId",
            table: "AttachedStrategies",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EndsAfterMinutes",
            table: "AttachedStrategies",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "EndsAfterMinutes",
            table: "Strategies",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "NoLimitDefaults",
            table: "Strategies",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "ParticipantStrategyDefaults",
            columns: table => new
            {
                ParticipantId = table.Column<Guid>(nullable: false),
                EndsAfterMinutes = table.Column<int>(nullable: true),
                LowestValue = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                HighestValue = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Currency = table.Column<string>(maxLength: 3, nullable: true),
                NoLimit = table.Column<int>(nullable: false, defaultValue: 0),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ParticipantStrategyDefaults", x => x.ParticipantId);
                table.ForeignKey(
                    name: "FK_ParticipantStrategyDefaults_Participants_ParticipantId",
                    column: x => x.ParticipantId,
                    principalTable: "Participants",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.CheckConstraint(
                    "CK_ParticipantStrategyDefaults_EndsAfterMinutes",
                    "\"EndsAfterMinutes\" IS NULL OR (\"EndsAfterMinutes\" >= 1 AND \"EndsAfterMinutes\" <= 525600)");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Negotiations_StrategyNotCopied",
            table: "Negotiations",
            column: "Status",
            filter: "\"StrategyCopiedAtStart\" = FALSE");
    }

    /// <summary>
    /// Takes it all away again: the new table, the index, then the five columns by plain SQL that
    /// both providers run, as T18's, T20's and T21's migrations do (EF's DropColumn needs a table
    /// rebuild on SQLite). The index names the marker, so it goes first.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ParticipantStrategyDefaults");

        migrationBuilder.DropIndex(name: "IX_Negotiations_StrategyNotCopied", table: "Negotiations");

        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"StrategyCopiedAtStart\";");
        migrationBuilder.Sql("ALTER TABLE \"AttachedStrategies\" DROP COLUMN \"SourceCopyId\";");
        migrationBuilder.Sql("ALTER TABLE \"AttachedStrategies\" DROP COLUMN \"EndsAfterMinutes\";");
        migrationBuilder.Sql("ALTER TABLE \"Strategies\" DROP COLUMN \"EndsAfterMinutes\";");
        migrationBuilder.Sql("ALTER TABLE \"Strategies\" DROP COLUMN \"NoLimitDefaults\";");
    }
}

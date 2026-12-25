using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T63 (E5.8, E5.9, task document 3.6, 3.7): migration 27, the default strategies. Additions
/// only; no row is written or changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>PlatformDefaultStrategies</c>: the platform's default strategies, keyed by their ID.
/// <c>IX_PlatformDefaultStrategies_InUse</c>: at most one row in use and not deleted for each type
/// (unique, filtered on <c>"InUse" = TRUE AND "DeletedAt" IS NULL</c>, one text valid on both
/// databases). <c>CK_PlatformDefaultStrategies_NegotiationType</c> (one of the five types) and
/// <c>CK_PlatformDefaultStrategies_EndsAfterMinutes</c> (1 to 525,600) in the table's own create,
/// so they narrow nothing. No price, no currency and no accept flag.</item>
/// <item><c>ParticipantDefaultChoices</c>: one row per participant with a marked default or a
/// usual goal, keyed by the participant's row and removed with it (cascade);
/// <c>CK_ParticipantDefaultChoices_Goal</c> (none or one of the seven goals) in its own
/// create.</item>
/// <item><c>NegotiationSideGoals</c>: each side's goal in a negotiation, keyed by the negotiation
/// and the side; no foreign key, as T22's doorway rows.</item>
/// <item><c>AttachedStrategies</c>: <c>DefaultKind</c> and <c>NotSet</c>, not null with a database
/// default 0, and <c>DefaultType</c>, nullable. The previous release, which names none of them,
/// still inserts valid copies, which read "not a default copy" with nothing "not set".</item>
/// <item><c>Negotiations</c>: <c>StrategyDefaultsGiven</c>, the new marker, not null with a
/// database default false, so every row the previous release writes reads "defaults not given".
/// <c>IX_Negotiations_DefaultsNotGiven</c> on <c>Status</c>, filtered on the marker false, for the
/// fill.</item>
/// </list>
/// The five built-in platform defaults are not inserted here: the seed writes them (task document
/// 2.5), so their texts can change until the owner's OK without a new migration. The previous
/// release maps none of the new tables; its migrate step refuses a database that holds a migration
/// it does not know, so a rollback skips that step (task document 2.18). Incremental after the
/// frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T63DefaultStrategies : Migration
{
    public const string MigrationId = "20261225170111_T63DefaultStrategies";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "DefaultKind",
            table: "AttachedStrategies",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "DefaultType",
            table: "AttachedStrategies",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "NotSet",
            table: "AttachedStrategies",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "StrategyDefaultsGiven",
            table: "Negotiations",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "PlatformDefaultStrategies",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                NegotiationType = table.Column<string>(maxLength: 16, nullable: false),
                Name = table.Column<string>(maxLength: 500, nullable: true),
                StrategyBody = table.Column<string>(maxLength: 10000, nullable: true),
                MaxRounds = table.Column<int>(nullable: true),
                AcceptedTermsJson = table.Column<string>(nullable: true),
                StricterAfterDeal = table.Column<bool>(nullable: false),
                EndsAfterMinutes = table.Column<int>(nullable: false),
                InUse = table.Column<bool>(nullable: false),
                IsBuiltIn = table.Column<bool>(nullable: false),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false),
                DeletedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformDefaultStrategies", x => x.Id);
                table.CheckConstraint(
                    "CK_PlatformDefaultStrategies_NegotiationType",
                    "\"NegotiationType\" IN ('sale', 'rental', 'service', 'exchange', 'other')");
                table.CheckConstraint(
                    "CK_PlatformDefaultStrategies_EndsAfterMinutes",
                    "\"EndsAfterMinutes\" >= 1 AND \"EndsAfterMinutes\" <= 525600");
            });

        migrationBuilder.CreateTable(
            name: "ParticipantDefaultChoices",
            columns: table => new
            {
                ParticipantId = table.Column<Guid>(nullable: false),
                DefaultStrategyId = table.Column<Guid>(nullable: true),
                Goal = table.Column<string>(maxLength: 32, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ParticipantDefaultChoices", x => x.ParticipantId);
                table.ForeignKey(
                    name: "FK_ParticipantDefaultChoices_Participants_ParticipantId",
                    column: x => x.ParticipantId,
                    principalTable: "Participants",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.CheckConstraint(
                    "CK_ParticipantDefaultChoices_Goal",
                    "\"Goal\" IS NULL OR \"Goal\" IN ('max-value', 'fair-value', 'limited-time', 'unlimited-time', 'express', 'few-offers', 'max-benefits')");
            });

        migrationBuilder.CreateTable(
            name: "NegotiationSideGoals",
            columns: table => new
            {
                NegotiationId = table.Column<Guid>(nullable: false),
                Side = table.Column<string>(maxLength: 1, nullable: false),
                Goal = table.Column<string>(maxLength: 32, nullable: false),
                Picked = table.Column<bool>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NegotiationSideGoals", x => new { x.NegotiationId, x.Side });
            });

        migrationBuilder.CreateIndex(
            name: "IX_PlatformDefaultStrategies_InUse",
            table: "PlatformDefaultStrategies",
            column: "NegotiationType",
            unique: true,
            filter: "\"InUse\" = TRUE AND \"DeletedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Negotiations_DefaultsNotGiven",
            table: "Negotiations",
            column: "Status",
            filter: "\"StrategyDefaultsGiven\" = FALSE");
    }

    /// <summary>
    /// Takes it all away again: the three tables with their indexes, the negotiations' index, then
    /// the four columns by plain SQL that both providers run, as T18's to T22's migrations do (EF's
    /// DropColumn needs a table rebuild on SQLite). The index names the marker, so it goes first.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "NegotiationSideGoals");
        migrationBuilder.DropTable(name: "ParticipantDefaultChoices");
        migrationBuilder.DropTable(name: "PlatformDefaultStrategies");

        migrationBuilder.DropIndex(name: "IX_Negotiations_DefaultsNotGiven", table: "Negotiations");

        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"StrategyDefaultsGiven\";");
        migrationBuilder.Sql("ALTER TABLE \"AttachedStrategies\" DROP COLUMN \"DefaultKind\";");
        migrationBuilder.Sql("ALTER TABLE \"AttachedStrategies\" DROP COLUMN \"DefaultType\";");
        migrationBuilder.Sql("ALTER TABLE \"AttachedStrategies\" DROP COLUMN \"NotSet\";");
    }
}

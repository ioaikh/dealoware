using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T24 (E8.1, E6.7, E6.8, A3, A4, task document 3.10): migration 30, reports, suspension with a
/// reason, and blocking. Additions only; no row is written or changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>Participants</c>: <c>SuspensionReason</c> and <c>SuspendedAt</c>, both nullable with no
/// default, so a participant the previous release deactivates is suspended with no reason.
/// <c>IX_Participants_NotShown</c> on <c>Sub</c>, filtered on the suspended and the removed ones
/// (one text valid on both databases), for the owner lookup of search.</item>
/// <item><c>Artifacts</c>: <c>RemovalReason</c>, nullable with no default.</item>
/// <item><c>EngineEvents</c>: <c>ParticipantSub</c>, nullable with no default: the one recipient of
/// <c>participant-suspended</c>.</item>
/// <item><c>Reports</c>: the reports, keyed by their ID. <c>IX_Reports_Open_Reporter_Subject</c>: at
/// most one open report per reporter and target (unique, filtered on the status);
/// <c>IX_Reports_Status_CreatedAt_Id</c>, the queue; <c>IX_Reports_Subject_Status</c>, a target's
/// reports. <c>CK_Reports_SubjectKind</c> and <c>CK_Reports_Status</c> in the table's own create, so
/// they narrow nothing. <c>Reason</c> can be null, so an erasure can take the text and leave the
/// row.</item>
/// <item><c>ParticipantBlocks</c>: who has blocked whom, keyed by its ID;
/// <c>IX_ParticipantBlocks_LivePair</c>: at most one live row per pair (unique, filtered on
/// <c>"RemovedAt" IS NULL</c>).</item>
/// </list>
/// No foreign key, as T22's doorway rows. The previous release maps none of the new columns and
/// tables, and inserts and updates as before; its migrate step refuses a database that holds a
/// migration it does not know, so a rollback skips that step (task document 6). Incremental after
/// the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T24ReportsSuspensionBlocking : Migration
{
    public const string MigrationId = "20261226163000_T24ReportsSuspensionBlocking";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SuspensionReason",
            table: "Participants",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "SuspendedAt",
            table: "Participants",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RemovalReason",
            table: "Artifacts",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ParticipantSub",
            table: "EngineEvents",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Reports",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ReporterSub = table.Column<string>(maxLength: 256, nullable: false),
                SubjectKind = table.Column<string>(maxLength: 16, nullable: false),
                SubjectId = table.Column<string>(maxLength: 256, nullable: false),
                SubjectOwnerSub = table.Column<string>(maxLength: 256, nullable: true),
                Reason = table.Column<string>(maxLength: 1000, nullable: true),
                Status = table.Column<string>(maxLength: 16, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                DecidedAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Reports", x => x.Id);
                table.CheckConstraint(
                    "CK_Reports_SubjectKind",
                    "\"SubjectKind\" IN ('listing', 'participant')");
                table.CheckConstraint(
                    "CK_Reports_Status",
                    "\"Status\" IN ('open', 'dismissed', 'removed', 'suspended')");
            });

        migrationBuilder.CreateTable(
            name: "ParticipantBlocks",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                BlockedSub = table.Column<string>(maxLength: 256, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                RemovedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ParticipantBlocks", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Participants_NotShown",
            table: "Participants",
            column: "Sub",
            filter: "NOT \"IsActive\" OR \"DeletedAt\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Reports_Open_Reporter_Subject",
            table: "Reports",
            columns: new[] { "ReporterSub", "SubjectKind", "SubjectId" },
            unique: true,
            filter: "\"Status\" = 'open'");

        migrationBuilder.CreateIndex(
            name: "IX_Reports_Status_CreatedAt_Id",
            table: "Reports",
            columns: new[] { "Status", "CreatedAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Reports_Subject_Status",
            table: "Reports",
            columns: new[] { "SubjectKind", "SubjectId", "Status" });

        migrationBuilder.CreateIndex(
            name: "IX_ParticipantBlocks_LivePair",
            table: "ParticipantBlocks",
            columns: new[] { "OwnerSub", "BlockedSub" },
            unique: true,
            filter: "\"RemovedAt\" IS NULL");
    }

    /// <summary>
    /// Takes it all away again: the two tables with their indexes, the participants' index, then the
    /// four columns by plain SQL that both providers run, as T18's to T63's migrations do (EF's
    /// DropColumn needs a table rebuild on SQLite).
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ParticipantBlocks");
        migrationBuilder.DropTable(name: "Reports");

        migrationBuilder.DropIndex(name: "IX_Participants_NotShown", table: "Participants");

        migrationBuilder.Sql("ALTER TABLE \"EngineEvents\" DROP COLUMN \"ParticipantSub\";");
        migrationBuilder.Sql("ALTER TABLE \"Artifacts\" DROP COLUMN \"RemovalReason\";");
        migrationBuilder.Sql("ALTER TABLE \"Participants\" DROP COLUMN \"SuspendedAt\";");
        migrationBuilder.Sql("ALTER TABLE \"Participants\" DROP COLUMN \"SuspensionReason\";");
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T22 (E5.5, E5.7, task document 3.6, 3.7): migration 26, the assistant doorway's records.
/// Additions only; no row is written or changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>OfferHistory</c>: <c>DoorwayBotId</c>, the assistant bot whose key made a doorway
/// move, nullable with no default and no foreign key. The previous release, which does not name
/// it, still inserts valid history rows, and every row made before T22 reads null, which is true
/// of it (no doorway move existed), so no assistant round is counted before T22. The table's
/// append-only trigger fires on a row's update and delete, not on an added column.</item>
/// <item><c>WaitingAccepts</c>: one row per accept that waits for its owner, keyed by its ID.
/// <c>IX_WaitingAccepts_Offer_Waiting</c>: at most one waiting row per offer (unique, filtered on
/// <c>"Status" = 'waiting'</c>, one text valid on both databases);
/// <c>IX_WaitingAccepts_Participant</c>: a participant's rows by time;
/// <c>IX_WaitingAccepts_Offer</c>: an offer's rows by status. <c>CK_WaitingAccepts_Status</c> in
/// the table's own create, so it narrows nothing.</item>
/// <item><c>DoorwayStops</c>: one stop row per negotiation and side (the key).</item>
/// <item><c>DoorwayFinalMoves</c> (question 6): one final move per negotiation and side (the
/// key).</item>
/// </list>
/// No foreign key on purpose, as <c>EngineEvents</c>: each row stands whatever later happens to
/// its offer or negotiation. The three tables are new, so their keys and unique index bind only
/// what the new code writes. The previous release maps none of them; its migrate step refuses a
/// database that holds a migration it does not know, so a rollback skips that step (task document
/// 2.15). Incremental after the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T22AssistantDoorway : Migration
{
    public const string MigrationId = "20261224212912_T22AssistantDoorway";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "DoorwayBotId",
            table: "OfferHistory",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "WaitingAccepts",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                OfferId = table.Column<Guid>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                BotId = table.Column<Guid>(nullable: false),
                Reasons = table.Column<int>(nullable: false),
                Status = table.Column<string>(maxLength: 20, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                DecidedAt = table.Column<DateTimeOffset>(nullable: true),
                DecidedVia = table.Column<string>(maxLength: 12, nullable: true),
                DecidedByBotId = table.Column<Guid>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WaitingAccepts", x => x.Id);
                table.CheckConstraint(
                    "CK_WaitingAccepts_Status",
                    "\"Status\" IN ('waiting', 'approved', 'rejected')");
            });

        migrationBuilder.CreateTable(
            name: "DoorwayStops",
            columns: table => new
            {
                NegotiationId = table.Column<Guid>(nullable: false),
                Side = table.Column<string>(maxLength: 4, nullable: false),
                Reason = table.Column<string>(maxLength: 20, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DoorwayStops", x => new { x.NegotiationId, x.Side });
            });

        migrationBuilder.CreateTable(
            name: "DoorwayFinalMoves",
            columns: table => new
            {
                NegotiationId = table.Column<Guid>(nullable: false),
                Side = table.Column<string>(maxLength: 1, nullable: false),
                Move = table.Column<string>(maxLength: 8, nullable: false),
                OfferId = table.Column<Guid>(nullable: true),
                BotId = table.Column<Guid>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DoorwayFinalMoves", x => new { x.NegotiationId, x.Side });
            });

        migrationBuilder.CreateIndex(
            name: "IX_WaitingAccepts_Offer_Waiting",
            table: "WaitingAccepts",
            column: "OfferId",
            unique: true,
            filter: "\"Status\" = 'waiting'");

        migrationBuilder.CreateIndex(
            name: "IX_WaitingAccepts_Participant",
            table: "WaitingAccepts",
            columns: new[] { "ParticipantId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_WaitingAccepts_Offer",
            table: "WaitingAccepts",
            columns: new[] { "OfferId", "Status" });
    }

    /// <summary>
    /// Takes it all away again: the three tables with their indexes, then the history's column by
    /// plain SQL that both providers run, as T18's to T62's migrations do (EF's DropColumn needs
    /// a table rebuild on SQLite). The column is in no index or key, and dropping a column fires
    /// no row trigger.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DoorwayFinalMoves");
        migrationBuilder.DropTable(name: "DoorwayStops");
        migrationBuilder.DropTable(name: "WaitingAccepts");

        migrationBuilder.Sql("ALTER TABLE \"OfferHistory\" DROP COLUMN \"DoorwayBotId\";");
    }
}

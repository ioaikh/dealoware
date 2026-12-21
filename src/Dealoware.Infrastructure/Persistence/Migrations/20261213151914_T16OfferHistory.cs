using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T16 (E3.4, E3.7): the offer history and the receipts of deal actions sent with an
/// <c>Idempotency-Key</c>. Additions only; old rows are not touched.
/// <para>
/// Both tables are new in this release, so the receipts' unique index on the caller and the key
/// narrows nothing the previous release writes (T13 spec §15.2, rule 1). No foreign keys: an
/// entry or a receipt is written only inside its action's transaction.
/// </para>
/// <para>
/// On PostgreSQL only, the offer history is held as the admin audit log is
/// (<see cref="AdminAuditLogAppendOnly"/>): a trigger raises an error on an update, a delete and an
/// emptying of the table, for every login, the table's owner included. With the grants of
/// <see cref="DatabaseTableGrants.ReadAndAddOnly"/>, the API's login may only read and add. The
/// release check allows this one form of trigger, on a table new in the same release
/// (<c>ReleaseMigrationRules</c>). SQLite, as for the audit log, has no trigger; the engine
/// refuses SQLite outside development. Incremental after the frozen 15-table stamp: nothing here
/// goes into BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T16OfferHistory : Migration
{
    public const string MigrationId = "20261213151914_T16OfferHistory";

    /// <summary>The function the two triggers run: it only raises the error.</summary>
    public const string AppendOnlyFunction = "dealoware_offer_history_append_only";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OfferHistory",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: false),
                OfferId = table.Column<Guid>(nullable: false),
                Action = table.Column<string>(maxLength: 40, nullable: false),
                Actor = table.Column<string>(maxLength: 200, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Currency = table.Column<string>(maxLength: 3, nullable: true),
                Terms = table.Column<string>(maxLength: 2000, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OfferHistory", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "RequestReceipts",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                CallerSub = table.Column<string>(maxLength: 200, nullable: false),
                Key = table.Column<string>(maxLength: 200, nullable: false),
                RouteName = table.Column<string>(maxLength: 100, nullable: false),
                RouteValues = table.Column<string>(maxLength: 300, nullable: false),
                BodyHash = table.Column<string>(maxLength: 64, nullable: false),
                NegotiationId = table.Column<Guid>(nullable: true),
                OfferId = table.Column<Guid>(nullable: true),
                StatusCode = table.Column<int>(nullable: false),
                Body = table.Column<string>(nullable: false),
                Location = table.Column<string>(maxLength: 300, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RequestReceipts", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OfferHistory_NegotiationId",
            table: "OfferHistory",
            column: "NegotiationId");

        migrationBuilder.CreateIndex(
            name: "IX_OfferHistory_OfferId",
            table: "OfferHistory",
            column: "OfferId");

        migrationBuilder.CreateIndex(
            name: "IX_RequestReceipts_Caller_Key",
            table: "RequestReceipts",
            columns: new[] { "CallerSub", "Key" },
            unique: true);

        if (!IsPostgres(migrationBuilder))
            return;

        migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION "dealoware_offer_history_append_only"()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
              RAISE EXCEPTION 'OfferHistory is append-only';
            END;
            $$;

            CREATE TRIGGER "offer_history_append_only_row"
            BEFORE UPDATE OR DELETE ON "OfferHistory"
            FOR EACH ROW
            EXECUTE PROCEDURE "dealoware_offer_history_append_only"();

            CREATE TRIGGER "offer_history_append_only_truncate"
            BEFORE TRUNCATE ON "OfferHistory"
            FOR EACH STATEMENT
            EXECUTE PROCEDURE "dealoware_offer_history_append_only"();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "OfferHistory");
        migrationBuilder.DropTable(name: "RequestReceipts");

        if (IsPostgres(migrationBuilder))
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS "dealoware_offer_history_append_only"();""");
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

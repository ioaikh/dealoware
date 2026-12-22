using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T20 (E6.1, E6.3, E4.1, S6, task document 3.6, 3.7): the Platform as a caller, bots and scoped
/// keys, the user pass, the verified email. Additions only; no row is written or changed.
/// <list type="bullet">
/// <item><c>Participants.ContactEmailVerifiedAt</c> (the verified mark) and
/// <c>Participants.PlatformRef</c> (the Platform's reference), both nullable with no default, and
/// <c>IX_Participants_PlatformRef</c> unique. The previous release does not know the column, so
/// every row it writes holds null there, and both databases allow several nulls in a unique
/// index: the index narrows nothing it writes.</item>
/// <item><c>ApiKeyCredentials.BotId</c> and <c>ApiKeyCredentials.Scope</c>, nullable with no
/// default (null: a participant key), and <c>IX_ApiKeyCredentials_BotId</c>, unique where
/// <c>BotId</c> is set and <c>RevokedAt</c> is null: one live key per bot. Every key the previous
/// release writes has no bot, so the filter leaves it out.</item>
/// <item><c>Bots</c>: a bot per row, keyed by its permanent ID, indexed by owner, unique by the
/// Platform's reference.</item>
/// <item><c>PlatformPasses</c>: one row per pass issued, keyed by its <c>jti</c>, indexed by
/// session hash and expiry.</item>
/// <item><c>PlatformUses</c>: one row per use of a power, indexed by time and participant, unique
/// by key ID and nonce (no power call runs twice).</item>
/// </list>
/// <para>
/// On PostgreSQL only, <c>PlatformUses</c> is held as the offer history is
/// (<see cref="T16OfferHistory"/>): a trigger raises an error on an update, a delete and an
/// emptying of the table, for every login, the table's owner included. With the grants of
/// <see cref="DatabaseTableGrants.ReadAndAddOnly"/>, the API's login may only read and add. The
/// release check allows this one form of trigger, on a table new in the same release. SQLite, as
/// for the audit log, has no trigger; there the engine simply never updates or deletes the rows.
/// </para>
/// The previous release maps none of this; its migrate step refuses a database that holds a table
/// it does not know, so a rollback skips that step. Incremental after the frozen 15-table stamp:
/// nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T20PlatformCaller : Migration
{
    public const string MigrationId = "20261213175511_T20PlatformCaller";

    /// <summary>The function the two triggers run: it only raises the error.</summary>
    public const string AppendOnlyFunction = "dealoware_platform_uses_append_only";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ContactEmailVerifiedAt",
            table: "Participants",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PlatformRef",
            table: "Participants",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "BotId",
            table: "ApiKeyCredentials",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Scope",
            table: "ApiKeyCredentials",
            maxLength: 16,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Bots",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                Name = table.Column<string>(maxLength: 100, nullable: false),
                Scope = table.Column<string>(maxLength: 16, nullable: false),
                PlatformRef = table.Column<string>(maxLength: 64, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: true),
                CancelledAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Bots", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "PlatformPasses",
            columns: table => new
            {
                Jti = table.Column<string>(maxLength: 64, nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                SessionHash = table.Column<string>(maxLength: 64, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformPasses", x => x.Jti);
            });

        migrationBuilder.CreateTable(
            name: "PlatformUses",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                At = table.Column<DateTimeOffset>(nullable: false),
                Power = table.Column<string>(maxLength: 32, nullable: false),
                Outcome = table.Column<string>(maxLength: 16, nullable: false),
                ParticipantId = table.Column<Guid>(nullable: true),
                BotId = table.Column<Guid>(nullable: true),
                PassJti = table.Column<string>(maxLength: 64, nullable: true),
                PlatformKeyId = table.Column<string>(maxLength: 32, nullable: false),
                Nonce = table.Column<string>(maxLength: 64, nullable: false),
                RequestId = table.Column<string>(maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformUses", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Participants_PlatformRef",
            table: "Participants",
            column: "PlatformRef",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ApiKeyCredentials_BotId",
            table: "ApiKeyCredentials",
            column: "BotId",
            unique: true,
            filter: "\"BotId\" IS NOT NULL AND \"RevokedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Bots_ParticipantId",
            table: "Bots",
            column: "ParticipantId");

        migrationBuilder.CreateIndex(
            name: "IX_Bots_PlatformRef",
            table: "Bots",
            column: "PlatformRef",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PlatformPasses_ExpiresAt",
            table: "PlatformPasses",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_PlatformPasses_SessionHash",
            table: "PlatformPasses",
            column: "SessionHash");

        migrationBuilder.CreateIndex(
            name: "IX_PlatformUses_At",
            table: "PlatformUses",
            column: "At");

        migrationBuilder.CreateIndex(
            name: "IX_PlatformUses_ParticipantId",
            table: "PlatformUses",
            column: "ParticipantId");

        migrationBuilder.CreateIndex(
            name: "IX_PlatformUses_PlatformKeyId_Nonce",
            table: "PlatformUses",
            columns: new[] { "PlatformKeyId", "Nonce" },
            unique: true);

        if (!IsPostgres(migrationBuilder))
            return;

        migrationBuilder.Sql(
            """
            CREATE OR REPLACE FUNCTION "dealoware_platform_uses_append_only"()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
              RAISE EXCEPTION 'PlatformUses is append-only';
            END;
            $$;

            CREATE TRIGGER "platform_uses_append_only_row"
            BEFORE UPDATE OR DELETE ON "PlatformUses"
            FOR EACH ROW
            EXECUTE PROCEDURE "dealoware_platform_uses_append_only"();

            CREATE TRIGGER "platform_uses_append_only_truncate"
            BEFORE TRUNCATE ON "PlatformUses"
            FOR EACH STATEMENT
            EXECUTE PROCEDURE "dealoware_platform_uses_append_only"();
            """);
    }

    /// <summary>
    /// Takes it all away again: the three new tables (and on PostgreSQL the trigger's function),
    /// the two indexes on the older tables, then the four columns by plain SQL that both providers
    /// run, as T18's migration does (EF's DropColumn needs a table rebuild on SQLite). Once the
    /// indexes are gone, none of the four columns is in an index or a key.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "Bots");
        migrationBuilder.DropTable(name: "PlatformPasses");
        migrationBuilder.DropTable(name: "PlatformUses");

        if (IsPostgres(migrationBuilder))
            migrationBuilder.Sql("""DROP FUNCTION IF EXISTS "dealoware_platform_uses_append_only"();""");

        migrationBuilder.DropIndex(name: "IX_Participants_PlatformRef", table: "Participants");
        migrationBuilder.DropIndex(name: "IX_ApiKeyCredentials_BotId", table: "ApiKeyCredentials");

        migrationBuilder.Sql("ALTER TABLE \"Participants\" DROP COLUMN \"PlatformRef\";");
        migrationBuilder.Sql("ALTER TABLE \"Participants\" DROP COLUMN \"ContactEmailVerifiedAt\";");
        migrationBuilder.Sql("ALTER TABLE \"ApiKeyCredentials\" DROP COLUMN \"Scope\";");
        migrationBuilder.Sql("ALTER TABLE \"ApiKeyCredentials\" DROP COLUMN \"BotId\";");
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

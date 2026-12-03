using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T13a (T13 spec §5, §15.1): the reservations of listings by agreed deals, the time a
/// negotiation paused, and the pause-limit setting. Additions only; old rows are not touched.
/// The two new statuses need no schema change: statuses are stored as numbers.
/// <para>
/// <c>ListingReservations</c> is new in this release, so its filtered unique index on the
/// listing and its foreign keys narrow nothing the previous release writes (spec §15.2,
/// rule 1). The filter is the same text on both databases. Each foreign key restricts a
/// delete: no row of the three tables is ever deleted.
/// </para>
/// <para>
/// <c>Negotiations.PausedAt</c> is nullable with no default: every existing row, and every
/// insert of the previous release, gets null. The pause-limit row, at 7 days (spec §9.1), is
/// written with the fixed id the code names, by plain SQL that both providers run, as the
/// listing limit's was (<see cref="EngineSettingsAndListingLimit"/>); the model's seed data
/// holds the same row. Provider-agnostic, so SQLite tests and PostgreSQL migrate both apply.
/// Incremental after the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class NegotiationDealAndReservations : Migration
{
    public const string MigrationId = "20261203000100_NegotiationDealAndReservations";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ListingReservations",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ArtifactId = table.Column<Guid>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: false),
                OfferId = table.Column<Guid>(nullable: false),
                Reason = table.Column<int>(nullable: false),
                ReservedAt = table.Column<DateTimeOffset>(nullable: false),
                ReleasedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ListingReservations", x => x.Id);
                table.ForeignKey(
                    name: "FK_ListingReservations_Artifacts_ArtifactId",
                    column: x => x.ArtifactId,
                    principalTable: "Artifacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ListingReservations_Negotiations_NegotiationId",
                    column: x => x.NegotiationId,
                    principalTable: "Negotiations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ListingReservations_Offers_OfferId",
                    column: x => x.OfferId,
                    principalTable: "Offers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ListingReservations_ArtifactId_Holding",
            table: "ListingReservations",
            column: "ArtifactId",
            unique: true,
            filter: "\"ReleasedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ListingReservations_NegotiationId",
            table: "ListingReservations",
            column: "NegotiationId");

        migrationBuilder.CreateIndex(
            name: "IX_ListingReservations_OfferId",
            table: "ListingReservations",
            column: "OfferId");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PausedAt",
            table: "Negotiations",
            nullable: true);

        // The row as plain SQL that both providers run: EF's InsertData needs the column types
        // of a target model, which these migrations do not carry. The id is upper case, as
        // SQLite keeps a Guid; PostgreSQL reads it as a uuid in any case.
        migrationBuilder.Sql(
            "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") "
            + "VALUES ('5E1D0C7A-4B2E-4F10-9A3D-7C1E0D100200', 'negotiation-pause-limit-days', '7', 0);");
    }

    /// <summary>
    /// Takes the row, the column and the table away again. The column goes by plain SQL that
    /// both providers run, as in the T10d migration: EF's DropColumn needs a table rebuild on
    /// SQLite, and these migrations carry no target model to rebuild from. The column is in no
    /// index, key or constraint.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            "DELETE FROM \"EngineSettings\" WHERE \"Key\" = 'negotiation-pause-limit-days';");

        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"PausedAt\";");

        migrationBuilder.DropTable(name: "ListingReservations");
    }
}

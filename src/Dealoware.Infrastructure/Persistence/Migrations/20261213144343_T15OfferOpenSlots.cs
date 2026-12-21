using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T15 (E3.8): the open-offer slots, one open offer per party per negotiation, held by the
/// database. Additions only; old rows are not touched.
/// <para>
/// <c>OfferOpenSlots</c> is new in this release, so its filtered unique index on the
/// negotiation and the party narrows nothing the previous release writes (T13 spec §15.2,
/// rule 1). The filter is the same text on both databases. No foreign keys: a slot is written
/// only beside its offer, in the offer's transaction.
/// </para>
/// <para>
/// Offers open before this release have no slot; the check before the transaction still
/// refuses a second offer from the same party. A slot whose offer the previous release moved
/// out of Open is released by the party's next place or counter. Incremental after the frozen 15-table stamp:
/// nothing here goes into BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T15OfferOpenSlots : Migration
{
    public const string MigrationId = "20261213144343_T15OfferOpenSlots";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OfferOpenSlots",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: false),
                FromParticipantId = table.Column<string>(maxLength: 100, nullable: false),
                OfferId = table.Column<Guid>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                ReleasedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OfferOpenSlots", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OfferOpenSlots_Negotiation_From_Open",
            table: "OfferOpenSlots",
            columns: new[] { "NegotiationId", "FromParticipantId" },
            unique: true,
            filter: "\"ReleasedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_OfferOpenSlots_OfferId",
            table: "OfferOpenSlots",
            column: "OfferId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "OfferOpenSlots");
    }
}

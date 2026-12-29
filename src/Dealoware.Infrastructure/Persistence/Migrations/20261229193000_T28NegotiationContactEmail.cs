using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T28 (E4.1, E4.3, E6.1): migration 35, the contact email of each negotiation. Additions only, all
/// nullable, with no default, index or constraint: no row of the release before it is written or
/// changed, and its inserts, which do not name the columns, still make valid rows.
/// <list type="bullet">
/// <item><c>Negotiations</c>: each side's contact email and when it was verified, both set or both
/// null, which the code holds. An empty side is every row's before T28: the participant's own contact
/// email counts, as it did. No row is filled here.</item>
/// <item><c>PlatformUses.NegotiationId</c>: the negotiation a contact email's set named; no foreign
/// key, as <c>ArtifactId</c> of T49.</item>
/// </list>
/// Incremental after the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T28NegotiationContactEmail : Migration
{
    public const string MigrationId = "20261229193000_T28NegotiationContactEmail";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PartyAContactEmail",
            table: "Negotiations",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PartyAContactEmailVerifiedAt",
            table: "Negotiations",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PartyBContactEmail",
            table: "Negotiations",
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PartyBContactEmailVerifiedAt",
            table: "Negotiations",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "NegotiationId",
            table: "PlatformUses",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE \"PlatformUses\" DROP COLUMN \"NegotiationId\";");
        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"PartyBContactEmailVerifiedAt\";");
        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"PartyBContactEmail\";");
        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"PartyAContactEmailVerifiedAt\";");
        migrationBuilder.Sql("ALTER TABLE \"Negotiations\" DROP COLUMN \"PartyAContactEmail\";");
    }
}

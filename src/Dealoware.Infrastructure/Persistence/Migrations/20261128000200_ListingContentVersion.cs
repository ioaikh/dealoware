using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T10b (T10 spec §5.8, §10): the listing's content version, and the content
/// version each offer is made against. Two new columns, additions only: no
/// existing column, index or key changes.
/// <para>
/// <c>Artifacts.ContentVersion</c> has the type of <c>Version</c>, is
/// required, and has a database default of 0, the same as the model's and
/// the domain's: every existing listing gets 0, and so does an insert of the
/// previous release, which does not name the column.
/// <c>Offers.ArtifactVersion</c> has the type of <c>Version</c> and is
/// nullable, with no default: existing offers, and those the previous release
/// makes during a rollback, record none. Provider-agnostic so SQLite tests and
/// PostgreSQL migrate both apply. Do not add these columns to BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class ListingContentVersion : Migration
{
    public const string MigrationId = "20261128000200_ListingContentVersion";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<uint>(
            name: "ContentVersion",
            table: "Artifacts",
            nullable: false,
            defaultValue: 0u);

        migrationBuilder.AddColumn<uint>(
            name: "ArtifactVersion",
            table: "Offers",
            nullable: true);
    }

    /// <summary>
    /// Takes the two columns away again. Plain SQL that both providers run,
    /// as the T10a migration does: EF's DropColumn needs a table rebuild on
    /// SQLite, and these migrations carry no target model to rebuild from.
    /// Neither column is in an index, a key or a constraint, so SQLite drops
    /// them in place.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE \"Offers\" DROP COLUMN \"ArtifactVersion\";");
        migrationBuilder.Sql("ALTER TABLE \"Artifacts\" DROP COLUMN \"ContentVersion\";");
    }
}

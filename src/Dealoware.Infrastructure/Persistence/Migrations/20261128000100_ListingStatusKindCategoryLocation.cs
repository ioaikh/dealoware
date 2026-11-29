using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T10a (T10 spec §10): a listing's status, kind, category and structured
/// US location, as six new columns on Artifacts. Additions only: no existing
/// column, index or key changes, and no index is added (T11 adds them).
/// <para>
/// Each required column has a database default, the same as the model's
/// and the domain's, so every existing row becomes Active (0), single (0)
/// and "other", and an insert of the previous release, which does not name
/// the new columns, gets the same. The three location columns are nullable:
/// no location. Provider-agnostic so SQLite tests and PostgreSQL migrate
/// both apply. Do not add these columns to BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class ListingStatusKindCategoryLocation : Migration
{
    public const string MigrationId = "20261128000100_ListingStatusKindCategoryLocation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Status",
            table: "Artifacts",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Kind",
            table: "Artifacts",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Category",
            table: "Artifacts",
            maxLength: 32,
            nullable: false,
            defaultValue: "other");

        migrationBuilder.AddColumn<string>(
            name: "LocationState",
            table: "Artifacts",
            maxLength: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LocationCity",
            table: "Artifacts",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LocationZip",
            table: "Artifacts",
            maxLength: 5,
            nullable: true);
    }

    /// <summary>
    /// Takes the six columns away again. Plain SQL that both providers run:
    /// EF's DropColumn needs a table rebuild on SQLite, and these migrations
    /// carry no target model to rebuild from. None of the columns is in an
    /// index, a key or a constraint, so SQLite drops them in place.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in new[] { "LocationZip", "LocationCity", "LocationState", "Category", "Kind", "Status" })
        {
            migrationBuilder.Sql($"ALTER TABLE \"Artifacts\" DROP COLUMN \"{column}\";");
        }
    }
}

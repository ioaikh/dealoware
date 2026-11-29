using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T10d (T10 spec §8, §10): the engine settings table and a participant's own
/// listing limit. Additions only.
/// <para>
/// <c>EngineSettings</c> is new in this release, so its unique index on
/// <c>Key</c> narrows nothing the previous release writes. Its one row, the
/// listing limit at 100 (spec §8.2), is written here with the fixed id the
/// code names; the model's seed data holds the same row. The seeded value is
/// never changed afterwards: a later migration would write it over the
/// operator's value.
/// </para>
/// <para>
/// <c>Participants.ListingLimitOverride</c> is nullable with no default:
/// every existing participant, and every insert of the previous release,
/// gets null, which is "the setting applies". Provider-agnostic so SQLite
/// tests and PostgreSQL migrate both apply. Incremental after the frozen
/// 15-table stamp: do not add the table or the column to BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class EngineSettingsAndListingLimit : Migration
{
    public const string MigrationId = "20261128000400_EngineSettingsAndListingLimit";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "ListingLimitOverride",
            table: "Participants",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "EngineSettings",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Key = table.Column<string>(maxLength: 64, nullable: false),
                Value = table.Column<string>(maxLength: 256, nullable: false),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EngineSettings", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EngineSettings_Key",
            table: "EngineSettings",
            column: "Key",
            unique: true);

        // The row as plain SQL that both providers run: EF's InsertData needs the column types
        // of a target model, which these migrations do not carry. The id is upper case, as
        // SQLite keeps a Guid; PostgreSQL reads it as a uuid in any case.
        migrationBuilder.Sql(
            "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") "
            + "VALUES ('5E1D0C7A-4B2E-4F10-9A3D-7C1E0D100100', 'listing-limit', '100', 0);");
    }

    /// <summary>
    /// Takes the table and the column away again. The column goes by plain SQL
    /// that both providers run, as in the T10a migration: EF's DropColumn needs
    /// a table rebuild on SQLite, and these migrations carry no target model to
    /// rebuild from. The column is in no index, key or constraint.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "EngineSettings");

        migrationBuilder.Sql("ALTER TABLE \"Participants\" DROP COLUMN \"ListingLimitOverride\";");
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T49 (E6.1 power 4, E10.1, E10.2, task document 2.2): migration 29, the ratings and the feedback
/// after a deal. Additions only; no row is written or changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>Ratings</c>: one row per rated subject, keyed by its kind (a participant, a bot or a
/// listing) and its ID; no foreign key, as the ID points at three tables. <c>CK_Ratings_Kind</c>
/// and <c>CK_Ratings_Score</c> (0 to 1000) in the table's own create, so they narrow nothing. The
/// level's name has no check, so the names can change without a migration.</item>
/// <item><c>DealFeedbacks</c>: one row per negotiation and side, the key; no foreign key and no
/// participant column, as T63's side goals. <c>CK_DealFeedbacks_Side</c> and
/// <c>CK_DealFeedbacks_Thumb</c> in its own create.</item>
/// <item><c>PlatformUses.ArtifactId</c>, nullable: the listing a rating's set was about. The
/// previous release, which does not name it, still inserts valid rows.</item>
/// </list>
/// The previous release maps neither new table; its migrate step refuses a database that holds a
/// table in neither of its lists, so a rollback skips that step (task document section 4).
/// Incremental after the frozen 15-table stamp: nothing here goes into BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T49Ratings : Migration
{
    public const string MigrationId = "20261226112752_T49Ratings";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ArtifactId",
            table: "PlatformUses",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Ratings",
            columns: table => new
            {
                Kind = table.Column<string>(maxLength: 16, nullable: false),
                SubjectId = table.Column<Guid>(nullable: false),
                Score = table.Column<int>(nullable: false),
                Level = table.Column<string>(maxLength: 16, nullable: false),
                ReasonsJson = table.Column<string>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Ratings", x => new { x.Kind, x.SubjectId });
                table.CheckConstraint(
                    "CK_Ratings_Kind",
                    "\"Kind\" IN ('participant', 'bot', 'listing')");
                table.CheckConstraint(
                    "CK_Ratings_Score",
                    "\"Score\" >= 0 AND \"Score\" <= 1000");
            });

        migrationBuilder.CreateTable(
            name: "DealFeedbacks",
            columns: table => new
            {
                NegotiationId = table.Column<Guid>(nullable: false),
                Side = table.Column<string>(maxLength: 1, nullable: false),
                WentThrough = table.Column<bool>(nullable: false),
                Thumb = table.Column<string>(maxLength: 8, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DealFeedbacks", x => new { x.NegotiationId, x.Side });
                table.CheckConstraint(
                    "CK_DealFeedbacks_Side",
                    "\"Side\" IN ('a', 'b')");
                table.CheckConstraint(
                    "CK_DealFeedbacks_Thumb",
                    "\"Thumb\" IN ('up', 'down')");
            });
    }

    /// <summary>
    /// Takes it all away again: the two tables, then the column by plain SQL that both providers
    /// run, as T18's to T64's migrations do (EF's DropColumn needs a table rebuild on SQLite).
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DealFeedbacks");
        migrationBuilder.DropTable(name: "Ratings");

        migrationBuilder.Sql("ALTER TABLE \"PlatformUses\" DROP COLUMN \"ArtifactId\";");
    }
}

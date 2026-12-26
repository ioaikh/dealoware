using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T61 (E1.6, E1.8, A6, task document 3.1): migration 31, the field checks. Four new tables and
/// nothing else: no change to an existing table, no row written, no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>FieldCheckChains</c>: the chain of each kind of field, written at the operator's first
/// change of it; its key is fixed in the code for each kind, the kind unique.</item>
/// <item><c>FieldCheckTerms</c>: the entries of the term lists, a term once for a kind
/// (<c>IX_FieldCheckTerms_Kind_Term</c>).</item>
/// <item><c>FieldTermProposals</c>: the words the AI model proposed, one for each kind and word
/// (<c>IX_FieldTermProposals_Kind_TermHash</c>); a rejected one keeps only the word's hash.</item>
/// <item><c>ListingHolds</c>: why a listing waits for the operator, removed with its listing
/// (cascade). <c>IX_ListingHolds_Open</c>: one open hold for each listing (unique, filtered on
/// <c>"EndedAt" IS NULL</c>, one text valid on both databases).</item>
/// </list>
/// The previous release maps none of the four; its migrate step refuses a database that holds a
/// migration it does not know, so a rollback skips that step (task document 4). Incremental after
/// the frozen 15-table stamp: nothing here goes into BaselineSchema. To make it again when another
/// step merges first: take a later number, and the model snapshot's four blocks as they are.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T61FieldChecks : Migration
{
    public const string MigrationId = "20261226165834_T61FieldChecks";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FieldCheckChains",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Kind = table.Column<string>(maxLength: 20, nullable: false),
                Steps = table.Column<string>(maxLength: 1000, nullable: false),
                EndRule = table.Column<string>(maxLength: 10, nullable: false),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FieldCheckChains", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FieldCheckTerms",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Kind = table.Column<string>(maxLength: 20, nullable: false),
                List = table.Column<string>(maxLength: 10, nullable: false),
                Term = table.Column<string>(maxLength: 100, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FieldCheckTerms", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FieldTermProposals",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Kind = table.Column<string>(maxLength: 20, nullable: false),
                List = table.Column<string>(maxLength: 10, nullable: false),
                Term = table.Column<string>(maxLength: 100, nullable: true),
                TermHash = table.Column<string>(maxLength: 64, nullable: false),
                Adapter = table.Column<string>(maxLength: 20, nullable: false),
                State = table.Column<string>(maxLength: 20, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                DecidedAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FieldTermProposals", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ListingHolds",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ArtifactId = table.Column<Guid>(nullable: false),
                Source = table.Column<string>(maxLength: 20, nullable: false),
                Field = table.Column<string>(maxLength: 20, nullable: false),
                Reason = table.Column<string>(maxLength: 40, nullable: false),
                HeldAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false),
                EndedAt = table.Column<DateTimeOffset>(nullable: true),
                EndedBy = table.Column<string>(maxLength: 20, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ListingHolds", x => x.Id);
                table.ForeignKey(
                    name: "FK_ListingHolds_Artifacts_ArtifactId",
                    column: x => x.ArtifactId,
                    principalTable: "Artifacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FieldCheckChains_Kind",
            table: "FieldCheckChains",
            column: "Kind",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FieldCheckTerms_Kind_Term",
            table: "FieldCheckTerms",
            columns: ["Kind", "Term"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FieldTermProposals_Kind_TermHash",
            table: "FieldTermProposals",
            columns: ["Kind", "TermHash"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ListingHolds_Open",
            table: "ListingHolds",
            column: "ArtifactId",
            unique: true,
            filter: "\"EndedAt\" IS NULL");
    }

    /// <summary>Takes the four tables away again, with their indexes.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ListingHolds");
        migrationBuilder.DropTable(name: "FieldTermProposals");
        migrationBuilder.DropTable(name: "FieldCheckTerms");
        migrationBuilder.DropTable(name: "FieldCheckChains");
    }
}

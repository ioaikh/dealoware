using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T61FieldChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FieldCheckChains",
                columns: table => new
                {
                    FieldKind = table.Column<string>(maxLength: 20, nullable: false),
                    UnsureOutcome = table.Column<string>(maxLength: 20, nullable: false),
                    JevEnabled = table.Column<bool>(nullable: false),
                    LlmEnabled = table.Column<bool>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldCheckChains", x => x.FieldKind);
                });

            migrationBuilder.CreateTable(
                name: "FieldCheckProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    FieldKind = table.Column<string>(maxLength: 20, nullable: false),
                    Word = table.Column<string>(maxLength: 100, nullable: false),
                    Verdict = table.Column<string>(maxLength: 20, nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldCheckProposals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FieldTerms",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    FieldKind = table.Column<string>(maxLength: 20, nullable: false),
                    Word = table.Column<string>(maxLength: 100, nullable: false),
                    Verdict = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FieldTerms", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FieldTerms_FieldKind_Word",
                table: "FieldTerms",
                columns: new[] { "FieldKind", "Word" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FieldCheckChains");

            migrationBuilder.DropTable(
                name: "FieldCheckProposals");

            migrationBuilder.DropTable(
                name: "FieldTerms");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T24Reports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SuspensionReason",
                table: "Participants",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Blocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    BlockedSub = table.Column<string>(maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Blocks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Reports",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    ReporterSub = table.Column<string>(maxLength: 256, nullable: false),
                    SubjectKind = table.Column<string>(maxLength: 20, nullable: false),
                    SubjectId = table.Column<string>(maxLength: 64, nullable: false),
                    Reason = table.Column<string>(maxLength: 2000, nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Reports", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_OwnerSub_BlockedSub",
                table: "Blocks",
                columns: new[] { "OwnerSub", "BlockedSub" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Blocks");

            migrationBuilder.DropTable(
                name: "Reports");

            migrationBuilder.DropColumn(
                name: "SuspensionReason",
                table: "Participants");
        }
    }
}

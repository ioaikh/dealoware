using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T23Photos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OperatorReason",
                table: "Artifacts",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ListingPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    ArtifactId = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    TokenHash = table.Column<string>(maxLength: 128, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(nullable: false),
                    Content = table.Column<byte[]>(nullable: true),
                    ContentType = table.Column<string>(maxLength: 40, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    CheckedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ListingPhotos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProhibitedEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Kind = table.Column<string>(maxLength: 20, nullable: false),
                    Text = table.Column<string>(maxLength: 200, nullable: false),
                    Outcome = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProhibitedEntries", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ListingPhotos");

            migrationBuilder.DropTable(
                name: "ProhibitedEntries");

            migrationBuilder.DropColumn(
                name: "OperatorReason",
                table: "Artifacts");
        }
    }
}

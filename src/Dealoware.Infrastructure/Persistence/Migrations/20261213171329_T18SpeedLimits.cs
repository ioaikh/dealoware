using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T18SpeedLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SpeedWindows",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Subject = table.Column<string>(maxLength: 64, nullable: false),
                    Kind = table.Column<string>(maxLength: 16, nullable: false),
                    WindowStartedAt = table.Column<DateTimeOffset>(nullable: false),
                    Count = table.Column<int>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpeedWindows", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SpeedWindows_Subject_Kind",
                table: "SpeedWindows",
                columns: new[] { "Subject", "Kind" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SpeedWindows");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T20PlatformCaller : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ContactEmailVerified",
                table: "Participants",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BotId",
                table: "ApiKeyCredentials",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "ApiKeyCredentials",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Bots",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    Name = table.Column<string>(maxLength: 100, nullable: false),
                    Scope = table.Column<string>(maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    CancelledAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Bots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlatformActions",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Action = table.Column<string>(maxLength: 64, nullable: false),
                    Subject = table.Column<string>(maxLength: 200, nullable: false),
                    At = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformActions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserPasses",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    ParticipantSub = table.Column<string>(maxLength: 256, nullable: false),
                    TokenHash = table.Column<string>(maxLength: 256, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPasses", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Bots_OwnerSub",
                table: "Bots",
                column: "OwnerSub");

            migrationBuilder.CreateIndex(
                name: "IX_UserPasses_TokenHash",
                table: "UserPasses",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Bots");

            migrationBuilder.DropTable(
                name: "PlatformActions");

            migrationBuilder.DropTable(
                name: "UserPasses");

            migrationBuilder.DropColumn(
                name: "ContactEmailVerified",
                table: "Participants");

            migrationBuilder.DropColumn(
                name: "BotId",
                table: "ApiKeyCredentials");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "ApiKeyCredentials");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T22Doorway : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DoorwayMoves",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    Amount = table.Column<decimal>(precision: 18, scale: 2, nullable: true),
                    Currency = table.Column<string>(maxLength: 8, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DoorwayMoves", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WaitingAccepts",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OfferId = table.Column<Guid>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WaitingAccepts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DoorwayMoves_NegotiationId",
                table: "DoorwayMoves",
                column: "NegotiationId");

            migrationBuilder.CreateIndex(
                name: "IX_WaitingAccepts_Offer_Pending",
                table: "WaitingAccepts",
                column: "OfferId",
                unique: true,
                filter: "\"Status\" = 'pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DoorwayMoves");

            migrationBuilder.DropTable(
                name: "WaitingAccepts");
        }
    }
}

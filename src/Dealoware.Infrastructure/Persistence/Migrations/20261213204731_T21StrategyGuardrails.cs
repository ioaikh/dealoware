using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T21StrategyGuardrails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AcceptNeedsOwner",
                table: "Strategies",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcceptedTerms",
                table: "Strategies",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "HighestValue",
                table: "Strategies",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LatestEndAt",
                table: "Strategies",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "LowestValue",
                table: "Strategies",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxRounds",
                table: "Strategies",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "StricterAfterDeal",
                table: "Strategies",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ValueCurrency",
                table: "Strategies",
                maxLength: 8,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StrategyAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    StrategyId = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    ArtifactId = table.Column<Guid>(nullable: true),
                    NegotiationId = table.Column<Guid>(nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    DetachedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StrategyAttachments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StrategyAttachments_Owner_Listing",
                table: "StrategyAttachments",
                columns: new[] { "OwnerSub", "ArtifactId" },
                unique: true,
                filter: "\"DetachedAt\" IS NULL AND \"ArtifactId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_StrategyAttachments_Owner_Negotiation",
                table: "StrategyAttachments",
                columns: new[] { "OwnerSub", "NegotiationId" },
                unique: true,
                filter: "\"DetachedAt\" IS NULL AND \"NegotiationId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StrategyAttachments");

            migrationBuilder.DropColumn(
                name: "AcceptNeedsOwner",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "AcceptedTerms",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "HighestValue",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "LatestEndAt",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "LowestValue",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "MaxRounds",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "StricterAfterDeal",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "ValueCurrency",
                table: "Strategies");
        }
    }
}

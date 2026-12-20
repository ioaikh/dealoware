using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T49Standings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DealFeedbacks",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: false),
                    OfferId = table.Column<Guid>(nullable: false),
                    FromParticipantId = table.Column<string>(maxLength: 256, nullable: false),
                    WentThrough = table.Column<bool>(nullable: false),
                    Thumb = table.Column<string>(maxLength: 8, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DealFeedbacks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "StandingChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    StandingId = table.Column<Guid>(nullable: false),
                    Score = table.Column<decimal>(precision: 18, scale: 2, nullable: true),
                    Level = table.Column<string>(maxLength: 20, nullable: false),
                    Reasons = table.Column<string>(maxLength: 2000, nullable: true),
                    At = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StandingChanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Standings",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    SubjectKind = table.Column<string>(maxLength: 20, nullable: false),
                    SubjectId = table.Column<string>(maxLength: 64, nullable: false),
                    Score = table.Column<decimal>(precision: 18, scale: 2, nullable: true),
                    Level = table.Column<string>(maxLength: 20, nullable: false),
                    Reasons = table.Column<string>(maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Standings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DealFeedbacks_NegotiationId_FromParticipantId",
                table: "DealFeedbacks",
                columns: new[] { "NegotiationId", "FromParticipantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Standings_SubjectKind_SubjectId",
                table: "Standings",
                columns: new[] { "SubjectKind", "SubjectId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DealFeedbacks");

            migrationBuilder.DropTable(
                name: "StandingChanges");

            migrationBuilder.DropTable(
                name: "Standings");
        }
    }
}

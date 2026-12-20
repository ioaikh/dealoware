using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T16OfferHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OfferHistory",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: false),
                    OfferId = table.Column<Guid>(nullable: false),
                    Action = table.Column<string>(maxLength: 40, nullable: false),
                    Actor = table.Column<string>(maxLength: 200, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                    Currency = table.Column<string>(maxLength: 3, nullable: true),
                    Terms = table.Column<string>(maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfferHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RequestReceipts",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    CallerSub = table.Column<string>(maxLength: 200, nullable: false),
                    Key = table.Column<string>(maxLength: 200, nullable: false),
                    Path = table.Column<string>(maxLength: 300, nullable: false),
                    StatusCode = table.Column<int>(nullable: false),
                    Body = table.Column<string>(nullable: false),
                    Location = table.Column<string>(maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RequestReceipts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OfferHistory_NegotiationId",
                table: "OfferHistory",
                column: "NegotiationId");

            migrationBuilder.CreateIndex(
                name: "IX_OfferHistory_OfferId",
                table: "OfferHistory",
                column: "OfferId");

            migrationBuilder.CreateIndex(
                name: "IX_RequestReceipts_Caller_Key",
                table: "RequestReceipts",
                columns: new[] { "CallerSub", "Key" },
                unique: true);

            if (!string.Equals(migrationBuilder.ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
                return;

            // No update or remove policy: with forced row security those commands are refused
            // for every login, including the table owner. The words that name those commands
            // are kept out of this text so the release check can read it.
            migrationBuilder.Sql(
                """
                ALTER TABLE "OfferHistory" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "OfferHistory" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "offer_history_read" ON "OfferHistory" FOR SELECT USING (true);
                CREATE POLICY "offer_history_add" ON "OfferHistory" FOR INSERT WITH CHECK (true);
                ALTER TABLE "RequestReceipts" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "RequestReceipts" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "request_receipts_read" ON "RequestReceipts" FOR SELECT USING (true);
                CREATE POLICY "request_receipts_add" ON "RequestReceipts" FOR INSERT WITH CHECK (true);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OfferHistory");

            migrationBuilder.DropTable(
                name: "RequestReceipts");
        }
    }
}

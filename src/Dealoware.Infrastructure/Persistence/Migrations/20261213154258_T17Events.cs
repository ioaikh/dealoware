using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T17Events : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CallbackAddresses",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    OwnerSub = table.Column<string>(maxLength: 200, nullable: false),
                    Url = table.Column<string>(maxLength: 500, nullable: false),
                    Host = table.Column<string>(maxLength: 255, nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    ChallengeHash = table.Column<string>(maxLength: 64, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    ProvedAt = table.Column<DateTimeOffset>(nullable: true),
                    RemovedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallbackAddresses", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DealRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: false),
                    OfferId = table.Column<Guid>(nullable: false),
                    Body = table.Column<string>(nullable: false),
                    Signature = table.Column<string>(maxLength: 128, nullable: false),
                    KeyId = table.Column<string>(maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DealRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    EventId = table.Column<Guid>(nullable: false),
                    CallbackId = table.Column<Guid>(nullable: false),
                    At = table.Column<DateTimeOffset>(nullable: false),
                    StatusCode = table.Column<int>(nullable: true),
                    Outcome = table.Column<string>(maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryAttempts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EngineEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    Type = table.Column<string>(maxLength: 40, nullable: false),
                    Version = table.Column<int>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    NegotiationId = table.Column<Guid>(nullable: true),
                    OfferId = table.Column<Guid>(nullable: true),
                    ArtifactId = table.Column<Guid>(nullable: true),
                    Actor = table.Column<string>(maxLength: 200, nullable: false),
                    AttemptCount = table.Column<int>(nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(nullable: true),
                    DeliveredAt = table.Column<DateTimeOffset>(nullable: true),
                    ExhaustedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EngineEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CallbackAddresses_OwnerSub",
                table: "CallbackAddresses",
                column: "OwnerSub");

            migrationBuilder.CreateIndex(
                name: "IX_DealRecords_NegotiationId",
                table: "DealRecords",
                column: "NegotiationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAttempts_EventId",
                table: "DeliveryAttempts",
                column: "EventId");

            migrationBuilder.CreateIndex(
                name: "IX_EngineEvents_NegotiationId",
                table: "EngineEvents",
                column: "NegotiationId");

            migrationBuilder.CreateIndex(
                name: "IX_EngineEvents_NextAttemptAt",
                table: "EngineEvents",
                column: "NextAttemptAt");

            if (!string.Equals(migrationBuilder.ActiveProvider, "Npgsql.EntityFrameworkCore.PostgreSQL", StringComparison.Ordinal))
                return;

            migrationBuilder.Sql(
                """
                ALTER TABLE "DealRecords" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "DealRecords" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "deal_records_read" ON "DealRecords" FOR SELECT USING (true);
                CREATE POLICY "deal_records_add" ON "DealRecords" FOR INSERT WITH CHECK (true);
                ALTER TABLE "DeliveryAttempts" ENABLE ROW LEVEL SECURITY;
                ALTER TABLE "DeliveryAttempts" FORCE ROW LEVEL SECURITY;
                CREATE POLICY "delivery_attempts_read" ON "DeliveryAttempts" FOR SELECT USING (true);
                CREATE POLICY "delivery_attempts_add" ON "DeliveryAttempts" FOR INSERT WITH CHECK (true);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CallbackAddresses");

            migrationBuilder.DropTable(
                name: "DealRecords");

            migrationBuilder.DropTable(
                name: "DeliveryAttempts");

            migrationBuilder.DropTable(
                name: "EngineEvents");
        }
    }
}

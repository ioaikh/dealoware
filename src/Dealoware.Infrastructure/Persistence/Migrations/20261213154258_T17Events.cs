using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T17 (E7.1, E7.2, E4.2, E4.4, S2, S3): the events, their deliveries and every try of them,
/// the participants' callback addresses and their challenge windows, the pause of each
/// destination, the signed deals, and the delivery task's lease. Additions only: eight new
/// tables, nothing else changed, so the previous release runs on the new schema.
/// <para>
/// The tables are new in this release, so their unique indexes narrow nothing the previous
/// release writes (T13 spec §15.2, rule 1). No foreign keys, no raw SQL, no row security, no
/// trigger: <c>DeliveryAttempts</c> and <c>DealRecords</c> are held read and add only by the
/// API login's grants (<see cref="DatabaseTableGrants.ReadAndAddOnly"/>). The lease's one row is
/// inserted here, free. <c>EngineEvents.Sequence</c> is assigned by the database: an identity
/// column on PostgreSQL, the row ID on SQLite. Incremental after the frozen 15-table stamp:
/// nothing here goes into BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T17Events : Migration
{
    public const string MigrationId = "20261213154258_T17Events";

    /// <summary>A delivery still pending: the condition of the partial indexes on deliveries.</summary>
    private const string Pending = "\"DeliveredAt\" IS NULL AND \"GaveUpAt\" IS NULL AND \"DroppedAt\" IS NULL";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "EngineEvents",
            columns: table => new
            {
                Sequence = table.Column<long>(nullable: false)
                    .Annotation("Sqlite:Autoincrement", true)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Id = table.Column<Guid>(nullable: false),
                Type = table.Column<string>(maxLength: 40, nullable: false),
                FormatVersion = table.Column<int>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: true),
                OfferId = table.Column<Guid>(nullable: true),
                ReplacesOfferId = table.Column<Guid>(nullable: true),
                ArtifactId = table.Column<Guid>(nullable: true),
                Reason = table.Column<string>(maxLength: 40, nullable: true),
                EndsAt = table.Column<DateTimeOffset>(nullable: true),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                Currency = table.Column<string>(maxLength: 3, nullable: true),
                ActorKind = table.Column<string>(maxLength: 20, nullable: false),
                ActorSub = table.Column<string>(maxLength: 200, nullable: true),
                DedupeKey = table.Column<string>(maxLength: 200, nullable: true),
                ExpandedAt = table.Column<DateTimeOffset>(nullable: true),
                OrderGroup = table.Column<string>(maxLength: 40, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EngineEvents", x => x.Sequence);
            });

        migrationBuilder.CreateTable(
            name: "EventDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                MessageId = table.Column<Guid>(nullable: false),
                EventId = table.Column<Guid>(nullable: false),
                EventSequence = table.Column<long>(nullable: false),
                OrderGroup = table.Column<string>(maxLength: 40, nullable: false),
                RecipientSub = table.Column<string>(maxLength: 200, nullable: false),
                Destination = table.Column<string>(maxLength: 60, nullable: false),
                CallbackId = table.Column<Guid>(nullable: true),
                Body = table.Column<string>(nullable: false),
                Signature = table.Column<string>(maxLength: 128, nullable: false),
                KeyId = table.Column<string>(maxLength: 40, nullable: false),
                AttemptCount = table.Column<int>(nullable: false),
                NextAttemptAt = table.Column<DateTimeOffset>(nullable: false),
                LastTriedAt = table.Column<DateTimeOffset>(nullable: true),
                DeliveredAt = table.Column<DateTimeOffset>(nullable: true),
                GaveUpAt = table.Column<DateTimeOffset>(nullable: true),
                DroppedAt = table.Column<DateTimeOffset>(nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                EventCreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EventDeliveries", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DeliveryAttempts",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                DeliveryId = table.Column<Guid>(nullable: false),
                At = table.Column<DateTimeOffset>(nullable: false),
                StatusCode = table.Column<int>(nullable: true),
                Outcome = table.Column<string>(maxLength: 20, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliveryAttempts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "CallbackAddresses",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                OwnerSub = table.Column<string>(maxLength: 200, nullable: false),
                Url = table.Column<string>(maxLength: 500, nullable: false),
                Host = table.Column<string>(maxLength: 255, nullable: false),
                Status = table.Column<string>(maxLength: 20, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                ProvedAt = table.Column<DateTimeOffset>(nullable: true),
                RemovedAt = table.Column<DateTimeOffset>(nullable: true),
                CodeHash = table.Column<string>(maxLength: 64, nullable: true),
                CodeExpiresAt = table.Column<DateTimeOffset>(nullable: true),
                WrongCodes = table.Column<int>(nullable: false),
                Challenges = table.Column<int>(nullable: false),
                ChallengeWindowStart = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CallbackAddresses", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "CallbackChallengeWindows",
            columns: table => new
            {
                OwnerSub = table.Column<string>(maxLength: 200, nullable: false),
                Challenges = table.Column<int>(nullable: false),
                WindowStart = table.Column<DateTimeOffset>(nullable: false),
                Adds = table.Column<int>(nullable: false),
                AddWindowStart = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CallbackChallengeWindows", x => x.OwnerSub);
            });

        migrationBuilder.CreateTable(
            name: "DeliveryDestinations",
            columns: table => new
            {
                Destination = table.Column<string>(maxLength: 60, nullable: false),
                Failures = table.Column<int>(nullable: false),
                NextTryAt = table.Column<DateTimeOffset>(nullable: true),
                LastTriedAt = table.Column<DateTimeOffset>(nullable: true),
                FastInARow = table.Column<int>(nullable: false),
                LastStrikeAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliveryDestinations", x => x.Destination);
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
            name: "EventDeliveryLease",
            columns: table => new
            {
                Id = table.Column<int>(nullable: false),
                Holder = table.Column<string>(maxLength: 64, nullable: true),
                LapsesAt = table.Column<DateTimeOffset>(nullable: true),
                PlatformDeliveriesFrom = table.Column<DateTimeOffset>(nullable: true),
                PlatformSeenAt = table.Column<DateTimeOffset>(nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_EventDeliveryLease", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_EngineEvents_Id",
            table: "EngineEvents",
            column: "Id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_EngineEvents_DedupeKey",
            table: "EngineEvents",
            column: "DedupeKey",
            unique: true);

        // Partial indexes: the events not yet expanded, and the pending deliveries.
        migrationBuilder.CreateIndex(
            name: "IX_EngineEvents_Unexpanded_Sequence",
            table: "EngineEvents",
            column: "Sequence",
            filter: "\"ExpandedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_EngineEvents_Unexpanded_OrderGroup_Sequence",
            table: "EngineEvents",
            columns: new[] { "OrderGroup", "Sequence" },
            filter: "\"ExpandedAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_EventDeliveries_Event_Recipient_Destination",
            table: "EventDeliveries",
            columns: new[] { "EventId", "RecipientSub", "Destination" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_EventDeliveries_Pending_Destination_OrderGroup_EventSequence",
            table: "EventDeliveries",
            columns: new[] { "Destination", "OrderGroup", "EventSequence" },
            filter: Pending);

        migrationBuilder.CreateIndex(
            name: "IX_EventDeliveries_Pending_Destination_NextAttemptAt",
            table: "EventDeliveries",
            columns: new[] { "Destination", "NextAttemptAt" },
            filter: Pending);

        migrationBuilder.CreateIndex(
            name: "IX_EventDeliveries_Pending_EventCreatedAt",
            table: "EventDeliveries",
            column: "EventCreatedAt",
            filter: Pending);

        migrationBuilder.CreateIndex(
            name: "IX_EventDeliveries_GaveUpAt",
            table: "EventDeliveries",
            column: "GaveUpAt");

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryAttempts_DeliveryId",
            table: "DeliveryAttempts",
            column: "DeliveryId");

        migrationBuilder.CreateIndex(
            name: "IX_CallbackAddresses_OwnerSub",
            table: "CallbackAddresses",
            column: "OwnerSub");

        migrationBuilder.CreateIndex(
            name: "IX_DealRecords_NegotiationId",
            table: "DealRecords",
            column: "NegotiationId",
            unique: true);

        // The lease's one row, free. These migrations carry no target model, so the column types
        // are named here, per provider, as each one creates them above.
        var postgres = IsPostgres(migrationBuilder);
        migrationBuilder.InsertData(
            table: "EventDeliveryLease",
            columns: new[] { "Id", "Holder", "LapsesAt", "PlatformDeliveriesFrom", "PlatformSeenAt" },
            columnTypes: postgres
                ? new[] { "integer", "character varying(64)", "timestamp with time zone", "timestamp with time zone", "timestamp with time zone" }
                : new[] { "INTEGER", "TEXT", "TEXT", "TEXT", "TEXT" },
            values: new object[] { 1, null, null, null, null });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "EngineEvents");
        migrationBuilder.DropTable(name: "EventDeliveries");
        migrationBuilder.DropTable(name: "DeliveryAttempts");
        migrationBuilder.DropTable(name: "CallbackAddresses");
        migrationBuilder.DropTable(name: "CallbackChallengeWindows");
        migrationBuilder.DropTable(name: "DeliveryDestinations");
        migrationBuilder.DropTable(name: "DealRecords");
        migrationBuilder.DropTable(name: "EventDeliveryLease");
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

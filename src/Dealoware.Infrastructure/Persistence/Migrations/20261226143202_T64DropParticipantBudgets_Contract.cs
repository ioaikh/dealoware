using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T64 (E6.4, task document 3): the usage counter of 28 September 2026 goes. Nothing has read it
/// since T22, and nothing has written it since the release named below. Its rows go with it, by
/// design; no other table is touched. The release named below never uses the table, so it runs on
/// the new schema; its migrate step and its database check list the table and refuse a schema
/// without it (the operator's note). The Baseline migration and BaselineSchema keep the table:
/// they describe old databases, which still pass through it before this drop.
/// </summary>
// Code stopped using this in release-19
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T64DropParticipantBudgets_Contract : Migration
{
    public const string MigrationId = "20261226143202_T64DropParticipantBudgets_Contract";

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropTable(name: "ParticipantBudgets");

    /// <summary>Makes the Baseline's table and index again, empty.</summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ParticipantBudgets",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ParticipantSub = table.Column<string>(maxLength: 256, nullable: false),
                LimitUnits = table.Column<long>(nullable: false),
                UsedUnits = table.Column<long>(nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_ParticipantBudgets", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ParticipantBudgets_ParticipantSub",
            table: "ParticipantBudgets",
            column: "ParticipantSub",
            unique: true);
    }
}

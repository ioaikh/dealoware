using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T64 (E7.1, task document 2.2, 2.7): migration 28, the mark on a move's event. One addition; no
/// row is written or changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>EngineEvents</c>: <c>DoorwayBotId</c>, the assistant bot whose key made the move at
/// the doorway, nullable with no default, no index and no foreign key, as T22's column of the
/// offer history. The previous release, which does not name it, still inserts valid events, and
/// every event recorded before T64 reads null: by hand, or not known.</item>
/// </list>
/// No table and no time column, so the grants, the database check's lists and the SQLite time
/// columns do not change, and the previous release's migrate step passes on the new schema (CI's
/// upgrade rehearsal runs it). A rollback skips that step all the same, as since T13 (task
/// document 2.8). Incremental after the frozen 15-table stamp: nothing here goes into
/// BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T64DoorwayMoveMark : Migration
{
    public const string MigrationId = "20261226110454_T64DoorwayMoveMark";

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<Guid>(
            name: "DoorwayBotId",
            table: "EngineEvents",
            nullable: true);

    /// <summary>
    /// Takes the column away again by plain SQL that both providers run, as T18's to T63's
    /// migrations do (EF's DropColumn needs a table rebuild on SQLite, and these migrations carry
    /// no target model to rebuild from). The column is in no index or key.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE \"EngineEvents\" DROP COLUMN \"DoorwayBotId\";");
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T30 (E7.1): migration 36, the full bot's mark on an event. One addition; no row is written or
/// changed; no raw SQL and no trigger.
/// <list type="bullet">
/// <item><c>EngineEvents</c>: <c>FullBotId</c>, the full bot through which a participant did what
/// the event tells, nullable with no default, no index and no foreign key, as T64's
/// <c>DoorwayBotId</c>. The previous release, which does not name it, still inserts valid events,
/// and every event recorded before T30 reads null.</item>
/// </list>
/// No table and no time column, so the grants, the database check's lists and the SQLite time
/// columns do not change. Incremental after the frozen 15-table stamp: nothing here goes into
/// BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T30FullBotMark : Migration
{
    public const string MigrationId = "20261230152000_T30FullBotMark";

    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<Guid>(
            name: "FullBotId",
            table: "EngineEvents",
            nullable: true);

    /// <summary>
    /// Takes the column away again by plain SQL that both providers run, as T64's migration does
    /// (EF's DropColumn needs a table rebuild on SQLite, and these migrations carry no target model
    /// to rebuild from). The column is in no index or key.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("ALTER TABLE \"EngineEvents\" DROP COLUMN \"FullBotId\";");
}

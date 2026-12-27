using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T47 (E9.1, E9.4, task document 3.6, 3.7): migration 33, the knowledge files. Additions only:
/// three tables with their keys, indexes and checks; no row is written or changed, no raw SQL and
/// no trigger. No foreign key, as T22's doorway rows: a file stands whatever later happens to its
/// subject's row.
/// <list type="bullet">
/// <item><c>KnowledgeFiles</c>: one file per kind, subject, audience and owner
/// (<c>IX_KnowledgeFiles_Subject</c>, unique), and an owner's files
/// (<c>IX_KnowledgeFiles_Participant</c>). <c>CK_KnowledgeFiles_SubjectKind</c> and
/// <c>CK_KnowledgeFiles_Audience</c> are in the table's own create, so they narrow
/// nothing. <c>Size</c> is the body's length, written with it.</item>
/// <item><c>KnowledgeRevisions</c>: a file's history, one row per version of it
/// (<c>IX_KnowledgeRevisions_File</c>, unique).</item>
/// <item><c>KnowledgeSuggestions</c>: what assistants proposed, by owner, status and time
/// (<c>IX_KnowledgeSuggestions_Participant</c>); <c>CK_KnowledgeSuggestions_Status</c> in its own
/// create.</item>
/// </list>
/// The previous release maps none of the three, so it runs on the new schema; its migrate step
/// refuses a database that holds a migration it does not know, so a rollback skips that step (task
/// document 2.15). Incremental after the frozen 15-table stamp: nothing here goes into
/// BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T47Knowledge : Migration
{
    public const string MigrationId = "20261226190434_T47Knowledge";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "KnowledgeFiles",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                SubjectKind = table.Column<string>(maxLength: 12, nullable: false),
                SubjectId = table.Column<Guid>(nullable: false),
                Audience = table.Column<string>(maxLength: 8, nullable: false),
                Body = table.Column<string>(nullable: false),
                Size = table.Column<int>(nullable: false),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeFiles", x => x.Id);
                table.CheckConstraint(
                    "CK_KnowledgeFiles_SubjectKind",
                    "\"SubjectKind\" IN ('participant', 'bot', 'listing')");
                table.CheckConstraint(
                    "CK_KnowledgeFiles_Audience",
                    "\"Audience\" IN ('public', 'private')");
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeRevisions",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                FileId = table.Column<Guid>(nullable: false),
                Version = table.Column<uint>(nullable: false),
                Body = table.Column<string>(nullable: false),
                Source = table.Column<string>(maxLength: 12, nullable: false),
                Via = table.Column<string>(maxLength: 12, nullable: true),
                BotId = table.Column<Guid>(nullable: true),
                SuggestionId = table.Column<Guid>(nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeRevisions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeSuggestions",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ParticipantId = table.Column<Guid>(nullable: false),
                SubjectKind = table.Column<string>(maxLength: 12, nullable: false),
                SubjectId = table.Column<Guid>(nullable: false),
                Audience = table.Column<string>(maxLength: 8, nullable: false),
                Lines = table.Column<string>(nullable: false),
                BotId = table.Column<Guid>(nullable: false),
                NegotiationId = table.Column<Guid>(nullable: true),
                Status = table.Column<string>(maxLength: 12, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                DecidedAt = table.Column<DateTimeOffset>(nullable: true),
                DecidedVia = table.Column<string>(maxLength: 12, nullable: true),
                DecidedByBotId = table.Column<Guid>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeSuggestions", x => x.Id);
                table.CheckConstraint(
                    "CK_KnowledgeSuggestions_Status",
                    "\"Status\" IN ('waiting', 'approved', 'rejected', 'added')");
            });

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeFiles_Subject",
            table: "KnowledgeFiles",
            columns: new[] { "SubjectKind", "SubjectId", "Audience", "ParticipantId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeFiles_Participant",
            table: "KnowledgeFiles",
            column: "ParticipantId");

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeRevisions_File",
            table: "KnowledgeRevisions",
            columns: new[] { "FileId", "Version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeSuggestions_Participant",
            table: "KnowledgeSuggestions",
            columns: new[] { "ParticipantId", "Status", "CreatedAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "KnowledgeSuggestions");
        migrationBuilder.DropTable(name: "KnowledgeRevisions");
        migrationBuilder.DropTable(name: "KnowledgeFiles");
    }
}

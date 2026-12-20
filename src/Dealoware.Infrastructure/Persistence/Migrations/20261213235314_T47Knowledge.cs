using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T47Knowledge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "KnowledgeFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    SubjectKind = table.Column<string>(maxLength: 20, nullable: false),
                    SubjectId = table.Column<string>(maxLength: 64, nullable: false),
                    Audience = table.Column<string>(maxLength: 20, nullable: false),
                    Body = table.Column<string>(nullable: false),
                    Version = table.Column<uint>(nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KnowledgeRevisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(nullable: false),
                    FileId = table.Column<Guid>(nullable: false),
                    Version = table.Column<uint>(nullable: false),
                    Body = table.Column<string>(nullable: false),
                    At = table.Column<DateTimeOffset>(nullable: false)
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
                    OwnerSub = table.Column<string>(maxLength: 256, nullable: false),
                    SubjectKind = table.Column<string>(maxLength: 20, nullable: false),
                    SubjectId = table.Column<string>(maxLength: 64, nullable: false),
                    Audience = table.Column<string>(maxLength: 20, nullable: false),
                    Body = table.Column<string>(nullable: false),
                    Status = table.Column<string>(maxLength: 20, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                    DecidedAt = table.Column<DateTimeOffset>(nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeSuggestions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeFiles_SubjectKind_SubjectId_Audience",
                table: "KnowledgeFiles",
                columns: new[] { "SubjectKind", "SubjectId", "Audience" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KnowledgeFiles");

            migrationBuilder.DropTable(
                name: "KnowledgeRevisions");

            migrationBuilder.DropTable(
                name: "KnowledgeSuggestions");
        }
    }
}

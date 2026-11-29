using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T11a (T11 spec §12.1): the listing's searchable text, its mark, the word list
/// and the seven search indexes, all on <c>Artifacts</c>. Additions only: no
/// existing column, index or key changes, and no row is filled; the migrate
/// step's refill pass fills them (spec §9.4).
/// <para>
/// Part 1, through the model on both providers: <c>SearchNames</c>,
/// <c>SearchDescriptions</c> and <c>SearchProperties</c> (text) and
/// <c>SearchTextVersion</c> (the type of <c>Version</c>), each nullable with no
/// default, so an insert of the previous release, which does not name them,
/// still works and leaves the row stale; and indexes 2, 3 and 4, none unique.
/// </para>
/// <para>
/// Part 2, raw SQL on PostgreSQL only, in the pattern of
/// <see cref="AdminAuditLogAppendOnly"/>: the word list and indexes 1, 5, 6 and
/// 7, from <see cref="ListingSearchRules.PostgresStatements"/>, one statement per
/// call with no comment inside, each safe to run twice. The text is the one
/// class's (spec §9.7). Do not add these columns to BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class ListingSearchWordList : Migration
{
    public const string MigrationId = "20261129000100_ListingSearchWordList";

    /// <summary>The three text columns, in the order they are added.</summary>
    public static readonly IReadOnlyList<string> TextColumns =
        [ListingSearchRules.NamesColumn, ListingSearchRules.DescriptionsColumn, ListingSearchRules.PropertiesColumn];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var column in TextColumns)
        {
            migrationBuilder.AddColumn<string>(
                name: column,
                table: ListingSearchRules.Table,
                nullable: true);
        }

        migrationBuilder.AddColumn<uint>(
            name: ListingSearchRules.MarkColumn,
            table: ListingSearchRules.Table,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: ListingSearchRules.NewestIndex,
            table: ListingSearchRules.Table,
            columns: ["CreatedAt", "Id"],
            descending: [true, true],
            filter: ListingSearchRules.ActiveCondition);

        migrationBuilder.CreateIndex(
            name: ListingSearchRules.StateCategoryIndex,
            table: ListingSearchRules.Table,
            columns: ["LocationState", "Category", "CreatedAt", "Id"],
            descending: [false, false, true, true],
            filter: ListingSearchRules.ActiveCondition);

        migrationBuilder.CreateIndex(
            name: ListingSearchRules.ZipIndex,
            table: ListingSearchRules.Table,
            columns: ["LocationZip", "CreatedAt", "Id"],
            descending: [false, true, true],
            filter: ListingSearchRules.ActiveCondition);

        if (!IsPostgres(migrationBuilder))
            return;

        foreach (var sql in ListingSearchRules.PostgresStatements)
            migrationBuilder.Sql(sql);
    }

    /// <summary>
    /// Takes it all away again. On PostgreSQL first the four raw indexes and the word
    /// list, because a stored generated column blocks dropping the columns it reads;
    /// then the model's part. The columns go by plain SQL that both providers run, as
    /// in the T10a migration: EF's DropColumn needs a table rebuild on SQLite, and
    /// these migrations carry no target model to rebuild from. Once their indexes are
    /// gone, none of the columns is in an index, a key or a constraint.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (IsPostgres(migrationBuilder))
        {
            foreach (var sql in ListingSearchRules.PostgresUndoStatements)
                migrationBuilder.Sql(sql);
        }

        foreach (var index in new[] { ListingSearchRules.ZipIndex, ListingSearchRules.StateCategoryIndex, ListingSearchRules.NewestIndex })
            migrationBuilder.DropIndex(name: index, table: ListingSearchRules.Table);

        foreach (var column in TextColumns.Reverse().Prepend(ListingSearchRules.MarkColumn))
            migrationBuilder.Sql($"ALTER TABLE \"{ListingSearchRules.Table}\" DROP COLUMN \"{column}\";");
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

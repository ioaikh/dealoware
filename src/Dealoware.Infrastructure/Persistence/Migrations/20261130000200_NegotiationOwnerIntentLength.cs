using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T12 (T12 spec §10.1): <c>Negotiations.PartyBIntent</c>, the owner's intent, from 50 to 256
/// characters on PostgreSQL, so that a listing's whole intent fits (a listing's intent may hold
/// 256). <c>PartyAIntent</c> stays 50, the limit of the caller's own intent.
/// <para>
/// EF's own column operation, with no column type named and no raw SQL, so that the release
/// check reads it as a lengthening (spec §10.2, rule 1). Required before and after. No index,
/// no table, no data written; old rows are not touched. A longer <c>character varying</c>
/// keeps the stored values as they are: PostgreSQL takes a brief lock on the table and does
/// not rewrite it. The previous release reads and writes the longer column unchanged.
/// </para>
/// <para>
/// PostgreSQL only, in the pattern of <see cref="AdminAuditLogAppendOnly"/>: SQLite stores text
/// with no length, so it needs nothing. Do not add this change to BaselineSchema.
/// </para>
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class NegotiationOwnerIntentLength : Migration
{
    public const string MigrationId = "20261130000200_NegotiationOwnerIntentLength";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (!IsPostgres(migrationBuilder))
            return;

        migrationBuilder.AlterColumn<string>(
            name: "PartyBIntent",
            table: "Negotiations",
            maxLength: 256,
            nullable: false,
            oldMaxLength: 50,
            oldNullable: false);
    }

    /// <summary>
    /// Back to 50, on PostgreSQL. It fails if a longer intent is stored: that is right, because
    /// a narrower column would lose data.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (!IsPostgres(migrationBuilder))
            return;

        migrationBuilder.AlterColumn<string>(
            name: "PartyBIntent",
            table: "Negotiations",
            maxLength: 50,
            nullable: false,
            oldMaxLength: 256,
            oldNullable: false);
    }

    private static bool IsPostgres(MigrationBuilder migrationBuilder)
        => string.Equals(
            migrationBuilder.ActiveProvider,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);
}

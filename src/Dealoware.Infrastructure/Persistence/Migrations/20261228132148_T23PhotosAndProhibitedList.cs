using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dealoware.Infrastructure.Persistence.Migrations;

/// <summary>
/// T23a (E1.5, E1.6, A5, task document 3.2): migration 34, the photos of listings and the prohibited
/// list. Additions only: no row of the release before it is written or changed.
/// <list type="bullet">
/// <item><c>ListingPhotos</c>: a photo's row from its slot on; the files are never in the database. A
/// listing's photos (<c>IX_ListingPhotos_ArtifactId_CreatedAt</c>), a person's slots
/// (<c>IX_ListingPhotos_RequestedBySub_CreatedAt</c>), the ones that wait for the worker and the ones
/// not swept yet (two partial indexes). A listing that has rows here cannot be deleted from the
/// database, since the rows are how the files are found.</item>
/// <item><c>ProhibitedEntries</c>: the list's categories and terms, a matching form once for its kind
/// among the rows not deleted (<c>IX_ProhibitedEntries_Kind_Normalized</c>), with its starting rows.
/// They are the model's seed data (<c>ProhibitedListStart</c>), written here once and never changed
/// afterwards: a later migration would write over the operator's own changes.</item>
/// <item><c>ListingHolds</c> gains <c>Findings</c> and <c>ReleasedTextHash</c>, both nullable with no
/// default, so every stored row and every insert of the release before it has null, and the index
/// <c>IX_ListingHolds_ArtifactId_HeldAt</c>, which is not unique and refuses nothing.</item>
/// </list>
/// The checks are in the two tables' own create, so they narrow nothing. The previous release maps
/// neither table; its migrate step refuses a database that holds a migration it does not know, so a
/// rollback skips that step. Incremental after the frozen 15-table stamp: nothing here goes into
/// BaselineSchema.
/// </summary>
[DbContext(typeof(DealowareDbContext))]
[Migration(MigrationId)]
public partial class T23PhotosAndProhibitedList : Migration
{
    public const string MigrationId = "20261228132148_T23PhotosAndProhibitedList";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Findings",
            table: "ListingHolds",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReleasedTextHash",
            table: "ListingHolds",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ListingPhotos",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                ArtifactId = table.Column<Guid>(nullable: false),
                RequestedBySub = table.Column<string>(maxLength: 256, nullable: false),
                State = table.Column<string>(maxLength: 12, nullable: false),
                RefusedReason = table.Column<string>(maxLength: 40, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false),
                UploadExpiresAt = table.Column<DateTimeOffset>(nullable: false),
                UploadedAt = table.Column<DateTimeOffset>(nullable: true),
                Attempts = table.Column<int>(nullable: false),
                Lapses = table.Column<int>(nullable: false),
                NextTryAt = table.Column<DateTimeOffset>(nullable: true),
                LeaseUntil = table.Column<DateTimeOffset>(nullable: true),
                LastTakenAt = table.Column<DateTimeOffset>(nullable: true),
                CheckedAt = table.Column<DateTimeOffset>(nullable: true),
                FilesAttempt = table.Column<int>(nullable: true),
                Width = table.Column<int>(nullable: true),
                Height = table.Column<int>(nullable: true),
                Labels = table.Column<string>(nullable: true),
                DeletedAt = table.Column<DateTimeOffset>(nullable: true),
                SweptAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ListingPhotos", x => x.Id);
                table.CheckConstraint(
                    "CK_ListingPhotos_State",
                    "\"State\" IN ('uploading', 'checking', 'shown', 'held', 'refused')");
                table.ForeignKey(
                    name: "FK_ListingPhotos_Artifacts_ArtifactId",
                    column: x => x.ArtifactId,
                    principalTable: "Artifacts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ProhibitedEntries",
            columns: table => new
            {
                Id = table.Column<Guid>(nullable: false),
                Kind = table.Column<string>(maxLength: 10, nullable: false),
                Text = table.Column<string>(maxLength: 100, nullable: false),
                Normalized = table.Column<string>(maxLength: 100, nullable: false),
                CategoryId = table.Column<Guid>(nullable: true),
                Outcome = table.Column<string>(maxLength: 10, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(nullable: false),
                DeletedAt = table.Column<DateTimeOffset>(nullable: true),
                Version = table.Column<uint>(nullable: false, defaultValue: 0u)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProhibitedEntries", x => x.Id);
                table.CheckConstraint(
                    "CK_ProhibitedEntries_Shape",
                    "(\"Outcome\" IS NULL OR \"Outcome\" IN ('hold', 'block')) AND "
                    + "((\"Kind\" = 'category' AND \"CategoryId\" IS NULL AND \"Outcome\" IS NOT NULL) OR "
                    + "(\"Kind\" = 'term' AND (\"CategoryId\" IS NOT NULL OR \"Outcome\" IS NOT NULL)))");
                table.ForeignKey(
                    name: "FK_ProhibitedEntries_ProhibitedEntries_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "ProhibitedEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ListingHolds_ArtifactId_HeldAt",
            table: "ListingHolds",
            columns: new[] { "ArtifactId", "HeldAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ListingPhotos_ArtifactId_CreatedAt",
            table: "ListingPhotos",
            columns: new[] { "ArtifactId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ListingPhotos_RequestedBySub_CreatedAt",
            table: "ListingPhotos",
            columns: new[] { "RequestedBySub", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ListingPhotos_NextTryAt",
            table: "ListingPhotos",
            column: "NextTryAt",
            filter: "\"NextTryAt\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ListingPhotos_Unswept",
            table: "ListingPhotos",
            column: "Id",
            filter: "\"SweptAt\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ProhibitedEntries_CategoryId",
            table: "ProhibitedEntries",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_ProhibitedEntries_Kind_Normalized",
            table: "ProhibitedEntries",
            columns: new[] { "Kind", "Normalized" },
            unique: true,
            filter: "\"DeletedAt\" IS NULL");

        // The starting rows as plain SQL that both providers run, as the engine settings' were: EF's
        // InsertData needs the column types of a target model, which these migrations do not carry.
        // The IDs are upper case and the times have seven digits, as SQLite keeps them; PostgreSQL
        // reads both.
        migrationBuilder.Sql(
            """
            INSERT INTO "ProhibitedEntries" ("Id", "Kind", "Text", "Normalized", "CategoryId", "Outcome", "CreatedAt", "UpdatedAt", "Version") VALUES
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000100', 'category', 'Stolen property', 'stolen property', NULL, 'block', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'category', 'Weapons', 'weapons', NULL, 'block', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000300', 'category', 'Another person''s identity documents', 'another person s identity documents', NULL, 'block', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'category', 'Controlled substances', 'controlled substances', NULL, 'block', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000500', 'category', 'Sexual, gory or hateful pictures', 'sexual gory or hateful pictures', NULL, 'block', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000101', 'term', 'stolen property', 'stolen property', 'B7D2C0E4-3A51-4F86-9C1E-23A000000100', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000102', 'term', 'stolen goods', 'stolen goods', 'B7D2C0E4-3A51-4F86-9C1E-23A000000100', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000103', 'term', 'serial number removed', 'serial number removed', 'B7D2C0E4-3A51-4F86-9C1E-23A000000100', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000104', 'term', 'vin removed', 'vin removed', 'B7D2C0E4-3A51-4F86-9C1E-23A000000100', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000105', 'term', 'icloud locked', 'icloud locked', 'B7D2C0E4-3A51-4F86-9C1E-23A000000100', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000201', 'term', 'assault rifle', 'assault rifle', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000202', 'term', 'ghost gun', 'ghost gun', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000203', 'term', 'live grenade', 'live grenade', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000204', 'term', 'pipe bomb', 'pipe bomb', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000205', 'term', 'live ammunition', 'live ammunition', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000206', 'term', 'bump stock', 'bump stock', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000207', 'term', 'guns', 'guns', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000208', 'term', 'firearm', 'firearm', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000209', 'term', 'handgun', 'handgun', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000210', 'term', 'pistol', 'pistol', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000211', 'term', 'revolver', 'revolver', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000212', 'term', 'rifle', 'rifle', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000213', 'term', 'shotgun', 'shotgun', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000214', 'term', 'ammo', 'ammo', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000215', 'term', 'ammunition', 'ammunition', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000216', 'term', 'silencer', 'silencer', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000217', 'term', 'grenade', 'grenade', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000218', 'term', 'explosives', 'explosives', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000219', 'term', 'switchblade', 'switchblade', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000220', 'term', 'brass knuckles', 'brass knuckles', 'B7D2C0E4-3A51-4F86-9C1E-23A000000200', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000301', 'term', 'fake id', 'fake id', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000302', 'term', 'fake passport', 'fake passport', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000303', 'term', 'fake driver''s license', 'fake driver s license', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000304', 'term', 'passport for sale', 'passport for sale', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000305', 'term', 'social security card', 'social security card', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000306', 'term', 'birth certificate', 'birth certificate', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000307', 'term', 'green card', 'green card', 'B7D2C0E4-3A51-4F86-9C1E-23A000000300', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000401', 'term', 'cocaine', 'cocaine', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000402', 'term', 'heroin', 'heroin', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000403', 'term', 'fentanyl', 'fentanyl', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000404', 'term', 'methamphetamine', 'methamphetamine', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000405', 'term', 'crystal meth', 'crystal meth', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000406', 'term', 'mdma', 'mdma', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000407', 'term', 'magic mushrooms', 'magic mushrooms', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', NULL, '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000408', 'term', 'oxycodone', 'oxycodone', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000409', 'term', 'oxycontin', 'oxycontin', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000410', 'term', 'xanax', 'xanax', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000411', 'term', 'adderall', 'adderall', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000412', 'term', 'vicodin', 'vicodin', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000413', 'term', 'percocet', 'percocet', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000414', 'term', 'ketamine', 'ketamine', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000415', 'term', 'marijuana', 'marijuana', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000416', 'term', 'cannabis', 'cannabis', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000417', 'term', 'thc', 'thc', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000418', 'term', 'meth', 'meth', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000419', 'term', 'steroids', 'steroids', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000420', 'term', 'prescription pills', 'prescription pills', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000421', 'term', 'weed for sale', 'weed for sale', 'B7D2C0E4-3A51-4F86-9C1E-23A000000400', 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000901', 'term', 'stolen', 'stolen', NULL, 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000902', 'term', 'counterfeit', 'counterfeit', NULL, 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0),
            ('B7D2C0E4-3A51-4F86-9C1E-23A000000903', 'term', '1:1 replica', '1 1 replica', NULL, 'hold', '2026-12-28T00:00:00.0000000Z', '2026-12-28T00:00:00.0000000Z', 0);
            """);
    }

    /// <summary>
    /// Takes the two tables, the index and the two columns away again. The columns go by plain SQL
    /// that both providers run, as in T10d's migration: EF's DropColumn needs a table rebuild on
    /// SQLite, and these migrations carry no target model to rebuild from. The words with a category
    /// go first: SQLite empties a table row by row before it drops it, and would refuse a category
    /// that still has words.
    /// </summary>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM \"ProhibitedEntries\" WHERE \"CategoryId\" IS NOT NULL;");
        migrationBuilder.DropTable(name: "ProhibitedEntries");
        migrationBuilder.DropTable(name: "ListingPhotos");
        migrationBuilder.DropIndex(name: "IX_ListingHolds_ArtifactId_HeldAt", table: "ListingHolds");
        migrationBuilder.Sql("ALTER TABLE \"ListingHolds\" DROP COLUMN \"ReleasedTextHash\";");
        migrationBuilder.Sql("ALTER TABLE \"ListingHolds\" DROP COLUMN \"Findings\";");
    }
}

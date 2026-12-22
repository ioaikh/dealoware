using Microsoft.EntityFrameworkCore.Migrations;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// The database-change check of a release (T09 spec §2.2, <see cref="ReleaseMigrationRules"/>).
/// <para>
/// <see cref="TheMigrationsSinceTheLastRelease_OnlyAdd"/> is the check itself: it reads the
/// migrations added since the last <c>release-*</c> tag from git. It needs the full history and
/// the tags. CI's "Database changes" job runs it with them and with
/// <c>DEALOWARE_RELEASE_MIGRATION_CHECK=required</c>, where a missing history is a failure.
/// Elsewhere (the shallow clone of the main test job) it says why it could not look, and passes.
/// </para>
/// The other tests show each rule on migrations written for the test.
/// </summary>
public class ReleaseMigrationRulesTests
{
    public const string RequiredVariable = "DEALOWARE_RELEASE_MIGRATION_CHECK";

    private static readonly IReadOnlySet<string> NoReleases = new HashSet<string>();

    private readonly ITestOutputHelper _output;

    public ReleaseMigrationRulesTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // ---- The check on this repository ----------------------------------------------------

    [Fact]
    public void TheMigrationsSinceTheLastRelease_OnlyAdd()
    {
        var required = string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "required", StringComparison.OrdinalIgnoreCase);
        var root = ReleaseMigrationRules.FindRepoRoot();
        if (root is null)
        {
            Assert.False(required, "The repository was not found above the test's folder.");
            _output.WriteLine("Not checked: the repository was not found above the test's folder.");
            return;
        }

        var migrations = ReleaseMigrationRules.MigrationsOfTheApp();
        var (history, whyNot) = ReleaseMigrationRules.ReadHistory(root, migrations.Keys.ToList());
        if (history is null)
        {
            Assert.False(required, $"Not checked: {whyNot}. The CI job must check out the full history with its tags.");
            _output.WriteLine($"Not checked: {whyNot}. CI's 'Database changes' job checks it.");
            return;
        }

        if (history.LastRelease is null)
        {
            _output.WriteLine("No release-* tag yet: there is no previous release that has to keep working. Nothing to check.");
            return;
        }

        var added = history.AddedIds
            .Select(id => ReleaseMigrationRules.Read(id, SourceOf(root, id), migrations[id]))
            .ToList();
        // The last release's model: every table its migrations made. A table dropped and made
        // again in this release is therefore not "new".
        var releasedTables = ReleaseMigrationRules.TablesCreatedBy(history.ReleasedIds
            .Select(id => ReleaseMigrationRules.Read(id, string.Empty, migrations[id])));
        var findings = history.ReleasedChanged
            .Concat(ReleaseMigrationRules.Check(added, history.TaggedReleases, releasedTables))
            .ToList();

        _output.WriteLine($"Last release: {history.LastRelease}. Migrations added since: {(added.Count == 0 ? "none" : string.Join(", ", history.AddedIds))}.");
        Assert.True(
            findings.Count == 0,
            $"Since {history.LastRelease}, the database must only gain (T09 spec §2.2):\n  " + string.Join("\n  ", findings)
            + "\nA removal goes in a later migration named *_Contract, with the comment '// Code stopped using this in release-<n>'.");
    }

    [Fact]
    public void EveryMigration_IsTheFileOfTheSameName()
    {
        // The check finds a migration's file by its ID; a migration in another file would not be read.
        var root = ReleaseMigrationRules.FindRepoRoot();
        if (root is null)
        {
            _output.WriteLine("Not checked: the repository was not found above the test's folder.");
            return;
        }

        var onDisk = ReleaseMigrationRules.MigrationFilesOnDisk(root);
        var ids = ReleaseMigrationRules.MigrationsOfTheApp().Keys.ToList();
        Assert.NotEmpty(ids);
        foreach (var id in ids)
        {
            Assert.Contains(id + ".cs", onDisk);
        }
    }

    // ---- Each rule ------------------------------------------------------------------------

    [Fact]
    public void ATestMigrationThatDropsAColumn_IsRefused()
    {
        var findings = Check(new DropsAColumn());

        var f = Assert.Single(findings);
        Assert.Equal("drop", f.Rule);
        Assert.Contains("Participants.DisplayName", f.Detail);
    }

    [Theory]
    [InlineData(typeof(DropsATable), "drop")]
    [InlineData(typeof(DropsAnIndex), "drop")]
    [InlineData(typeof(DropsAForeignKey), "drop")]
    [InlineData(typeof(RenamesAColumn), "rename")]
    [InlineData(typeof(RenamesATable), "rename")]
    [InlineData(typeof(ChangesAType), "type change")]
    [InlineData(typeof(MakesAColumnRequired), "made required")]
    [InlineData(typeof(MakesAColumnRequiredWithADefault), "made required")]
    [InlineData(typeof(AddsAUniqueIndexToAnOldTable), "narrowed")]
    [InlineData(typeof(AddsAUniqueConstraintToAnOldTable), "narrowed")]
    [InlineData(typeof(AddsAForeignKeyToAnOldTable), "narrowed")]
    [InlineData(typeof(RawSqlSetNotNull), "raw SQL")]
    [InlineData(typeof(RawSqlAddConstraint), "raw SQL")]
    [InlineData(typeof(RawSqlTruncate), "raw SQL")]
    [InlineData(typeof(RawSqlDelete), "raw SQL")]
    [InlineData(typeof(AddsARequiredColumnWithNoDefault), "required without default")]
    [InlineData(typeof(ShortensAColumn), "narrowed")]
    [InlineData(typeof(AddsACheckToAnOldTable), "narrowed")]
    [InlineData(typeof(RawSqlDrop), "raw SQL")]
    [InlineData(typeof(RawSqlRename), "raw SQL")]
    [InlineData(typeof(RawSqlAlterType), "raw SQL")]
    public void EachKindOfRemoval_IsRefused(Type migration, string rule)
    {
        var findings = Check((Migration)Activator.CreateInstance(migration)!);

        Assert.Contains(findings, f => f.Rule == rule);
    }

    [Theory]
    [InlineData(typeof(AddsATable))]
    [InlineData(typeof(AddsANullableColumn))]
    [InlineData(typeof(AddsARequiredColumnWithADefault))]
    [InlineData(typeof(AddsAnIndex))]
    [InlineData(typeof(LengthensAColumn))]
    [InlineData(typeof(RawSqlThatOnlyAdds))]
    public void AnAddition_Passes(Type migration)
    {
        var findings = Check((Migration)Activator.CreateInstance(migration)!);

        Assert.Empty(findings);
    }

    [Fact]
    public void ATableMadeInTheSameRelease_MayStillChange()
    {
        // The previous release never saw it.
        var findings = ReleaseMigrationRules.Check(
            [Read("20990101000000_AddsATable", new AddsATable()), Read("20990101000001_ChangesTheNewTable", new ChangesTheNewTable())],
            NoReleases);

        Assert.Empty(findings);
    }

    [Fact]
    public void ATableDroppedAndMadeAgain_IsNotNew_SoTheDropIsRefused()
    {
        // The last release's model has Offers. This release drops it and makes it again.
        var released = ReleaseMigrationRules.TablesCreatedBy([Read("20990101000000_MakesOffers", new MakesOffers())]);
        var findings = ReleaseMigrationRules.Check(
            [Read("20990102000000_DropsOffers", new DropsOffers()), Read("20990102000001_MakesOffers", new MakesOffers())],
            NoReleases,
            released);

        Assert.Contains(findings, f => f.Rule == "drop" && f.Detail.Contains("Offers"));
    }

    [Fact]
    public void AUniqueIndexOrForeignKey_OnATableOfThisRelease_Passes()
    {
        var findings = ReleaseMigrationRules.Check(
            [Read("20990101000000_AddsATable", new AddsATable()), Read("20990101000001_ConstrainsTheNewTable", new ConstrainsTheNewTable())],
            NoReleases);

        Assert.Empty(findings);
    }

    [Fact]
    public void AUniqueIndex_OnlyOnNullableColumnsAddedInThisRelease_Passes()
    {
        // T20: the previous release leaves the new columns NULL, and NULLs never collide.
        var findings = ReleaseMigrationRules.Check(
            [Read("20990101000000_AddsANullableColumn", new AddsANullableColumn()), Read("20990101000001_IndexesTheNewColumn", new IndexesTheNewColumn())],
            NoReleases);

        Assert.Empty(findings);

        var filtered = Check(new AddsANullableColumnAndAFilteredUniqueIndex());
        Assert.Empty(filtered);
    }

    [Theory]
    [InlineData(typeof(IndexesTheNewColumnWithAnOldOne))]
    [InlineData(typeof(IndexesANewColumnWithADefault))]
    [InlineData(typeof(IndexesANewRequiredColumn))]
    [InlineData(typeof(GivesTheNewColumnADefaultLater))]
    [InlineData(typeof(MakesTheNewColumnRequiredLater))]
    [InlineData(typeof(SetsTheNewColumnsDefaultInSql))]
    [InlineData(typeof(IndexesTheNewColumnWithNullsNotDistinct))]
    public void AUniqueIndex_TouchingAnythingButNewNullableColumns_IsStillRefused(Type migration)
    {
        var findings = ReleaseMigrationRules.Check(
            [Read("20990101000000_" + migration.Name, (Migration)Activator.CreateInstance(migration)!)],
            NoReleases);

        Assert.Contains(findings, f => f.Rule == "narrowed" && f.Detail.Contains("IX_Offers_", StringComparison.Ordinal));
    }

    [Fact]
    public void AUniqueIndex_OnANewNullableColumn_Passes_WhenTheReleasesSqlSetsADefaultOnlyOnAnotherColumn()
    {
        // Review fix L2, the other way: raw SQL that names a different column leaves Note exempt.
        Assert.Empty(Check(new SetsAnotherColumnsDefaultInSql()));
    }

    [Fact]
    public void AUniqueIndex_OnANullableColumnOfAnEarlierRelease_IsStillRefused()
    {
        // The column came in a migration of the last release: old rows may already collide.
        var findings = Check(new IndexesTheNewColumn());

        Assert.Contains(findings, f => f.Rule == "narrowed" && f.Detail.Contains("IX_Offers_Note", StringComparison.Ordinal));
    }

    [Fact]
    public void AContractMigration_WithTheTaggedRelease_Passes()
    {
        var source = "// Code stopped using this in release-3\n";
        var findings = ReleaseMigrationRules.Check(
            [ReleaseMigrationRules.Read("20990101000000_DropOldName_Contract", source, p => WithProvider(new DropsAColumn(), p))],
            new HashSet<string> { "release-3", "release-4" });

        Assert.Empty(findings);
    }

    [Fact]
    public void AContractMigration_WithoutTheComment_IsRefused()
    {
        var findings = ReleaseMigrationRules.Check(
            [ReleaseMigrationRules.Read("20990101000000_DropOldName_Contract", "// no release named\n", p => WithProvider(new DropsAColumn(), p))],
            new HashSet<string> { "release-3" });

        Assert.Equal("contract", Assert.Single(findings).Rule);
    }

    [Fact]
    public void AContractMigration_NamingAReleaseThatIsNotTagged_IsRefused()
    {
        var findings = ReleaseMigrationRules.Check(
            [ReleaseMigrationRules.Read("20990101000000_DropOldName_Contract", "// Code stopped using this in release-9\n", p => WithProvider(new DropsAColumn(), p))],
            new HashSet<string> { "release-3" });

        var f = Assert.Single(findings);
        Assert.Equal("contract", f.Rule);
        Assert.Contains("release-9", f.Detail);
    }

    [Fact]
    public void TheContractComment_DoesNotExcuseAMigrationWithAnotherName()
    {
        var findings = ReleaseMigrationRules.Check(
            [ReleaseMigrationRules.Read("20990101000000_DropOldName", "// Code stopped using this in release-3\n", p => WithProvider(new DropsAColumn(), p))],
            new HashSet<string> { "release-3" });

        Assert.Equal("drop", Assert.Single(findings).Rule);
    }

    [Fact]
    public void AProviderOnlyRemoval_IsFound()
    {
        // Raw SQL only on PostgreSQL: each provider's operations are read.
        var findings = Check(new DropsOnPostgresOnly());

        Assert.Equal("raw SQL", Assert.Single(findings).Rule);
    }

    // ---- T16: the append-only guard of a new table (decision 7 of 20 December 2026) --------

    [Fact]
    public void TheT16Migration_WithItsAppendOnlyGuard_Passes()
    {
        var findings = ReleaseMigrationRules.Check(
            [Read(Dealoware.Infrastructure.Persistence.Migrations.T16OfferHistory.MigrationId, new Dealoware.Infrastructure.Persistence.Migrations.T16OfferHistory())],
            NoReleases);

        Assert.Empty(findings);
    }

    [Fact]
    public void AnAppendOnlyGuard_OnATableOfThisRelease_Passes()
    {
        Assert.Empty(Check(new GuardsANewTable()));
    }

    [Theory]
    [InlineData(typeof(GuardsAnOldTable))]
    [InlineData(typeof(GuardsANewTableWithAFunctionThatDoesMore))]
    [InlineData(typeof(GuardsANewTableWithAFunctionDefinedElsewhere))]
    [InlineData(typeof(GuardsANewTableAndDeletesFromIt))]
    public void AnythingButTheGuard_IsStillRefused(Type migration)
    {
        var findings = Check((Migration)Activator.CreateInstance(migration)!);

        Assert.Contains(findings, f => f.Rule == "raw SQL");
    }

    [Fact]
    public void WithoutAppendOnlyGuards_TakesOutOnlyTheGuardsOfNewTables()
    {
        var newTables = new HashSet<string> { ".Ledger" };
        var guard = GuardSql("Ledger");

        Assert.DoesNotContain("TRIGGER", ReleaseMigrationRules.WithoutAppendOnlyGuards(guard, newTables), StringComparison.Ordinal);
        Assert.Equal(GuardSql("Offers"), ReleaseMigrationRules.WithoutAppendOnlyGuards(GuardSql("Offers"), newTables));
        Assert.Equal("DELETE FROM \"Ledger\";", ReleaseMigrationRules.WithoutAppendOnlyGuards("DELETE FROM \"Ledger\";", newTables));
    }

    // ---- helpers --------------------------------------------------------------------------

    private static IReadOnlyList<ReleaseMigrationRules.Finding> Check(Migration migration)
        => ReleaseMigrationRules.Check([Read("20990101000000_" + migration.GetType().Name, migration)], NoReleases);

    private static ReleaseMigrationRules.ReleaseMigration Read(string id, Migration migration)
        => ReleaseMigrationRules.Read(id, string.Empty, p => WithProvider((Migration)Activator.CreateInstance(migration.GetType())!, p));

    private static Migration WithProvider(Migration migration, string provider)
    {
        migration.ActiveProvider = provider;
        return migration;
    }

    private static string SourceOf(string root, string id)
        => File.ReadAllText(Path.Combine(root, ReleaseMigrationRules.MigrationsFolder, id + ".cs"));

    // ---- Migrations written for the test. Not in the app: no [Migration] or [DbContext]. ----

    private sealed class DropsAColumn : Migration
    {
        protected override void Up(MigrationBuilder b) => b.DropColumn(name: "DisplayName", table: "Participants");
    }

    private sealed class DropsATable : Migration
    {
        protected override void Up(MigrationBuilder b) => b.DropTable(name: "Strategies");
    }

    private sealed class DropsAnIndex : Migration
    {
        protected override void Up(MigrationBuilder b) => b.DropIndex(name: "IX_Offers_NegotiationId", table: "Offers");
    }

    private sealed class DropsAForeignKey : Migration
    {
        protected override void Up(MigrationBuilder b) => b.DropForeignKey(name: "FK_Offers_Negotiations", table: "Offers");
    }

    private sealed class RenamesAColumn : Migration
    {
        protected override void Up(MigrationBuilder b) => b.RenameColumn(name: "Terms", table: "Offers", newName: "Conditions");
    }

    private sealed class RenamesATable : Migration
    {
        protected override void Up(MigrationBuilder b) => b.RenameTable(name: "Offers", newName: "Bids");
    }

    private sealed class ChangesAType : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AlterColumn<long>(name: "Amount", table: "Offers", nullable: false, oldClrType: typeof(decimal), oldNullable: false);
    }

    private sealed class MakesAColumnRequired : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AlterColumn<string>(name: "Terms", table: "Offers", maxLength: 500, nullable: false,
                oldClrType: typeof(string), oldMaxLength: 500, oldNullable: true);
    }

    private sealed class MakesAColumnRequiredWithADefault : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AlterColumn<string>(name: "Terms", table: "Offers", maxLength: 500, nullable: false, defaultValue: "",
                oldClrType: typeof(string), oldMaxLength: 500, oldNullable: true);
    }

    private sealed class AddsARequiredColumnWithNoDefault : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddColumn<int>(name: "Priority", table: "Offers", nullable: false);
    }

    private sealed class AddsARequiredColumnWithADefault : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddColumn<int>(name: "Priority", table: "Offers", nullable: false, defaultValue: 0);
    }

    private sealed class AddsANullableColumn : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
    }

    private sealed class ShortensAColumn : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AlterColumn<string>(name: "Terms", table: "Offers", maxLength: 100, nullable: true,
                oldClrType: typeof(string), oldMaxLength: 500, oldNullable: true);
    }

    private sealed class LengthensAColumn : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AlterColumn<string>(name: "Terms", table: "Offers", maxLength: 1000, nullable: true,
                oldClrType: typeof(string), oldMaxLength: 500, oldNullable: true);
    }

    private sealed class AddsACheckToAnOldTable : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddCheckConstraint(name: "CK_Offers_Amount", table: "Offers", sql: "\"Amount\" > 0");
    }

    private sealed class AddsAUniqueIndexToAnOldTable : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.CreateIndex(name: "IX_Offers_Terms", table: "Offers", column: "Terms", unique: true);
    }

    private sealed class IndexesTheNewColumn : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
    }

    private sealed class AddsANullableColumnAndAFilteredUniqueIndex : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<Guid>(name: "BotId", table: "Offers", nullable: true);
            b.CreateIndex(name: "IX_Offers_BotId", table: "Offers", column: "BotId", unique: true,
                filter: "\"BotId\" IS NOT NULL AND \"RevokedAt\" IS NULL");
        }
    }

    private sealed class IndexesTheNewColumnWithAnOldOne : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.CreateIndex(name: "IX_Offers_Note_Terms", table: "Offers", columns: ["Note", "Terms"], unique: true);
        }
    }

    private sealed class IndexesANewColumnWithADefault : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true, defaultValue: "none");
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
        }
    }

    private sealed class GivesTheNewColumnADefaultLater : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.AlterColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true, defaultValue: "none",
                oldClrType: typeof(string), oldMaxLength: 200, oldNullable: true);
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
        }
    }

    private sealed class MakesTheNewColumnRequiredLater : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.AlterColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: false, defaultValue: "",
                oldClrType: typeof(string), oldMaxLength: 200, oldNullable: true);
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
        }
    }

    private sealed class SetsTheNewColumnsDefaultInSql : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.Sql("ALTER TABLE \"Offers\" ALTER COLUMN \"Note\" SET DEFAULT 'none';");
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
        }
    }

    private sealed class SetsAnotherColumnsDefaultInSql : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.Sql("ALTER TABLE \"Offers\" ALTER COLUMN \"Notes2\" SET DEFAULT 'none';");
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true);
        }
    }

    private sealed class IndexesTheNewColumnWithNullsNotDistinct : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<string>(name: "Note", table: "Offers", maxLength: 200, nullable: true);
            b.CreateIndex(name: "IX_Offers_Note", table: "Offers", column: "Note", unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }

    private sealed class IndexesANewRequiredColumn : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.AddColumn<int>(name: "Priority", table: "Offers", nullable: false, defaultValue: 0);
            b.CreateIndex(name: "IX_Offers_Priority", table: "Offers", column: "Priority", unique: true);
        }
    }

    private sealed class AddsAUniqueConstraintToAnOldTable : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddUniqueConstraint(name: "AK_Offers_Terms", table: "Offers", column: "Terms");
    }

    private sealed class AddsAForeignKeyToAnOldTable : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.AddForeignKey(name: "FK_Offers_Strategies", table: "Offers", column: "StrategyId",
                principalTable: "Strategies", principalColumn: "Id");
    }

    private sealed class RawSqlSetNotNull : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("ALTER TABLE \"Offers\" ALTER COLUMN \"Terms\" SET NOT NULL;");
    }

    private sealed class RawSqlAddConstraint : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("ALTER TABLE \"Offers\" ADD CONSTRAINT ck_amount CHECK (\"Amount\" > 0);");
    }

    private sealed class RawSqlTruncate : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("TRUNCATE \"AdminSessions\";");
    }

    private sealed class RawSqlDelete : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("delete from \"Offers\" where \"Amount\" = 0;");
    }

    private sealed class MakesOffers : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.CreateTable(
                name: "Offers",
                columns: t => new { Id = t.Column<Guid>(nullable: false) },
                constraints: t => t.PrimaryKey("PK_Offers", x => x.Id));
    }

    private sealed class DropsOffers : Migration
    {
        protected override void Up(MigrationBuilder b) => b.DropTable(name: "Offers");
    }

    private sealed class ConstrainsTheNewTable : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.CreateIndex(name: "IX_ReleaseNotes_Text", table: "ReleaseNotes", column: "Text", unique: true);
            b.AddForeignKey(name: "FK_ReleaseNotes_Offers", table: "ReleaseNotes", column: "Id",
                principalTable: "Offers", principalColumn: "Id");
            b.AlterColumn<string>(name: "Text", table: "ReleaseNotes", maxLength: 100, nullable: false,
                oldClrType: typeof(string), oldMaxLength: 200, oldNullable: true);
        }
    }

    private sealed class AddsATable : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.CreateTable(
                name: "ReleaseNotes",
                columns: t => new
                {
                    Id = t.Column<Guid>(nullable: false),
                    Text = t.Column<string>(maxLength: 200, nullable: false)
                },
                constraints: t => t.PrimaryKey("PK_ReleaseNotes", x => x.Id));
            b.AddCheckConstraint(name: "CK_ReleaseNotes_Text", table: "ReleaseNotes", sql: "length(\"Text\") > 0");
        }
    }

    private sealed class ChangesTheNewTable : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            b.DropColumn(name: "Text", table: "ReleaseNotes");
            b.RenameTable(name: "ReleaseNotes", newName: "ReleaseNotesV2");
        }
    }

    private sealed class AddsAnIndex : Migration
    {
        protected override void Up(MigrationBuilder b)
            => b.CreateIndex(name: "IX_Offers_Currency", table: "Offers", column: "Currency");
    }

    private sealed class RawSqlDrop : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("drop view if exists offer_totals;");
    }

    private sealed class RawSqlRename : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("ALTER TABLE \"Offers\" RENAME COLUMN \"Terms\" TO \"Conditions\";");
    }

    private sealed class RawSqlAlterType : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("ALTER TABLE \"Offers\" ALTER COLUMN \"Amount\" TYPE bigint;");
    }

    private sealed class RawSqlThatOnlyAdds : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql("CREATE INDEX IF NOT EXISTS ix_offers_sent ON \"Offers\" (\"SentAt\");");
    }

    private sealed class DropsOnPostgresOnly : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            if (ActiveProvider == ReleaseMigrationRules.PostgresProvider)
            {
                b.Sql("DROP TRIGGER IF EXISTS offers_touch ON \"Offers\";");
            }
        }
    }

    private const string RefusingFunctionSql =
        "CREATE OR REPLACE FUNCTION \"ledger_append_only\"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'Ledger is append-only'; END; $$;";

    private static string TriggersSql(string table) =>
        $"CREATE TRIGGER \"ledger_append_only_row\" BEFORE UPDATE OR DELETE ON \"{table}\" FOR EACH ROW EXECUTE PROCEDURE \"ledger_append_only\"();\n"
        + $"CREATE TRIGGER \"ledger_append_only_truncate\" BEFORE TRUNCATE ON \"{table}\" FOR EACH STATEMENT EXECUTE PROCEDURE \"ledger_append_only\"();";

    private static string GuardSql(string table) => RefusingFunctionSql + "\n" + TriggersSql(table);

    private static void CreateLedger(MigrationBuilder b)
        => b.CreateTable(
            name: "Ledger",
            columns: t => new { Id = t.Column<Guid>(nullable: false) },
            constraints: t => t.PrimaryKey("PK_Ledger", x => x.Id));

    private sealed class GuardsANewTable : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            CreateLedger(b);
            if (ActiveProvider == ReleaseMigrationRules.PostgresProvider)
                b.Sql(GuardSql("Ledger"));
        }
    }

    private sealed class GuardsAnOldTable : Migration
    {
        protected override void Up(MigrationBuilder b) => b.Sql(GuardSql("Offers"));
    }

    private sealed class GuardsANewTableWithAFunctionThatDoesMore : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            CreateLedger(b);
            b.Sql("CREATE OR REPLACE FUNCTION \"ledger_append_only\"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN DELETE FROM \"Offers\"; RAISE EXCEPTION 'no'; END; $$;\n"
                  + TriggersSql("Ledger"));
        }
    }

    private sealed class GuardsANewTableWithAFunctionDefinedElsewhere : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            CreateLedger(b);
            b.Sql(TriggersSql("Ledger"));
        }
    }

    private sealed class GuardsANewTableAndDeletesFromIt : Migration
    {
        protected override void Up(MigrationBuilder b)
        {
            CreateLedger(b);
            b.Sql(GuardSql("Ledger") + "\nDELETE FROM \"Ledger\";");
        }
    }
}

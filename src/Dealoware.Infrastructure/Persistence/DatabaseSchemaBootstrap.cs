using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// Separates local Development schema bootstrap (EnsureCreated) from the
/// explicit migrate one-shot (MigrateAsync). The long-lived API process must
/// not run migrations; operators inject migrations credentials into DB_* only
/// for the migrate task, never into the long-lived API task.
/// </summary>
public static class DatabaseSchemaBootstrap
{
    /// <summary>
    /// EnsureCreated is for Development (and local SQLite) only.
    /// Non-Development schema evolution goes through <see cref="ApplyMigrationsAsync"/>.
    /// </summary>
    public static bool ShouldEnsureCreatedOnStartup(string? environmentName)
        => string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Creates the schema via EnsureCreated when running in Development.
    /// No-ops for every other environment so production schema changes use the migrate one-shot.
    /// On PostgreSQL it then adds what the model does not hold (<see cref="ApplyRawSchemaAsync"/>).
    /// T63c (task document 2.5): then the seed of the built-in platform default strategies
    /// (<see cref="PlatformDefaultSeed"/>), as the migrate step runs it, so every Development
    /// database, the test hosts' included, holds them before any console write. Only when the
    /// table is there: EnsureCreated makes nothing on a database that already has tables, so one
    /// made before migration 27 has no such table and starts as it did before.
    /// </summary>
    public static async Task ApplyStartupSchemaAsync(
        DealowareDbContext db,
        string? environmentName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (!ShouldEnsureCreatedOnStartup(environmentName))
        {
            return;
        }

        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await ApplyRawSchemaAsync(db, cancellationToken).ConfigureAwait(false);
        var tables = await DatabaseMigrationBaseline.ListUserTablesAsync(db, cancellationToken).ConfigureAwait(false);
        if (tables.Contains(PlatformDefaultStrategy.TableName, StringComparer.Ordinal))
            await PlatformDefaultSeed.RunAsync(db, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// T11 (spec §12.2, rule 7): on PostgreSQL, the part of the schema that is raw SQL and
    /// not in the model: the word list and indexes 1, 5, 6 and 7, from the one class, the
    /// same statements the migration runs. Each is safe to run twice, so this runs on every
    /// start, whether or not EnsureCreated made the tables. Then, as T11f's migration does, the
    /// word list's statistics target, and T18's stale-rows index of the stored sizes. Nothing on SQLite.
    /// </summary>
    public static async Task ApplyRawSchemaAsync(DealowareDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!db.Database.IsNpgsql())
            return;

        foreach (var sql in ListingSearchRules.PostgresStatements.Concat(ListingSearchRules.PostgresStatisticsStatements).Concat(ListingSearchRules.PostgresSizeStatements))
            await db.Database.ExecuteSqlRawAsync(sql, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies EF Core migrations, including the baseline stamp for EnsureCreated
    /// databases that have no history row. Intended for the migrate one-shot
    /// (<c>dealoware_migrate</c>) only — never the long-lived API
    /// (<c>dealoware_app</c> is SELECT-only on <c>__EFMigrationsHistory</c> and
    /// must not run this).
    /// </summary>
    public static Task ApplyMigrationsAsync(
        DealowareDbContext db,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return DatabaseMigrationBaseline.ApplyAsync(db, cancellationToken);
    }
}

using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>What one run of the seed did: the built-ins it inserted. A count only.</summary>
public sealed record PlatformDefaultSeedResult(int Inserted)
{
    /// <summary>The run's line, as the migrate step prints it. It holds a count and nothing else.</summary>
    public string Line => $"Platform default strategies seeded: Inserted={Inserted}";
}

/// <summary>
/// T63c (E5.9, answer Q7, task document 2.5): the seed of the five built-in platform default
/// strategies (<see cref="PlatformDefaultBuiltIns"/>). Migration 27 stays schema only; the rows are
/// written here. For each type with no row that is not deleted, and whose built-in's fixed ID is
/// absent, the built-in is inserted in use (<see cref="PlatformDefaultStrategy.FromBuiltIn"/>). So
/// a run again inserts nothing; an operator's edit of a built-in stays; and a built-in the operator
/// deleted (not in use, so another row of its type is) is not put back. A unique violation from a
/// seed running at the same time on another engine copy (the fixed ID, or the one-in-use index) is
/// ignored, not a fault. No audit row: no operator acts.
/// <para>
/// Its callers: the migrate step, right after the migrations (a fault fails the step);
/// <see cref="DatabaseSchemaBootstrap.ApplyStartupSchemaAsync"/> once the schema is made, if it holds the table
/// (Development, where the test hosts run); and the head of the engine's fill run, every 5 minutes.
/// It needs only the application login's rights (insert on <c>PlatformDefaultStrategies</c>).
/// </para>
/// </summary>
public static class PlatformDefaultSeed
{
    public static async Task<PlatformDefaultSeedResult> RunAsync(
        DealowareDbContext db,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        var inserted = 0;
        foreach (var builtIn in PlatformDefaultBuiltIns.All)
        {
            var id = builtIn.Id;
            var type = builtIn.NegotiationType;
            if (await db.PlatformDefaultStrategies.AsNoTracking()
                    .AnyAsync(p => p.Id == id || (p.NegotiationType == type && p.DeletedAt == null), cancellationToken)
                    .ConfigureAwait(false))
            {
                continue;
            }

            var row = PlatformDefaultStrategy.FromBuiltIn(builtIn, now);
            db.PlatformDefaultStrategies.Add(row);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                inserted++;
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                // Another engine copy seeded this type a moment before: nothing to do.
            }
            finally
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }

        return new PlatformDefaultSeedResult(inserted);
    }
}

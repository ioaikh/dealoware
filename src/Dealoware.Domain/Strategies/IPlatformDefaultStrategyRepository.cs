namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63d (E5.9, task document 2.3, 2.5, 2.11): the reads of the platform's default strategies
/// that a person's routes and the default finder make: the rows in use, one for each type, and
/// nothing else (the operator's rows not in use and the deleted ones are never read here). Each
/// read is one statement with no lock (2.15). The console's writes are not here.
/// </summary>
public interface IPlatformDefaultStrategyRepository
{
    /// <summary>
    /// The rows in use and not deleted, at most one for each type, in the order of
    /// <see cref="Negotiations.NegotiationTypes.All"/>: one statement, no lock. The default finder
    /// takes the type's and <c>other</c>'s from it (2.3, items 2 and 3).
    /// </summary>
    Task<IReadOnlyList<PlatformDefaultStrategy>> ListInUseAsync(CancellationToken cancellationToken = default);

    /// <summary>The row with this ID while it is in use and not deleted; null otherwise.</summary>
    Task<PlatformDefaultStrategy?> GetInUseAsync(Guid id, CancellationToken cancellationToken = default);
}

namespace Dealoware.Domain.FieldChecks;

/// <summary>T61 (task document 2.5, 2.8, 3.1): the stored chains and term lists.</summary>
public interface IFieldCheckRepository
{
    /// <summary>The stored chains, not tracked; a kind with no row uses its starting setup.</summary>
    Task<IReadOnlyList<FieldCheckChain>> GetChainsAsync(CancellationToken cancellationToken = default);

    /// <summary>The kind, list and term of every entry: one short read in each checked write.</summary>
    Task<IReadOnlyList<(string Kind, string List, string Term)>> GetTermsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one entry for good, inside the caller's transaction. Returns the rows deleted, 1, or
    /// 0 when it is already gone.
    /// </summary>
    Task<int> DeleteTermAsync(Guid id, CancellationToken cancellationToken = default);
}

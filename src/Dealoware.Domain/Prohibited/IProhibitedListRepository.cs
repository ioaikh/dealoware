namespace Dealoware.Domain.Prohibited;

/// <summary>T23 (E1.6, task document 3.7): the stored prohibited list, as the checks read it.</summary>
public interface IProhibitedListRepository
{
    /// <summary>The rows not deleted, categories and terms, not tracked: one read of at most <see cref="ProhibitedListRules.MaxLive"/> rows.</summary>
    Task<IReadOnlyList<ProhibitedEntry>> GetLiveAsync(CancellationToken cancellationToken = default);
}

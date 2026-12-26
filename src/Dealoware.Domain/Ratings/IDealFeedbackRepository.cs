namespace Dealoware.Domain.Ratings;

/// <summary>
/// T49 (E10.2, task document 2.2, 2.5): the feedback given after a deal, one row for a negotiation
/// and a side. Read and add only.
/// </summary>
public interface IDealFeedbackRepository
{
    /// <summary>What one side gave, or null; always by the negotiation and the side, as the table holds both sides' answers. Not tracked.</summary>
    Task<DealFeedback?> GetAsync(Guid negotiationId, string side, CancellationToken cancellationToken = default);

    /// <summary>One side's feedback, written with the transaction's save.</summary>
    Task AddAsync(DealFeedback feedback, CancellationToken cancellationToken = default);
}

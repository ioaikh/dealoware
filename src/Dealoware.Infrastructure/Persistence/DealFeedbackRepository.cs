using Dealoware.Domain.Ratings;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T49 (task document 2.2, 2.5): the feedback after a deal. Read by the negotiation and the side
/// together, never by the negotiation alone: the table holds both sides' answers.
/// </summary>
public sealed class DealFeedbackRepository : IDealFeedbackRepository
{
    private readonly DealowareDbContext _db;

    public DealFeedbackRepository(DealowareDbContext db)
    {
        _db = db;
    }

    public Task<DealFeedback?> GetAsync(Guid negotiationId, string side, CancellationToken cancellationToken = default)
        => _db.DealFeedbacks.AsNoTracking().FirstOrDefaultAsync(f => f.NegotiationId == negotiationId && f.Side == side, cancellationToken);

    public async Task AddAsync(DealFeedback feedback, CancellationToken cancellationToken = default)
        => await _db.DealFeedbacks.AddAsync(feedback, cancellationToken);
}

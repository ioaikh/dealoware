using Dealoware.Domain.Ratings;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T49 (task document 2.2 to 2.4): the ratings. A change is one statement on the subject's row, and
/// the lowering one statement on the rows of the participant's bots; the first rating goes with
/// the transaction's save, where the primary key refuses a second row of one subject.
/// </summary>
public sealed class RatingRepository : IRatingRepository
{
    private readonly DealowareDbContext _db;

    public RatingRepository(DealowareDbContext db)
    {
        _db = db;
    }

    public Task<Rating?> GetAsync(string kind, Guid subjectId, CancellationToken cancellationToken = default)
        => _db.Ratings.AsNoTracking().FirstOrDefaultAsync(r => r.Kind == kind && r.SubjectId == subjectId, cancellationToken);

    public Task<Rating?> GetOfParticipantAsync(string sub, CancellationToken cancellationToken = default)
        => (from r in _db.Ratings.AsNoTracking()
            join p in _db.Participants.AsNoTracking() on r.SubjectId equals p.Id
            where r.Kind == Rating.KindParticipant && p.Sub == sub
            select r).FirstOrDefaultAsync(cancellationToken);

    public async Task AddAsync(Rating rating, CancellationToken cancellationToken = default)
        => await _db.Ratings.AddAsync(rating, cancellationToken);

    public Task<int> ReplaceAsync(string kind, Guid subjectId, int score, string level, string reasonsJson, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        DateTimeOffset? at = now;
        return _db.Ratings
            .Where(r => r.Kind == kind && r.SubjectId == subjectId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Score, score)
                .SetProperty(r => r.Level, level)
                .SetProperty(r => r.ReasonsJson, reasonsJson)
                .SetProperty(r => r.UpdatedAt, at)
                .SetProperty(r => r.Version, r => r.Version + 1u), cancellationToken);
    }

    public Task<int> LowerBotsAsync(Guid participantId, string level, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        DateTimeOffset? at = now;
        var within = RatingLevels.UpTo(level);
        return _db.Ratings
            .Where(r => r.Kind == Rating.KindBot
                        && !within.Contains(r.Level)
                        && _db.Bots.Any(b => b.Id == r.SubjectId && b.ParticipantId == participantId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Level, level)
                .SetProperty(r => r.UpdatedAt, at)
                .SetProperty(r => r.Version, r => r.Version + 1u), cancellationToken);
    }
}

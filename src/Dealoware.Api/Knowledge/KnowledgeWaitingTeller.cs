using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Knowledge;

/// <summary>
/// T47 (E9.4, E7.1, task document 2.10): tells an owner, at most once a UTC day, that what their
/// assistant suggested waits for them: <c>knowledge-waiting</c>, naming no negotiation, no file and
/// no text.
/// </summary>
public sealed class KnowledgeWaitingTeller
{
    private readonly DealowareDbContext _db;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly IEngineEventLog _eventLog;
    private readonly TimeProvider _clock;
    private readonly ILogger<KnowledgeWaitingTeller> _logger;

    public KnowledgeWaitingTeller(
        DealowareDbContext db,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        TimeProvider clock,
        ILogger<KnowledgeWaitingTeller> logger)
    {
        _db = db;
        _unitOfWork = unitOfWork;
        _eventLog = eventLog;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// To be called once <paramref name="stored"/> has committed, never inside its transaction. For
    /// one that waits, the day's key is read with no lock; only when it is absent, a transaction of
    /// its own reads it again and stages the event to the owner the row names; the key's unique
    /// index decides a race. One added at once is told to nobody.
    /// <para>
    /// The suggestion is stored whatever happens here, so nothing this meets reaches the caller: a
    /// lost race is no fault, and any other is logged by its type. It takes no cancellation: the
    /// caller may be gone while the owner still has to be told.
    /// </para>
    /// </summary>
    public async Task TellAsync(KnowledgeSuggestion stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (_db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("The owner is told once the suggestion has committed.");
        if (stored.Status != KnowledgeSuggestion.Waiting)
            return;

        try
        {
            var now = _clock.GetUtcNow();
            var dedupeKey = EngineEvent.KnowledgeWaitingKey(stored.ParticipantId, DateOnly.FromDateTime(now.UtcDateTime));
            if (await ToldAsync(dedupeKey, CancellationToken.None))
                return;

            await _unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await ToldAsync(dedupeKey, ct))
                        return false;
                    var owner = await _db.Participants.AsNoTracking()
                        .Where(p => p.Id == stored.ParticipantId)
                        .Select(p => p.Sub)
                        .SingleAsync(ct);
                    _eventLog.Stage(EngineEvent.Record(
                        EngineEvent.KnowledgeWaiting, now, owner, dedupeKey: dedupeKey, participantId: stored.ParticipantId));
                    return true;
                },
                CancellationToken.None);
        }
        catch (Exception exception) when (DatabaseErrors.IsUniqueViolationOfIndex(exception, EngineEvent.DedupeIndexName, EngineEvent.DedupeSqliteColumns))
        {
            // Another suggestion of the owner told them first: told once a day.
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "The owner could not be told that a suggestion waits ({FaultType}); the suggestion stands.", exception.GetType().Name);
        }
    }

    private Task<bool> ToldAsync(string dedupeKey, CancellationToken cancellationToken)
        => _db.EngineEvents.AsNoTracking().AnyAsync(e => e.DedupeKey == dedupeKey, cancellationToken);
}

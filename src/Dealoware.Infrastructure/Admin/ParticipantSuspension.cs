using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Admin;

/// <summary>
/// T24 (E6.7, A4, task document 3.1): the one way to suspend and to reinstate a participant, used by
/// the console's edit and by its reports queue. It runs inside its caller's transaction, after the
/// caller has claimed the participant row. It sets the columns and moves the version, takes the
/// listing holds of 3.5, stages the event of 3.6, and returns what the audit row holds.
/// <para>
/// The caller owns the transaction, the claim, the audit rows, the commit and, after it,
/// <c>CallerCheck.DropParticipant</c> and <see cref="Committed"/>.
/// </para>
/// </summary>
public sealed class ParticipantSuspension
{
    private readonly DealowareDbContext _db;
    private readonly IEngineEventLog _events;
    private readonly ILogger<ParticipantSuspension> _logger;

    public ParticipantSuspension(DealowareDbContext db, IEngineEventLog events, ILogger<ParticipantSuspension> logger)
    {
        _db = db;
        _events = events;
        _logger = logger;
    }

    /// <summary>
    /// The state and the reason before and after, for the change's own audit row (task document 3.1).
    /// After a reinstatement the reason is the one it was given: the row is the only place that keeps
    /// it.
    /// </summary>
    public sealed record Change(
        Dictionary<FieldClass, object?> Before,
        uint VersionBefore,
        Dictionary<FieldClass, object?> After,
        uint VersionAfter);

    /// <summary>Suspends <paramref name="participant"/>. Null, with nothing changed, when suspended already.</summary>
    public async Task<Change?> SuspendAsync(Participant participant, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(participant);
        RequireTransaction();
        var before = Values(participant.IsActive, participant.SuspensionReason);
        var version = participant.Version;
        if (!participant.Suspend(reason, now))
            return null;
        participant.MarkEdited(now);

        await HoldListingsAsync(participant.Sub, cancellationToken).ConfigureAwait(false);
        _events.Stage(EngineEvent.Record(
            EngineEvent.ParticipantSuspended, now, EngineEvent.ActorOperator,
            participantId: participant.Id, participantSub: participant.Sub));
        return new Change(before, version, Values(false, reason), participant.Version);
    }

    /// <summary>
    /// Lifts the suspension of <paramref name="participant"/>. Null, with nothing changed, when not
    /// suspended. It sends no event (E7.1 lists none) and holds no listing: a start that comes before
    /// the commit is refused as one made just before it.
    /// </summary>
    public Change? Reinstate(Participant participant, string reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(participant);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        RequireTransaction();
        var before = Values(participant.IsActive, participant.SuspensionReason);
        var version = participant.Version;
        if (!participant.Reinstate())
            return null;
        participant.MarkEdited(now);
        return new Change(before, version, Values(true, reason), participant.Version);
    }

    /// <summary>
    /// After the commit: one line with the participant's ID and what was done, never the reason
    /// (task document 3.10).
    /// </summary>
    public void Committed(Participant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        _logger.LogInformation(
            "Participant {ParticipantId} {Outcome} by the operator",
            participant.Id, participant.IsActive ? "reinstated" : "suspended");
    }

    private static Dictionary<FieldClass, object?> Values(bool active, string? reason) => new()
    {
        [FieldClass.ParticipantActive] = active,
        [FieldClass.ParticipantSuspensionReason] = reason
    };

    /// <summary>
    /// Task document 3.5, the race of T12's limit 2: holds the participant's unremoved listings, in ID
    /// order, until the caller's commit. A start holds its listing before it reads the owner, so one
    /// that got there first commits first, and one that comes later waits and then reads the owner as
    /// suspended. SQLite has one writer at a time: nothing to do there.
    /// </summary>
    private async Task HoldListingsAsync(string sub, CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql())
            return;

        // ExecuteSql keeps FOR UPDATE as written (AdminLockoutStore): the rows are locked and not read.
        await _db.Database.ExecuteSqlAsync(
            $"""
             SELECT 1 FROM "Artifacts"
             WHERE "OwnerParticipantId" = {sub} AND "DeletedAt" IS NULL
             ORDER BY "Id"
             FOR UPDATE
             """,
            cancellationToken).ConfigureAwait(false);
    }

    private void RequireTransaction()
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A suspension or a reinstatement runs inside its caller's transaction.");
    }
}

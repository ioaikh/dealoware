using Dealoware.Domain.Participants;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// Repository interface for Negotiation persistence.
/// </summary>
public interface INegotiationRepository
{
    /// <summary>
    /// Gets a negotiation by ID with its offers loaded.
    /// </summary>
    Task<Negotiation?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a negotiation by ID with its offers loaded for a specific party.
    /// Returns null if the participant is not a party to the negotiation.
    /// This supports the "non-party → 404" security requirement.
    /// </summary>
    Task<Negotiation?> GetByIdForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets all negotiations for a participant (as either party).
    /// </summary>
    Task<IReadOnlyList<Negotiation>> GetByParticipantAsync(string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T15 (E3.10): up to <paramref name="take"/> of the party's negotiations, as party A or B,
    /// not soft-deleted; newest first (creation time, then ID, both descending), only
    /// <paramref name="status"/> when given, strictly after <paramref name="after"/> when given.
    /// A read only: it expires nothing (E3.9).
    /// </summary>
    Task<IReadOnlyList<Negotiation>> PageForPartyAsync(
        string participantId,
        NegotiationStatus? status,
        int take,
        PartyListPlace? after,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// T10 (spec §6.3, §11.2, R3 and R4), widened by T13 (spec §8): ends the live negotiations
    /// of a listing, Open and Paused, for the owner's removal, inside its transaction and after
    /// its claim on the listing. Conditional updates in the database: they change only
    /// negotiations still Open or Paused and not deleted, and never write a copy loaded
    /// earlier, so one a party closed or a read expired meanwhile stays as that left it, and an
    /// Agreed one is never touched. One whose end time is at or before <paramref name="now"/>
    /// becomes Expired, as reading it would make it; the others become Closed. Each one changed
    /// takes the next version and <paramref name="now"/> as its time of last change; its
    /// <c>PausedAt</c> is kept and nothing else on it changes. Their open offers, the frozen
    /// ones included, are the caller's to cancel, in the same transaction. Returns how many it
    /// changed.
    /// T17 (task document 2.1): the rows are held first, then read, then moved by ID, one
    /// statement per outcome. Returns the IDs it expired and closed.
    /// </summary>
    Task<NegotiationsMoved> EndLiveNegotiationsOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 3): the accept's write of its negotiation to Agreed, one
    /// conditional statement: its ID, Open, at <paramref name="version"/>, not soft-deleted,
    /// and with no end time or one later than <paramref name="now"/>. Sets the next version and
    /// <paramref name="now"/> as its time of change. Returns the rows changed, 1 or 0.
    /// </summary>
    Task<int> AgreeAsync(Guid id, uint version, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 5.4): pauses every other negotiation on the listing that is Open,
    /// not soft-deleted and not lapsed at <paramref name="now"/>, in one conditional statement:
    /// Paused, <c>PausedAt</c> and the time of change <paramref name="now"/>, the next version.
    /// Their offers are not touched. T17: held first, read, then paused by ID; returns the IDs it
    /// paused.
    /// </summary>
    Task<IReadOnlyList<Guid>> PauseOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.3, step 5.5): expires every other negotiation on the listing that is Open,
    /// not soft-deleted and lapsed at <paramref name="now"/>: Expired, the next version, the time
    /// of change. Returns the IDs it expired, whose open offers the caller cancels. T17: held
    /// first, read, then expired by ID; a row another writer expired first is not reported.
    /// </summary>
    Task<IReadOnlyList<Guid>> ExpireLapsedOthersOnListingAsync(Guid artifactId, Guid agreedId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §7.2, step 3): the complete ends every Paused negotiation on the listing that is
    /// not soft-deleted: lapsed at <paramref name="now"/> → Expired, otherwise → Closed; the next
    /// version, the time of change, <c>PausedAt</c> kept. One that is no longer Paused is left as
    /// it is. Returns the IDs it expired and closed, whose open offers the caller cancels.
    /// </summary>
    Task<NegotiationsMoved> EndPausedOfListingAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §7.3, step 3): the reopen's move of every Paused negotiation on the listing that
    /// is not soft-deleted: lapsed at <paramref name="now"/> → Expired; otherwise paused for
    /// <paramref name="pauseLimitDays"/> or more, or with no <c>PausedAt</c> → Closed, with
    /// <c>PausedAt</c> kept; otherwise → Open, <c>PausedAt</c> cleared, its frozen offers left as
    /// they are. Each with the next version and the time of change. One that is no longer Paused
    /// is left as it is. Returns the IDs it expired, closed and resumed; the caller cancels the
    /// open offers of the ended ones.
    /// </summary>
    Task<NegotiationsMoved> ResumePausedOfListingAsync(Guid artifactId, DateTimeOffset now, int pauseLimitDays, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §6.1): the claim that place, counter and decline make on their negotiation:
    /// it matches while it is Open, not soft-deleted and not lapsed at <paramref name="now"/>,
    /// and changes no value. Matching, it holds the row until the commit, so an accept's write
    /// to Agreed or its pause waits, or the claim waits for them and then matches nothing.
    /// Returns the rows matched, 1 or 0.
    /// </summary>
    Task<int> ClaimOpenAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T22 (task document 2.12, 2.4 "Where it runs", point L): <see cref="ClaimOpenAsync"/>'s
    /// statement without its status and end-time filters: the negotiation's row is held whatever its
    /// status, while it is not soft-deleted, and no value changes (its <c>Version</c> set to
    /// itself). A lapsed or ended negotiation is still held; the guard's end-time rule or the move's
    /// own conditional update decides. Matching, it holds the row until the commit, so it queues with
    /// every move that holds the same row. For the doorway close's hold, the refusal's record, the
    /// daily limit's event and the rejection. Returns the rows matched, 1 or 0.
    /// </summary>
    Task<int> HoldAnyStatusAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E6.1): as <see cref="HoldAnyStatusAsync"/>, where the participant is a party. Returns the
    /// rows matched, 1 or 0.
    /// </summary>
    Task<int> HoldForPartyAsync(Guid id, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T28: status, end time and the contact email of the party's own side, as stored now. The caller
    /// holds the row (<see cref="HoldForPartyAsync"/>).
    /// </summary>
    Task<NegotiationContactState> GetContactStateAsync(Guid id, string participantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// T28 (E4.3): the contact emails of both sides, as stored now, also of a negotiation marked
    /// deleted; null when there is no such row.
    /// </summary>
    Task<NegotiationContacts?> GetContactsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T28: writes the contact email of the party's side, the address and its mark together, and, with
    /// <paramref name="updatedAt"/>, the time of change. <c>Version</c> does not move: the other side is
    /// not told, and what it does with the version it read still succeeds. The caller holds the row.
    /// </summary>
    Task SetContactAsync(Guid id, string participantId, VerifiedContact contact, DateTimeOffset? updatedAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §6.1): a party's close, one conditional statement: its ID, the status
    /// <paramref name="statusRead"/> (Open or Paused), at <paramref name="version"/>, not
    /// soft-deleted and not lapsed at <paramref name="now"/>. Closed, the next version, the time
    /// of change; <c>PausedAt</c> kept. Returns the rows changed, 1 or 0.
    /// </summary>
    Task<int> CloseAsync(Guid id, NegotiationStatus statusRead, uint version, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T13 (spec §4.5, §6.2): a negotiation's stored status, read again after a write that
    /// matched nothing, outside its rolled-back transaction. Null when it is soft-deleted or gone.
    /// </summary>
    Task<NegotiationStatus?> GetStatusAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// T12 (spec §7.1, §7.2): the live negotiation of <paramref name="participantId"/> on the
    /// listing, for the start's live check, inside its transaction. Live: on the listing, not
    /// removed (<c>DeletedAt</c> null), Open or Paused (T13 spec §14), with no end time or one later than
    /// <paramref name="now"/>, and the participant party A or party B, whichever side started
    /// it. <c>StartsAt</c> plays no part. One query; when several are live, the one created
    /// first (by <c>CreatedAt</c>, then by ID). Null when none is live.
    /// </summary>
    Task<Guid?> FindLiveNegotiationAsync(Guid artifactId, string participantId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// T18 (NEG-9, task document §2.5): how many negotiations the participant started (as party
    /// A) with a <c>CreatedAt</c> later than <paramref name="since"/>, removed ones included. One
    /// index read (<c>IX_Negotiations_PartyAParticipantId_CreatedAt</c>).
    /// </summary>
    Task<int> CountStartsSinceAsync(string participantId, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>
    /// T18 (NEG-9): the <c>CreatedAt</c> of the participant's start that has <paramref name="skip"/>
    /// older ones among those later than <paramref name="since"/> (oldest first, then by ID), or
    /// null when there are not that many.
    /// </summary>
    Task<DateTimeOffset?> StartTimeSinceAsync(string participantId, DateTimeOffset since, int skip, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new negotiation.
    /// </summary>
    Task AddAsync(Negotiation negotiation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing negotiation.
    /// </summary>
    void Update(Negotiation negotiation);

    /// <summary>
    /// Saves all changes to the database.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}

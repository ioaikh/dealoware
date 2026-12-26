using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Moves;

/// <summary>
/// T10 (spec §5.10, §11.3), T17 (E7.1), T24 (A3, task document 3.8): the removal of a listing, the
/// same steps for its owner (<c>DELETE /artifacts/{id}</c>) and for the operator's reports queue. In
/// its caller's transaction: the claim on the listing row; its Open and Paused negotiations ended;
/// their open offers cancelled; the listing removed; its open hold ended (T61, task document 2.6);
/// and the events of each move, in that order, made by whoever removes it. An Agreed negotiation and
/// its deal are left alone.
/// </summary>
public sealed class ListingRemoval
{
    private readonly IArtifactRepository _listings;
    private readonly INegotiationRepository _negotiations;
    private readonly IOfferRepository _offers;
    private readonly IListingHoldRepository _holds;
    private readonly IEngineEventLog _events;

    public ListingRemoval(
        IArtifactRepository listings,
        INegotiationRepository negotiations,
        IOfferRepository offers,
        IListingHoldRepository holds,
        IEngineEventLog events)
    {
        _listings = listings;
        _negotiations = negotiations;
        _offers = offers;
        _holds = holds;
        _events = events;
    }

    /// <summary>What one removal moved: the negotiations it ended, by outcome, and how many offers it cancelled.</summary>
    public sealed record Outcome(NegotiationsMoved Negotiations, int OffersCancelled);

    /// <summary>
    /// The owner's own removal. <paramref name="listing"/> is the caller's own, read (tracked) before
    /// the transaction; null, with nothing kept, when it is removed already. The claim throws when the
    /// listing changed since that read (<see cref="ListingClaims.ForOwnerRemovalAsync"/>).
    /// </summary>
    public Task<Outcome?> ByOwnerAsync(Artifact listing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        return RemoveAsync(listing, listing.OwnerParticipantId, at: null, listing.MarkRemoved, cancellationToken);
    }

    /// <summary>
    /// The operator's removal, from a report, at <paramref name="now"/>, with the reason the listing's
    /// owner reads. The same steps and the same claim; the events, and the offers' history, name the
    /// operator.
    /// </summary>
    public Task<Outcome?> ByOperatorAsync(Artifact listing, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return RemoveAsync(listing, EngineEvent.ActorOperator, now, at => listing.MarkRemovedByOperator(reason, at), cancellationToken);
    }

    private async Task<Outcome?> RemoveAsync(
        Artifact listing,
        string actor,
        DateTimeOffset? at,
        Func<DateTimeOffset, bool> remove,
        CancellationToken cancellationToken)
    {
        // The claim comes first: a start, an offer or a counter that held the listing before it is
        // committed by now, so the statements below see what it made.
        await ListingClaims.ForOwnerRemovalAsync(
            _listings, listing.Id, listing.OwnerParticipantId, listing.Version, cancellationToken);

        var now = at ?? DateTimeOffset.UtcNow;
        // T17 (E7.1): the events in the order of the moves.
        var ended = await _negotiations.EndLiveNegotiationsOfListingAsync(listing.Id, now, cancellationToken);
        _events.StageMoved(ended, now, actor, EngineEvent.ReasonListingRemoved);
        var cancelled = await _offers.CancelOpenOffersOfListingAsync(
            listing.Id, now, actor, EngineEvent.ReasonListingRemoved, cancellationToken);
        if (!remove(now))
            return null;
        // T61 (task document 2.6): a removal, by the owner or from the queue, ends the listing's open hold.
        await _holds.EndAtRemovalAsync(listing.Id, now, cancellationToken);
        _events.StageListing(EngineEvent.ListingRemoved, listing.Id, now, actor);
        return new Outcome(ended, cancelled);
    }
}

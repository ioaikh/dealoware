using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T16 (E3.7): the expiry a party's read or write applies to a negotiation past its end time
/// (<see cref="Negotiation.CheckAndApplyExpiration"/>), with a <c>cancelled</c> history entry by
/// the engine for each open offer it cancels, all in one save.
/// <para>
/// The expiry moves the version (the concurrency token) of the negotiation and of each offer it
/// cancels, as the end-time task's write does, so the save is a conditional write: two readers
/// that loaded the same lapsed negotiation cannot both save it. The second's save matches nothing
/// and rolls back with its entries (the engine's 409, as for any write that lost to another),
/// and the entries are written once. A write by anyone else between the read and the save is
/// answered the same way.
/// </para>
/// <para>
/// A plain read (<c>GET /negotiations/{id}</c>, the inbound connector routes) is never refused
/// for it (<see cref="ApplyOnReadAsync"/>): it reads the negotiation again and answers with what
/// is stored, as both readers did before T16. The party moves keep the engine's 409.
/// </para>
/// <para>
/// T17 (E7.1, task document 2.1): the expiry's events (<c>negotiation-expired</c>, then an
/// <c>offer-cancelled</c> for each offer it cancels, all by the engine) are added in a second save
/// in the same transaction, after the version-checked save has taken the negotiation's row. A save
/// that loses rolls the whole back, events included, so no event is numbered before its row is
/// taken, and the expiry's events are written once.
/// </para>
/// </summary>
public static class ExpiryOnRead
{
    /// <summary>
    /// What <see cref="Negotiation.CheckAndApplyExpiration"/> returns: true when the negotiation
    /// is, or has now become, Expired. When it has now become Expired, the expiry and its entries
    /// are saved before this returns.
    /// </summary>
    public static async Task<bool> ApplyAsync(Negotiation negotiation, DealowareDbContext db, CancellationToken cancellationToken)
    {
        var before = negotiation.Status;
        var open = negotiation.Offers.Where(o => o.Status == OfferStatus.Open).ToList();
        var now = DateTimeOffset.UtcNow;
        var expired = negotiation.CheckAndApplyExpiration(now);
        if (negotiation.Status == before)
            return expired;

        // The next version and the time of change, on every row the expiry moves.
        negotiation.MarkEdited(now);
        var cancelled = open.Where(o => o.Status == OfferStatus.Cancelled).ToList();
        foreach (var offer in cancelled)
        {
            offer.MarkEdited(now);
            db.OfferHistory.Add(OfferHistoryEntry.Of(offer, OfferHistoryEntry.Cancelled, OfferHistoryEntry.EngineActor, now));
        }

        // T17: the change's save first, then its events, in one transaction (the caller's, if any).
        var own = db.Database.CurrentTransaction is null
            ? await LateTransaction.BeginAsync(db, cancellationToken)
            : null;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            if (negotiation.Status == NegotiationStatus.Expired)
            {
                db.EngineEvents.Add(EngineEvent.Record(
                    EngineEvent.NegotiationExpired, now, EngineEvent.ActorEngine, negotiationId: negotiation.Id));
                foreach (var offer in cancelled)
                {
                    db.EngineEvents.Add(EngineEvent.Record(
                        EngineEvent.OfferCancelled, now, EngineEvent.ActorEngine, negotiationId: negotiation.Id,
                        offerId: offer.Id, reason: EngineEvent.ReasonNegotiationEnded,
                        amount: offer.Amount, currency: offer.Currency));
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            if (own is not null)
                await own.CommitAsync(cancellationToken);
        }
        catch
        {
            if (own is not null)
                await own.RollbackAsync();
            throw;
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync();
        }

        return expired;
    }

    /// <summary>
    /// The expiry of a plain read. When its save loses to another write (another reader's expiry,
    /// a party's move, the operator's write, the listing's removal), the read's copy is dropped,
    /// the negotiation read again by <paramref name="readAgain"/> and the expiry applied to that
    /// copy, so the read answers with what is stored. Null when the negotiation is no longer the
    /// caller's to see.
    /// </summary>
    public static async Task<Negotiation?> ApplyOnReadAsync(
        Negotiation negotiation,
        DealowareDbContext db,
        Func<CancellationToken, Task<Negotiation?>> readAgain,
        CancellationToken cancellationToken)
    {
        try
        {
            await ApplyAsync(negotiation, db, cancellationToken);
            return negotiation;
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException || DatabaseErrors.IsTransactionCollision(ex))
        {
            db.ChangeTracker.Clear();
        }

        var again = await readAgain(cancellationToken);
        if (again is not null)
            await ApplyAsync(again, db, cancellationToken);
        return again;
    }
}

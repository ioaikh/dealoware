using System.Globalization;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T17 (E4.4, task document 2.8): the signed deal, built in the accept's transaction after the
/// offer is accepted and the two grants are made, signed with the current key and staged with
/// the <c>deal</c> event. Each party's contact email is the one T14's rule releases to the
/// other, read from the grants in hand (<see cref="ContactRelease.ForGrantAsync"/>), or null.
/// T28: the one of its side of the negotiation, as the accept fixed it.
/// It never holds a callback address, a login email or a display name.
/// </summary>
internal static class SignedDeal
{
    public const int FormatVersion = 1;

    public static async Task StageAsync(
        DealowareDbContext db,
        IEngineEventLog eventLog,
        EventSigner signer,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        bool verifiedEmailRule,
        Accepted accepted,
        IReadOnlyList<AcceptGrant> grants,
        NegotiationContacts? contacts,
        CancellationToken cancellationToken)
    {
        async Task<ContactRelease.Released> ReleasedOfAsync(string grantor)
        {
            var grant = grants.Single(g => g.GrantorSub == grantor);
            var released = await ContactRelease.ForGrantAsync(participants, fieldPolicy, grant, contacts, verifiedEmailRule, cancellationToken);
            return released.Allowed ? released : default;
        }

        // T20 (E4.1, task document 3.5): each party's email with whether it is verified; under the
        // rule (question 2 (a)) both are, since the accept refuses a party with no mark.
        var releasedA = await ReleasedOfAsync(accepted.PartyA);
        var releasedB = await ReleasedOfAsync(accepted.PartyB);

        var listing = await artifacts.GetForDealCopyAsync(accepted.ListingId, cancellationToken);
        var body = JsonSerializer.Serialize(new
        {
            kind = DealRecord.Kind,
            formatVersion = FormatVersion,
            negotiationId = accepted.NegotiationId,
            offerId = accepted.OfferId,
            agreedAt = Time(accepted.At),
            amount = accepted.Amount,
            currency = accepted.Currency,
            terms = accepted.Terms,
            partyA = new
            {
                sub = accepted.PartyA,
                contactEmail = releasedA.ContactEmail,
                contactEmailVerified = releasedA.Verified,
                ownsListing = accepted.Owner == accepted.PartyA
            },
            partyB = new
            {
                sub = accepted.PartyB,
                contactEmail = releasedB.ContactEmail,
                contactEmailVerified = releasedB.Verified,
                ownsListing = accepted.Owner == accepted.PartyB
            },
            listing = listing is null ? null : new
            {
                id = listing.Id,
                intent = listing.Intent,
                kind = listing.Kind.ToString(),
                category = listing.Category,
                locationState = listing.LocationState,
                locationCity = listing.LocationCity,
                locationZip = listing.LocationZip,
                locations = listing.Locations,
                entities = listing.Entities.Select(e => new
                {
                    name = e.Name,
                    description = e.Description,
                    facts = e.Facts,
                    properties = e.Properties.Select(p => new { name = p.Name, type = p.Type, value = p.Value })
                }),
                values = listing.Values.Select(v => new { amount = v.Amount, currency = v.Currency })
            }
        });

        db.DealRecords.Add(DealRecord.Create(
            accepted.NegotiationId, accepted.OfferId, body, signer.Sign(body), signer.KeyId, accepted.At));
        eventLog.Stage(EngineEvent.Record(
            EngineEvent.Deal, accepted.At, accepted.Acceptor, negotiationId: accepted.NegotiationId, offerId: accepted.OfferId));
    }

    /// <summary>A time as every signed body writes it: UTC, milliseconds.</summary>
    public static string Time(DateTimeOffset at)
        => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>What the accept agreed: the offer as accepted, both parties, the owner.</summary>
    public sealed record Accepted(
        Guid NegotiationId,
        Guid OfferId,
        Guid ListingId,
        DateTimeOffset At,
        decimal? Amount,
        string? Currency,
        string? Terms,
        string PartyA,
        string PartyB,
        string Owner,
        string Acceptor);
}

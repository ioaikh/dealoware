using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22 (task document 3.2), T67: a negotiation as the doorway answers it, the same in
/// <c>get_negotiation</c> and in the answer of <c>start_negotiation</c>. No field holds a name, an
/// email or a participant's sub: a party is <c>you</c> or <c>other-party</c>.
/// </summary>
internal static class DoorwayNegotiationFields
{
    /// <summary>At most this many offers, newest first (3.2).</summary>
    public const int OffersShown = 50;

    /// <summary>What the caller's side alone knows of the negotiation; <see cref="Nothing"/> on one that has just started.</summary>
    /// <param name="WaitingAccept">The caller's own accept that waits there.</param>
    /// <param name="OwnerRejected">The other side's offers whose accept the caller's owner refused.</param>
    public sealed record OwnState(
        (Guid Id, Guid OfferId)? WaitingAccept, IReadOnlySet<Guid> OwnerRejected, bool Stopped, bool FinalMoveLeft)
    {
        public static OwnState Nothing { get; } = new(null, new HashSet<Guid>(), false, false);
    }

    public static List<AgentContextField> Of(Negotiation negotiation, string callerSub, OwnState own)
    {
        var fields = new List<AgentContextField>
        {
            Field("negotiationId", FieldClass.OfferNegotiationId, negotiation.Id),
            Field("status", FieldClass.NegotiationStatus, negotiation.Status.ToString()),
            Field("startsAt", FieldClass.EntityCreatedAt, negotiation.StartsAt),
            Field("endsAt", FieldClass.NegotiationEndsAt, negotiation.EndsAt),
            Field("listingId", FieldClass.NegotiationArtifactId, negotiation.ArtifactId),
            Field("yourSide", FieldClass.DoorwayFacts, SideOf(negotiation, callerSub)),
            Field("yourIntent", FieldClass.ArtifactDescription, IntentOf(negotiation, callerSub))
        };

        var offers = negotiation.Offers
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();
        for (var i = 0; i < Math.Min(offers.Count, OffersShown); i++)
        {
            var offer = offers[i];
            var at = $"offers.{i}.";
            fields.Add(Field(at + "offerId", FieldClass.DoorwayFacts, offer.Id));
            fields.Add(Field(at + "from", FieldClass.DoorwayFacts, offer.FromParticipantId == callerSub ? "you" : "other-party"));
            fields.Add(Field(at + "amount", FieldClass.OfferAmount, offer.Amount));
            fields.Add(Field(at + "currency", FieldClass.OfferCurrency, offer.Currency));
            fields.Add(Field(at + "terms", FieldClass.OfferTerms, offer.Terms));
            fields.Add(Field(at + "status", FieldClass.OfferStatus, offer.Status.ToString()));
            fields.Add(Field(at + "createdAt", FieldClass.EntityCreatedAt, offer.CreatedAt));
            if (IsRejectedByOwner(offer, callerSub, own.OwnerRejected))
                fields.Add(Field(at + "ownerRejected", FieldClass.DoorwayFacts, true));
        }

        fields.Add(Field("offersMore", FieldClass.DoorwayFacts, offers.Count > OffersShown));

        // T22f (2.6, 3.2): the caller's own waiting accept there, only while it waits.
        if (own.WaitingAccept is { } waiting)
        {
            fields.Add(Field("waitingAccept.id", FieldClass.DoorwayFacts, waiting.Id));
            fields.Add(Field("waitingAccept.offerId", FieldClass.DoorwayFacts, waiting.OfferId));
        }

        fields.Add(Field("assistantStopped", FieldClass.DoorwayFacts, own.Stopped));
        fields.Add(Field("finalMoveLeft", FieldClass.DoorwayFacts, own.FinalMoveLeft));
        return fields;
    }

    /// <summary>T62's words: the listing's owner (party B) sells, the party who started buys.</summary>
    public static string SideOf(Negotiation negotiation, string callerSub)
        => negotiation.PartyBParticipantId == callerSub ? "seller" : "buyer";

    /// <summary>T67: the caller's side's intent; never the other side's.</summary>
    public static string IntentOf(Negotiation negotiation, string callerSub)
        => negotiation.PartyBParticipantId == callerSub ? negotiation.PartyBIntent : negotiation.PartyAIntent;

    /// <summary>T67: an open offer of the other side which the caller's owner has refused to accept.</summary>
    public static bool IsRejectedByOwner(Offer offer, string callerSub, IReadOnlySet<Guid> ownerRejected)
        => offer.Status == OfferStatus.Open && offer.FromParticipantId != callerSub && ownerRejected.Contains(offer.Id);

    /// <summary>
    /// T63d (task document 2.8, 2.14): the parameters a copy's owner has not set yet, by name, as the
    /// copy's answer names them; none on a copy that is no default copy.
    /// </summary>
    public static IEnumerable<AgentContextField> NotSet(Domain.Strategies.AttachedStrategy copy)
        => Domain.Strategies.StrategyParameters.NotSetNamesOf(copy.NotSetInForce)
            .Select((name, i) => Field($"guardrails.notSet.{i}", FieldClass.StrategyGuardrails, name));

    private static AgentContextField Field(string name, FieldClass fieldClass, object? value)
        => AgentContextField.Create(name, fieldClass, value);
}

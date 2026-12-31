using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;

namespace Dealoware.Application.Negotiations.Mapping;

/// <summary>
/// Maps between Negotiation domain entities and DTOs.
/// Stage B (#42): Includes AcceptOfferResponse with counterparty contact.
/// </summary>
public static class NegotiationMapper
{
    public static NegotiationResponse ToResponse(Negotiation negotiation, bool includeOffers = true)
        => ToResponse<NegotiationResponse>(negotiation, includeOffers);

    /// <summary>
    /// The negotiation in the answer shape <typeparamref name="TResponse"/>: T62 (task document 3.2)
    /// the start's own answer, which may carry <c>defaultsNotSaved</c>.
    /// </summary>
    public static TResponse ToResponse<TResponse>(Negotiation negotiation, bool includeOffers = true)
        where TResponse : NegotiationResponse, new()
    {
        var response = new TResponse
        {
            Id = negotiation.Id,
            ArtifactId = negotiation.ArtifactId,
            PartyAParticipantId = negotiation.PartyAParticipantId,
            PartyBParticipantId = negotiation.PartyBParticipantId,
            PartyAIntent = negotiation.PartyAIntent,
            PartyBIntent = negotiation.PartyBIntent,
            Status = negotiation.Status.ToString(),
            StartsAt = negotiation.StartsAt,
            EndsAt = negotiation.EndsAt,
            CreatedAt = negotiation.CreatedAt,
            IdentitySealed = true
        };

        if (includeOffers && negotiation.Offers.Count > 0)
        {
            response.Offers = negotiation.Offers
                .OrderByDescending(o => o.CreatedAt)
                .Select(ToOfferResponse)
                .ToList();
        }

        return response;
    }

    /// <summary>
    /// T28 (E3.10): the open offer of each side and the accepted one, among a negotiation's offers, as
    /// <paramref name="sub"/> sees them; the newest, should a side ever have two.
    /// </summary>
    public static NegotiationStandingResponse ToStanding(IEnumerable<Offer> offers, string sub)
    {
        static StandingOfferResponse? Of(Offer? offer) => offer is null ? null : new StandingOfferResponse(offer.Amount, offer.Currency);

        var (mine, theirs, agreed) = StandingOffers(offers, sub);
        return new NegotiationStandingResponse(Of(mine), Of(theirs), Of(agreed));
    }

    /// <summary>The caller's open offer, the other side's and the accepted one; null where there is none.</summary>
    public static (Offer? Mine, Offer? Theirs, Offer? Agreed) StandingOffers(IEnumerable<Offer> offers, string sub)
    {
        var newestFirst = offers.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).ToList();
        return (
            newestFirst.FirstOrDefault(o => o.Status == OfferStatus.Open && o.FromParticipantId == sub),
            newestFirst.FirstOrDefault(o => o.Status == OfferStatus.Open && o.FromParticipantId != sub),
            newestFirst.FirstOrDefault(o => o.Status == OfferStatus.Accepted));
    }

    /// <summary>
    /// Puts the other party's contact email on a negotiation read, and on the
    /// accepted offer embedded in it. Other offers in the same read stay sealed.
    /// </summary>
    public static void ReleaseContact(NegotiationResponse response, string? contactEmail, bool verified = false)
    {
        response.IdentitySealed = false;
        response.IncludesContactEmail = true;
        response.CounterpartyContactEmail = contactEmail;
        response.CounterpartyContactEmailVerified = verified;
        if (response.Offers is null)
            return;

        foreach (var offer in response.Offers)
        {
            if (offer.Status == nameof(OfferStatus.Accepted))
                ReleaseContact(offer, contactEmail, verified);
        }
    }

    /// <summary>
    /// Puts the other party's contact email on a read of an accepted offer.
    /// </summary>
    public static void ReleaseContact(OfferResponse response, string? contactEmail, bool verified = false)
    {
        response.IdentitySealed = false;
        response.IncludesContactEmail = true;
        response.CounterpartyContactEmail = contactEmail;
        response.CounterpartyContactEmailVerified = verified;
    }

    public static OfferResponse ToOfferResponse(Offer offer)
    {
        return new OfferResponse
        {
            Id = offer.Id,
            NegotiationId = offer.NegotiationId,
            FromParticipantId = offer.FromParticipantId,
            ToParticipantId = offer.ToParticipantId,
            Status = offer.Status.ToString(),
            Amount = offer.Amount,
            Currency = offer.Currency,
            Terms = offer.Terms,
            CreatedAt = offer.CreatedAt,
            IdentitySealed = true
        };
    }
    
    /// <summary>
    /// Maps an accepted Offer to AcceptOfferResponse with counterparty contact.
    /// Stage B (#42): ShareOutbound(ContactEmail) enabled by Accept grant.
    /// LoginEmail is NEVER included.
    /// </summary>
    /// <param name="offer">The accepted offer</param>
    /// <param name="counterparty">The counterparty participant (offer sender)</param>
    /// <param name="fieldPolicy">Field policy for ACL checks</param>
    /// <param name="hasAcceptGrant">Whether Accept grant is active</param>
    public static AcceptOfferResponse ToAcceptOfferResponse(
        Offer offer,
        Participant counterparty,
        IFieldPolicy fieldPolicy,
        bool hasAcceptGrant)
    {
        var resourceContext = hasAcceptGrant
            ? FieldResourceContext.ForAcceptedNegotiation(counterparty.Sub, offer.ToParticipantId)
            : FieldResourceContext.ForNegotiation(counterparty.Sub, offer.ToParticipantId);
        
        var principal = FieldPrincipal.User(offer.ToParticipantId);
        
        var canShareContactEmail = fieldPolicy.Evaluate(
            principal,
            FieldClass.ContactEmail,
            FieldAction.ShareOutbound,
            resourceContext);
        
        var canReadDisplayName = fieldPolicy.Evaluate(
            principal,
            FieldClass.DisplayName,
            FieldAction.Read,
            resourceContext);

        return new AcceptOfferResponse
        {
            Id = offer.Id,
            NegotiationId = offer.NegotiationId,
            FromParticipantId = offer.FromParticipantId,
            ToParticipantId = offer.ToParticipantId,
            Status = offer.Status.ToString(),
            Amount = offer.Amount,
            Currency = offer.Currency,
            Terms = offer.Terms,
            CreatedAt = offer.CreatedAt,
            IdentitySealed = !canShareContactEmail,
            CounterpartyContactEmail = canShareContactEmail ? counterparty.ContactEmail : null,
            CounterpartyDisplayName = canReadDisplayName ? counterparty.DisplayName : null,
            IncludesContactEmail = canShareContactEmail
        };
    }
}

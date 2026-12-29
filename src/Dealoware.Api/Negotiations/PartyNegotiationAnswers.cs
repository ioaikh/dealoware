using Dealoware.Api.Photos;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Negotiations;

/// <summary>
/// T28 (E3.10): a party's negotiations as its two reads answer them: each with its listing
/// (<see cref="ListingSight"/>: the rule of the read of one listing) and with where its offers stand.
/// A page costs a fixed number of reads, whatever its size.
/// </summary>
public sealed class PartyNegotiationAnswers(IArtifactRepository listings, IOfferRepository offers, ListingPhotoAnswers photos)
{
    /// <summary>One negotiation with its offers, which were read with it.</summary>
    public async Task<PartyNegotiationResponse> OfOneAsync(Negotiation negotiation, string sub, CancellationToken cancellationToken)
        => (await AnswersAsync([negotiation], negotiation.Offers.ToLookup(o => o.NegotiationId), includeOffers: true, sub, cancellationToken))[0];

    /// <summary>A page of the list, in its order, without the offers.</summary>
    public async Task<IReadOnlyList<PartyNegotiationResponse>> OfPageAsync(
        IReadOnlyList<Negotiation> negotiations, string sub, CancellationToken cancellationToken)
        => await AnswersAsync(
            negotiations,
            await offers.GetStandingAsync(negotiations.Select(n => n.Id).ToList(), cancellationToken),
            includeOffers: false, sub, cancellationToken);

    private async Task<IReadOnlyList<PartyNegotiationResponse>> AnswersAsync(
        IReadOnlyList<Negotiation> negotiations, ILookup<Guid, Offer> standing, bool includeOffers, string sub, CancellationToken cancellationToken)
    {
        var sights = await listings.GetSightsAsync(negotiations.Select(n => n.ArtifactId).ToList(), sub, cancellationToken);
        var ownerMayRead = photos.OwnerMayRead(sub);
        var covers = await photos.CoversAsync(
            sights.Where(s => s.Value.MayReadPhotos && (!s.Value.Mine || ownerMayRead)).Select(s => s.Key).ToList(), cancellationToken);
        return negotiations.Select(n =>
        {
            var response = NegotiationMapper.ToResponse<PartyNegotiationResponse>(n, includeOffers);
            var sight = sights.GetValueOrDefault(n.ArtifactId);
            response.Listing = new NegotiationListingResponse(
                sight?.Name,
                covers.TryGetValue(n.ArtifactId, out var cover) ? cover.Cover : null,
                sight?.Mine ?? false);
            response.Standing = NegotiationMapper.ToStanding(standing[n.Id], sub);
            return response;
        }).ToList();
    }
}

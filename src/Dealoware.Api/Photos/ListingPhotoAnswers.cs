using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Photos;

namespace Dealoware.Api.Photos;

/// <summary>
/// T23 (E1.5, task document 3.4): the shown photos of listings as an answer gives them, with addresses
/// the engine signs. The caller has decided who may see the listing.
/// </summary>
public sealed class ListingPhotoAnswers(
    PhotoOptions options,
    IPhotoStore store,
    IListingPhotoRepository photos,
    IFieldPolicy fieldPolicy,
    ILogger<ListingPhotoAnswers> logger)
{
    /// <summary>Whether the field policy lets the owner read a listing's photos.</summary>
    public bool OwnerMayRead(string sub)
        => fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.ListingPhoto, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub));

    /// <summary>One listing's shown photos, in order.</summary>
    /// <exception cref="PhotoStoreException">No address can be signed now.</exception>
    public async Task<IReadOnlyList<ListingPhotoDto>> OfListingAsync(Guid artifactId, CancellationToken cancellationToken)
        => await AnswersAsync(await photos.GetShownAsync([artifactId], cancellationToken), cancellationToken);

    /// <summary>
    /// The owner's listings with their photos. The rest of the answer never depends on the photo store:
    /// when no address can be signed now, <c>photos</c> is null.
    /// </summary>
    public async Task<List<ArtifactResponse>> WithPhotosAsync(List<ArtifactResponse> listings, string sub, CancellationToken cancellationToken)
    {
        if (!options.On || listings.Count == 0 || !OwnerMayRead(sub))
            return listings;
        var shown = (await photos.GetShownAsync(listings.Select(l => l.Id).ToList(), cancellationToken)).ToLookup(p => p.ArtifactId);
        try
        {
            var answers = new List<ArtifactResponse>(listings.Count);
            foreach (var listing in listings)
                answers.Add(listing with { Photos = await AnswersAsync([.. shown[listing.Id]], cancellationToken) });
            return answers;
        }
        catch (PhotoStoreException ex)
        {
            Warn(ex);
            return listings.ConvertAll(l => l with { Photos = null });
        }
    }

    /// <summary>
    /// The search results with their cover and their number of photos, by one query for the page. The
    /// search never depends on the photo store: when no address can be signed now, the covers are null.
    /// </summary>
    public async Task<List<DiscoverableArtifactResponse>> WithCoversAsync(List<DiscoverableArtifactResponse> results, CancellationToken cancellationToken)
    {
        if (!options.On || results.Count == 0)
            return results;
        var shown = (await photos.GetShownAsync(results.Select(r => r.Id).ToList(), cancellationToken)).ToLookup(p => p.ArtifactId);
        var answers = new List<DiscoverableArtifactResponse>(results.Count);
        var sign = true;
        foreach (var result in results)
        {
            string? cover = null;
            if (sign && shown[result.Id].FirstOrDefault() is { } first)
            {
                try
                {
                    cover = (await store.MakeReadAddressAsync(PhotoFiles.Small(first.Id), cancellationToken)).Url;
                }
                catch (PhotoStoreException ex)
                {
                    Warn(ex);
                    sign = false;
                }
            }

            answers.Add(result with { Cover = cover, PhotoCount = shown[result.Id].Count() });
        }

        return answers;
    }

    private async Task<IReadOnlyList<ListingPhotoDto>> AnswersAsync(IReadOnlyList<ListingPhoto> shown, CancellationToken cancellationToken)
    {
        var answers = new List<ListingPhotoDto>(shown.Count);
        foreach (var photo in shown)
        {
            var (width, height) = (photo.Width!.Value, photo.Height!.Value);
            var small = PhotoLimits.Fit(width, height, PhotoLimits.SmallSide);
            var largeAddress = await store.MakeReadAddressAsync(PhotoFiles.Large(photo.Id), cancellationToken);
            var smallAddress = await store.MakeReadAddressAsync(PhotoFiles.Small(photo.Id), cancellationToken);
            answers.Add(new ListingPhotoDto
            {
                PhotoId = photo.Id,
                Cover = answers.Count == 0,
                Large = new PhotoPictureDto { Url = largeAddress.Url, Width = width, Height = height },
                Small = new PhotoPictureDto { Url = smallAddress.Url, Width = small.Width, Height = small.Height },
                ExpiresAt = largeAddress.ExpiresAt < smallAddress.ExpiresAt ? largeAddress.ExpiresAt : smallAddress.ExpiresAt
            });
        }

        return answers;
    }

    private void Warn(PhotoStoreException ex)
        => logger.LogWarning("[Photos] No address could be signed ({Reason}); the answer has no photos", ex.Reason);
}

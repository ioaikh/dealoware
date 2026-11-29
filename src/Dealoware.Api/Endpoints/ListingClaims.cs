using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T10 (spec §11.3): the claim that placing an offer and countering make on
/// the listing row, as the first statement of their transaction.
/// </summary>
internal static class ListingClaims
{
    /// <summary>
    /// Claims the listing while it is not removed and still at the content
    /// version read before the transaction. A claim that matches nothing
    /// (a material edit got in first, or the listing was removed) throws
    /// <see cref="DbUpdateConcurrencyException"/>: the engine's transaction
    /// rolls back with nothing of the write kept, and
    /// <see cref="EngineWriteConflictMiddleware"/> answers 409 with its
    /// message. The caller may retry; the retry records the new version.
    /// </summary>
    public static async Task ForOfferAsync(
        IArtifactRepository listings,
        Guid artifactId,
        uint? contentVersion,
        CancellationToken cancellationToken)
    {
        if (contentVersion is not { } version
            || await listings.ClaimForOfferAsync(artifactId, version, cancellationToken) != 1)
        {
            throw new DbUpdateConcurrencyException("The listing changed during the request.");
        }
    }
}

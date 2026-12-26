using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T10 (spec §11.3): the claims that placing an offer, countering and the
/// owner's removal make on the listing row, as the first statement of their
/// transaction. A claim that matches nothing throws, so that the engine's
/// 409 answers it.
/// </summary>
internal static class ListingClaims
{
    /// <summary>
    /// Claims the listing while it is the owner's, not removed, and at the
    /// version the removal read. A claim that matches nothing (another write
    /// moved the version, or the listing was removed meanwhile) throws
    /// <see cref="DbUpdateConcurrencyException"/>: the removal's transaction
    /// rolls back with nothing ended or cancelled, and
    /// <see cref="EngineWriteConflictMiddleware"/> answers 409. The owner may
    /// retry; a retry on a listing removed meanwhile is 404.
    /// </summary>
    public static async Task ForOwnerRemovalAsync(
        IArtifactRepository listings,
        Guid artifactId,
        string ownerParticipantId,
        uint version,
        CancellationToken cancellationToken)
    {
        if (await listings.ClaimForOwnerRemovalAsync(artifactId, ownerParticipantId, version, cancellationToken) != 1)
            throw new DbUpdateConcurrencyException("The listing changed during the removal.");
    }

    /// <summary>
    /// T13 (spec §7.2, §7.3): claims the listing for the owner's complete or reopen, while it is
    /// the owner's, not removed, Reserved and at the version read. A claim that matches nothing
    /// (another write moved the version, or the listing was removed meanwhile) throws
    /// <see cref="DbUpdateConcurrencyException"/>: the transaction rolls back with nothing
    /// written, and <see cref="EngineWriteConflictMiddleware"/> answers 409.
    /// </summary>
    public static async Task ForOwnerReservedMoveAsync(
        IArtifactRepository listings,
        Guid artifactId,
        string ownerParticipantId,
        uint version,
        CancellationToken cancellationToken)
    {
        if (await listings.ClaimReservedForOwnerAsync(artifactId, ownerParticipantId, version, cancellationToken) != 1)
            throw new DbUpdateConcurrencyException("The listing changed before the move.");
    }

    /// <summary>
    /// T61 (task document 2.6, 2.9): claims the listing for the owner's resume, while it is the
    /// owner's, not removed and at the version read, so that its open hold is read after an
    /// operator's release or before it, never in between. A claim that matches nothing throws
    /// <see cref="DbUpdateConcurrencyException"/>, as the others.
    /// </summary>
    public static async Task ForOwnerResumeAsync(
        IArtifactRepository listings,
        Guid artifactId,
        string ownerParticipantId,
        uint version,
        CancellationToken cancellationToken)
    {
        if (await listings.ClaimForOwnerEditAsync(artifactId, ownerParticipantId, version, cancellationToken) != 1)
            throw new DbUpdateConcurrencyException("The listing changed before the move.");
    }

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

using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;

namespace Dealoware.Api.Photos;

/// <summary>
/// The times of one "uploaded" (task document 3.5): <paramref name="All"/> of it, the wait for the turn
/// included, which stays under the load balancer's 60 seconds; the longest wait for the turn; and the
/// wait, without the turn, before everything is looked at once more when the file is not in the store.
/// </summary>
public sealed record PhotoUploadTimes(TimeSpan All, TimeSpan Turn, TimeSpan LookAgain)
{
    /// <summary>The longest wait for the turn. With the decoder's own limit and the store's calls it has to fit in the 45 seconds.</summary>
    public const int TurnSeconds = 10;

    public static readonly PhotoUploadTimes Default =
        new(All: TimeSpan.FromSeconds(45), Turn: TimeSpan.FromSeconds(TurnSeconds), LookAgain: TimeSpan.FromSeconds(1));
}

/// <summary>What became of an "uploaded".</summary>
public enum PhotoUploadOutcome
{
    /// <summary>The photo is shown, by this call or an earlier one.</summary>
    Shown,

    /// <summary>Another person's or a removed listing, or a photo that is not there, was refused or was deleted.</summary>
    NotFound,

    /// <summary>The listing's status takes no photo.</summary>
    NotEditable,

    /// <summary>The slot is too old.</summary>
    Expired,

    /// <summary>No file is in the store.</summary>
    NotArrived,

    /// <summary>The file was refused, for <see cref="PhotoUploadResult.Reason"/>; the photo is deleted.</summary>
    Refused,

    /// <summary>The turn was not to be had.</summary>
    Busy,

    /// <summary>The store or the decoder did not answer, or the time is over; the slot stays open.</summary>
    Unavailable
}

/// <param name="Reason">One of <see cref="PhotoFileRefusals"/>, or a short code of what did not answer; both are safe to log.</param>
public sealed record PhotoUploadResult(PhotoUploadOutcome Outcome, ListingStatus? Status = null, string? Reason = null);

/// <summary>
/// T23 (E1.5, task document 3.5): all that "uploaded" does, in one go: takes the turn, reads the file,
/// has it written again as two pictures, stores them, deletes the original and records the photo as
/// shown. It runs under its own time and in its own scope, never under the request's, so it goes on when
/// the client hangs up, and the client finds the photo shown when it asks again. No transaction is open
/// while a file is read or written. Whatever a stop in the middle leaves is taken by the next call or by
/// <see cref="PhotoCleanupService"/>. Nothing looks at what the photo shows.
/// </summary>
public sealed class PhotoUploads(
    IServiceScopeFactory scopes,
    IPhotoStore store,
    IPhotoReencoder reencoder,
    PhotoTurns turns,
    PhotoUploadTimes times,
    TimeProvider clock,
    ILogger<PhotoUploads> logger)
{
    /// <summary>The code of a call whose own time was over.</summary>
    public const string TimeOver = "time-over";

    public async Task<PhotoUploadResult> RunAsync(Guid artifactId, Guid photoId, string sub)
    {
        var started = clock.GetTimestamp();
        using var time = new CancellationTokenSource(times.All, clock);
        PhotoUploadResult result;
        try
        {
            result = await WorkAsync(artifactId, photoId, sub, time.Token);
        }
        catch (PhotoStoreException ex)
        {
            result = new PhotoUploadResult(PhotoUploadOutcome.Unavailable, Reason: ex.Reason);
        }
        catch (PhotoReencoderException ex)
        {
            result = new PhotoUploadResult(PhotoUploadOutcome.Unavailable, Reason: ex.Reason);
        }
        catch (Exception) when (time.IsCancellationRequested)
        {
            // Whatever the call that was cut off made of it.
            result = new PhotoUploadResult(PhotoUploadOutcome.Unavailable, Reason: TimeOver);
        }
        catch (Exception ex)
        {
            // Nobody may be left to be told, so it is said here, with its type only.
            logger.LogError("[Photos] {PhotoId}: failed, {FaultType}, {Milliseconds} ms", photoId, ex.GetType().Name, Milliseconds());
            throw;
        }

        // A photo that is not there is no photo of ours, and its ID is whatever was sent.
        if (result.Outcome != PhotoUploadOutcome.NotFound)
        {
            logger.Log(
                result.Outcome == PhotoUploadOutcome.Unavailable ? LogLevel.Warning : LogLevel.Information,
                "[Photos] {PhotoId}: {Outcome}, {Milliseconds} ms",
                photoId, OutcomeText(result), Milliseconds());
        }

        return result;

        long Milliseconds() => (long)clock.GetElapsedTime(started).TotalMilliseconds;
    }

    private static string OutcomeText(PhotoUploadResult result) => result.Outcome switch
    {
        PhotoUploadOutcome.Shown => "shown",
        PhotoUploadOutcome.NotEditable => "listing-status",
        PhotoUploadOutcome.Expired => "expired",
        PhotoUploadOutcome.NotArrived => "not-arrived",
        PhotoUploadOutcome.Refused => result.Reason!,
        PhotoUploadOutcome.Busy => "busy",
        _ => "unavailable (" + result.Reason + ")"
    };

    private async Task<PhotoUploadResult> WorkAsync(Guid artifactId, Guid photoId, string sub, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var photos = scope.ServiceProvider.GetRequiredService<IListingPhotoRepository>();

        var first = await OnceAsync();
        if (first.Outcome != PhotoUploadOutcome.NotArrived)
            return first;
        // The engine's other copy may have deleted the file a moment ago and be recording the same photo.
        // The turn is given back for this wait: nobody waits for a person who sent no file.
        await Task.Delay(times.LookAgain, clock, cancellationToken);
        return await OnceAsync();

        async Task<PhotoUploadResult> OnceAsync()
        {
            if (await LookAsync() is { } known)
                return known;
            // The turn before the file: whoever waits holds nothing in memory.
            using var turn = await turns.TakeAsync(sub, times.Turn, cancellationToken);
            if (turn is null)
                return new PhotoUploadResult(PhotoUploadOutcome.Busy);
            return await LookAsync() ?? await WriteAsync();
        }

        // The file as the photo, while the turn is held.
        async Task<PhotoUploadResult> WriteAsync()
        {
            ReencodedPhoto pictures;
            try
            {
                var original = await store.GetAsync(PhotoFiles.Original(photoId), cancellationToken);
                pictures = await reencoder.ReencodeAsync(original, cancellationToken);
            }
            catch (PhotoStoreException ex) when (ex.Fault == PhotoStoreFault.NotThere)
            {
                return await LookAsync() ?? new PhotoUploadResult(PhotoUploadOutcome.NotArrived);
            }
            catch (PhotoStoreException ex) when (ex.Fault == PhotoStoreFault.TooLarge)
            {
                pictures = ReencodedPhoto.Refuse(PhotoFileRefusals.TooLarge);
            }

            if (pictures.Refused is { } reason)
            {
                var refused = await photos.RefuseAsync(photoId, clock.GetUtcNow(), cancellationToken);
                try
                {
                    await store.DeleteAsync(PhotoFiles.Original(photoId), cancellationToken);
                }
                catch (Exception ex) when (ex is PhotoStoreException || cancellationToken.IsCancellationRequested)
                {
                    // The clean-up deletes it. The refusal is recorded, so it is the answer, also when the
                    // time ends here.
                }

                // Shown by the other copy, from a file sent before this one, or deleted meanwhile.
                return refused
                    ? new PhotoUploadResult(PhotoUploadOutcome.Refused, Reason: reason)
                    : await LookAsync() ?? new PhotoUploadResult(PhotoUploadOutcome.NotFound);
            }

            await Task.WhenAll(
                store.PutAsync(PhotoFiles.Large(photoId), pictures.Large!.Jpeg, cancellationToken),
                store.PutAsync(PhotoFiles.Small(photoId), pictures.Small!.Jpeg, cancellationToken));
            // Before the photo is shown: no shown photo has its original left.
            await store.DeleteAsync(PhotoFiles.Original(photoId), cancellationToken);

            if (await photos.ShowAsync(artifactId, photoId, sub, pictures.Large.Width, pictures.Large.Height, clock.GetUtcNow(), cancellationToken))
                return new PhotoUploadResult(PhotoUploadOutcome.Shown);
            // Shown by the other copy, deleted, or its listing removed, moved or reserved meanwhile. The
            // files of one that is not shown are the clean-up's.
            return await LookAsync() ?? new PhotoUploadResult(PhotoUploadOutcome.Unavailable, Reason: "changed-meanwhile");
        }

        // The answer the rows give now, or null while the photo waits for its file.
        async Task<PhotoUploadResult?> LookAsync()
        {
            if (await photos.GetStatusForOwnerAsync(artifactId, sub, cancellationToken) is not { } status
                || await photos.GetAsync(artifactId, photoId, cancellationToken) is not { DeletedAt: null } photo)
            {
                return new PhotoUploadResult(PhotoUploadOutcome.NotFound);
            }

            if (photo.ShownAt is not null)
                return new PhotoUploadResult(PhotoUploadOutcome.Shown);
            if (!Artifact.EditableStatuses.Contains(status))
                return new PhotoUploadResult(PhotoUploadOutcome.NotEditable, status);
            return photo.IsOpen(clock.GetUtcNow()) ? null : new PhotoUploadResult(PhotoUploadOutcome.Expired);
        }
    }
}

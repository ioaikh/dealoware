using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;

namespace Dealoware.Api.Photos;

/// <summary>
/// T23 (E1.5, task document 3.5): on every copy with photos, every <see cref="Interval"/>, removes the
/// files of the photos nobody can see any more: deleted ones, those of removed listings, in whatever way
/// they were removed, and slots that were never shown. The three names are fixed, so a file that is not
/// there is no failure, and two copies at the same photo do no harm. The first pass is one interval after
/// the start. A pass that could not do all of it says so once, at Warning.
/// </summary>
public sealed class PhotoCleanupService(
    IServiceScopeFactory scopes,
    IPhotoStore store,
    TimeProvider clock,
    ILogger<PhotoCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    /// <summary>The most photos of one pass; the rest wait for the next.</summary>
    public const int MostOfOnePass = 500;

    /// <summary>A pass ends after this many photos in a row the store failed on: it is down.</summary>
    public const int MostFailures = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning("[Photos] The clean-up failed: {FaultType}", ex.GetType().Name);
            }
        }
    }

    /// <summary>One pass: how many photos' files were removed.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var photos = scope.ServiceProvider.GetRequiredService<IListingPhotoRepository>();
        var (removed, failed, inARow) = (0, 0, 0);
        var reason = string.Empty;
        foreach (var photoId in await photos.GetDueForSweepAsync(clock.GetUtcNow(), MostOfOnePass, cancellationToken))
        {
            try
            {
                await store.DeleteAsync(PhotoFiles.Original(photoId), cancellationToken);
                await store.DeleteAsync(PhotoFiles.Large(photoId), cancellationToken);
                await store.DeleteAsync(PhotoFiles.Small(photoId), cancellationToken);
            }
            catch (PhotoStoreException ex)
            {
                reason = ex.Reason;
                failed++;
                if (++inARow == MostFailures)
                    break;
                continue;
            }

            inARow = 0;
            if (await photos.SweepAsync(photoId, clock.GetUtcNow(), cancellationToken))
                removed++;
        }

        if (failed > 0)
            logger.LogWarning("[Photos] The clean-up failed on {Failed} photos ({Reason}) and removed {Removed}", failed, reason, removed);
        return removed;
    }
}

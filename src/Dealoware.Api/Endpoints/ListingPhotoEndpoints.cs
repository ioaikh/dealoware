using Dealoware.Api.Auth;
using Dealoware.Api.Photos;
using Dealoware.Api.Speed;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Photos;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T23 (E1.5, task document 3.1, 3.4): the photos of a listing. Its owner asks for a slot, sends the
/// file straight to the photo store with the form the engine signed, and says so; the engine writes the
/// file again as two pictures and shows the photo. Nothing looks at what a photo shows.
/// <para>
/// The owner's routes work with a session, a pass or a full API key. Another person's listing, a removed
/// one and one that is not there answer the same empty 404, before any 409. The list is also for any
/// other signed-in caller a search would show the listing to. Without a photo store every route here
/// answers 503 and the rest of the engine works. No photo change moves the listing's versions or
/// touches an offer.
/// </para>
/// </summary>
public static class ListingPhotoEndpoints
{
    public const string NotAvailable = "Photos are not available on this engine.";

    public const string ContentTypeRefused = "A photo is image/jpeg, image/png or image/webp.";

    public static readonly string Full = $"This listing already has {ListingPhoto.MaxPerListing} photos.";

    public const string NotArrived = "The photo did not arrive. Send it again.";

    public const string UploadExpired = "This upload has expired. Ask for a new one.";

    /// <summary>The daily limit's error value, beside T18's.</summary>
    public const string DailyLimitError = "photo_limit";

    public const string DailyLimitMessage =
        "You have reached the number of photos you may add in 24 hours. Retry after the number of seconds in the Retry-After header.";

    /// <summary>The error value of an "uploaded" that did not get the turn.</summary>
    public const string BusyError = "photo_busy";

    public const string BusyMessage =
        "Another photo is being prepared. Retry after the number of seconds in the Retry-After header.";

    /// <summary>One photo takes a few seconds.</summary>
    public const int BusyRetryAfterSeconds = 5;

    /// <summary>The window of the daily limit: any 24 hours.</summary>
    public static readonly TimeSpan DailyWindow = TimeSpan.FromHours(24);

    /// <summary>What the owner reads about a refused file, by its reason.</summary>
    public static string RefusalOf(string reason) => reason switch
    {
        PhotoFileRefusals.TooLarge => "This photo has too many pixels. Make it smaller and add it again.",
        PhotoFileRefusals.TookTooLong => "This photo took too long to prepare. Please add it again, or use a smaller picture.",
        _ => "This file could not be read as a photo. Use a JPEG, PNG or WebP picture."
    };

    public static void MapListingPhotoEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/artifacts/{id:guid}/photos")
            .WithTags("Photos");

        group.MapPost("/", AskForSlot)
            .WithName("AskForPhotoSlot")
            .Produces<PhotoSlotResponse>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/{photoId:guid}/uploaded", Uploaded)
            .WithName("PhotoUploaded")
            .Produces<ListingPhotoDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/", ListPhotos)
            .WithName("ListPhotos")
            .Produces<IReadOnlyList<ListingPhotoDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/{photoId:guid}", DeletePhoto)
            .WithName("DeletePhoto")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status503ServiceUnavailable);
    }

    /// <summary>
    /// A slot: sign-in; photos on (503); the type (400); the listing the caller's and not removed (404);
    /// its status (409). Then one transaction that holds the listing's row, so two requests at once count
    /// one after the other: fewer than 10 photos (409) and the daily limit (429). The address is made
    /// before it, so a store that cannot make one costs no slot.
    /// </summary>
    private static async Task<IResult> AskForSlot(
        Guid id,
        HttpContext context,
        [FromBody] CreatePhotoSlotRequest request,
        PhotoOptions options,
        IPhotoStore store,
        IListingPhotoRepository photos,
        IEngineSettingRepository settings,
        SpeedSettings speedSettings,
        IEngineUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();
        if (!options.On)
            return Off();
        if (PhotoHeader.Types.FirstOrDefault(t => string.Equals(t, request.ContentType, StringComparison.OrdinalIgnoreCase)) is not { } type)
            return Results.ValidationProblem(new Dictionary<string, string[]> { { "contentType", [ContentTypeRefused] } });
        if (await RefusalOfListingAsync() is { } early)
            return early;

        var photo = ListingPhoto.Slot(id, sub, clock.GetUtcNow());
        PhotoUpload upload;
        try
        {
            upload = await store.MakeUploadAsync(PhotoFiles.Original(photo.Id), type, cancellationToken);
        }
        catch (PhotoStoreException)
        {
            return SpeedLimited.Unavailable();
        }

        IResult? refusal = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await photos.ClaimListingAsync(id, sub, ct) != 1)
                    return false;
                var now = clock.GetUtcNow();
                if (await photos.CountForListingAsync(id, now, ct) >= ListingPhoto.MaxPerListing)
                {
                    refusal = Results.Conflict(new { error = Full });
                    return false;
                }

                var limit = speedSettings.ValueOf(
                    SpeedLimit.PhotoSlotsPerDayKey, await settings.GetValueAsync(SpeedLimit.PhotoSlotsPerDayKey, ct));
                if (await DailyWaitAsync(photos, sub, limit, now, ct) is { } wait)
                {
                    refusal = SpeedLimited.RateLimited(wait, DailyLimitError, DailyLimitMessage);
                    return false;
                }

                await photos.AddAsync(photo, ct);
                return true;
            },
            cancellationToken);
        if (!stored)
        {
            // The claim found nothing: removed or moved to another status since the read above.
            return refusal
                ?? await RefusalOfListingAsync()
                ?? Results.Conflict(new { error = EngineWriteConflictMiddleware.Message });
        }

        return Results.Json(
            new PhotoSlotResponse
            {
                PhotoId = photo.Id,
                Upload = new PhotoUploadDto { Url = upload.Url, Fields = upload.Fields, ExpiresAt = upload.ExpiresAt }
            },
            statusCode: StatusCodes.Status201Created);

        async Task<IResult?> RefusalOfListingAsync()
            => await photos.GetStatusForOwnerAsync(id, sub, cancellationToken) switch
            {
                null => Results.NotFound(),
                { } status when !Artifact.EditableStatuses.Contains(status) => Results.Conflict(new { error = ArtifactEndpoints.NotEditable(status) }),
                _ => null
            };
    }

    /// <summary>
    /// Null when the person may ask for one more slot; otherwise the whole seconds (at least 1) until
    /// enough of its slots are 24 hours old, as the daily start limit has it. Counted with no hold on
    /// the person: requests at the same moment for two listings can go a few over.
    /// </summary>
    private static async Task<int?> DailyWaitAsync(
        IListingPhotoRepository photos, string sub, int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - DailyWindow;
        var count = await photos.CountSlotsSinceAsync(sub, since, cancellationToken);
        if (count < limit)
            return null;
        var decisive = await photos.SlotTimeSinceAsync(sub, since, count - limit, cancellationToken) ?? now;
        return Math.Max(1, (int)Math.Ceiling((decisive + DailyWindow - now).TotalSeconds));
    }

    /// <summary>"The file is there": <see cref="PhotoUploads"/> does the rest, and goes on when this client hangs up.</summary>
    private static async Task<IResult> Uploaded(
        Guid id,
        Guid photoId,
        HttpContext context,
        PhotoOptions options,
        PhotoUploads uploads,
        ListingPhotoAnswers answers,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();
        if (!options.On)
            return Off();

        PhotoUploadResult result;
        try
        {
            result = await uploads.RunAsync(id, photoId, sub).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Nobody is there to be answered; the work goes on without this request.
            return Results.Empty;
        }

        switch (result.Outcome)
        {
            case PhotoUploadOutcome.Shown:
                try
                {
                    // Its place among the listing's photos says whether it is the cover.
                    return (await answers.OfListingAsync(id, cancellationToken)).FirstOrDefault(p => p.PhotoId == photoId) is { } photo
                        ? Results.Ok(photo)
                        : Results.NotFound();
                }
                catch (PhotoStoreException)
                {
                    return SpeedLimited.Unavailable();
                }

            case PhotoUploadOutcome.NotEditable:
                return Results.Conflict(new { error = ArtifactEndpoints.NotEditable(result.Status!.Value) });
            case PhotoUploadOutcome.Expired:
                return Results.Conflict(new { error = UploadExpired });
            case PhotoUploadOutcome.NotArrived:
                return Results.Conflict(new { error = NotArrived });
            case PhotoUploadOutcome.Refused:
                return Results.BadRequest(new { error = RefusalOf(result.Reason!), reason = result.Reason });
            case PhotoUploadOutcome.Busy:
                return SpeedLimited.RateLimited(BusyRetryAfterSeconds, BusyError, BusyMessage);
            case PhotoUploadOutcome.Unavailable:
                return SpeedLimited.Unavailable();
            default:
                return Results.NotFound();
        }
    }

    /// <summary>The shown photos, for the owner in every status, and for anyone else while a search would show the listing.</summary>
    private static async Task<IResult> ListPhotos(
        Guid id,
        HttpContext context,
        PhotoOptions options,
        IListingPhotoRepository photos,
        ListingPhotoAnswers answers,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();
        if (!options.On)
            return Off();

        var isOwner = answers.OwnerMayRead(sub) && await photos.GetStatusForOwnerAsync(id, sub, cancellationToken) is not null;
        if (!isOwner && !await photos.IsShownInSearchToAsync(id, sub, cancellationToken))
            return Results.NotFound();
        try
        {
            return Results.Ok(await answers.OfListingAsync(id, cancellationToken));
        }
        catch (PhotoStoreException)
        {
            return SpeedLimited.Unavailable();
        }
    }

    /// <summary>The owner's delete, in every status but removed: gone from every answer at once, its files by the clean-up. Again: 204.</summary>
    private static async Task<IResult> DeletePhoto(
        Guid id,
        Guid photoId,
        HttpContext context,
        PhotoOptions options,
        IListingPhotoRepository photos,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();
        if (!options.On)
            return Off();

        if (await photos.DeleteForOwnerAsync(id, photoId, sub, clock.GetUtcNow(), cancellationToken))
            return Results.NoContent();
        return await photos.GetStatusForOwnerAsync(id, sub, cancellationToken) is not null
               && await photos.GetAsync(id, photoId, cancellationToken) is not null
            ? Results.NoContent()
            : Results.NotFound();
    }

    private static IResult Off() => Results.Json(new { error = NotAvailable }, statusCode: StatusCodes.Status503ServiceUnavailable);
}

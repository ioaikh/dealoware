using Dealoware.Api.Auth;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Artifact API endpoints with fail-closed authentication.
/// 
/// Authentication is REQUIRED for all artifact operations:
/// - POST /artifacts - Create artifact (requires valid credential)
/// - GET /artifacts/{id} - Get artifact (requires valid credential + owner-scope)
/// - GET /artifacts - List own artifacts (requires valid credential)
/// - PUT /artifacts/{id} - The owner's edit (requires valid credential + owner-scope; T10 spec §5)
/// - POST /artifacts/{id}/pause, POST /artifacts/{id}/resume - The owner's pause and resume (owner-scope; T10 spec §6.1, §6.2)
/// - POST /artifacts/{id}/complete, POST /artifacts/{id}/reopen - The owner's complete and reopen of a Reserved listing (owner-scope; T13 spec §7)
/// - DELETE /artifacts/{id} - The owner's removal (owner-scope; T10 spec §6.3)
///
/// All endpoints use the Authorization header only (no query string or body tokens).
/// The authenticated principal's sub claim maps to Artifact.OwnerParticipantId.
/// 
/// Authorization formats:
/// - Bearer {jwt_token}  - JWT Bearer token
/// - ApiKey {api_key}    - API key authentication
/// - Bearer {api_key}    - API key as bearer (also supported)
/// 
/// T10 (spec §5.2): the create, the read, the edit, the pause and the resume
/// answer the listing's version in an <c>ETag</c> header,
/// <c>"&lt;version&gt;"</c>, for a later edit's <c>If-Match</c>.
/// 
/// T10 (spec §7): the create is refused with 409 when the owner already holds
/// as many listings as their limit allows. The limit is checked on create only.
/// </summary>
public static class ArtifactEndpoints
{
    /// <summary>T10 (spec §9.4): an edit sent without <c>If-Match</c>, 428.</summary>
    public const string IfMatchRequired = "Send If-Match with the listing's version from your last read.";

    /// <summary>T10 (spec §9.4): an edit whose <c>If-Match</c> is not one version, 400.</summary>
    public const string IfMatchMalformed = "If-Match must be one version, as the ETag gave it.";

    /// <summary>T10 (spec §9.4): the edit of a Reserved or Completed listing, 409. Only ever said to the owner.</summary>
    public static string NotEditable(ListingStatus status) => $"This listing is {status} and cannot be edited.";

    /// <summary>T10 (spec §9.4): a pause of a listing that is not Active, 409. Only ever said to the owner.</summary>
    public static string NotPausable(ListingStatus status) => $"Only an Active listing can be paused. This listing is {status}.";

    /// <summary>T10 (spec §9.4): a resume of a listing that is not Paused, 409. Only ever said to the owner.</summary>
    public static string NotResumable(ListingStatus status) => $"Only a Paused listing can be resumed. This listing is {status}.";

    /// <summary>T13 (spec §12, row 7): a complete of a listing that is not Reserved, 409. Only ever said to the owner.</summary>
    public static string NotCompletable(ListingStatus status) => $"Only a Reserved listing can be completed. This listing is {status}.";

    /// <summary>T13 (spec §12, row 8): a reopen of a listing that is not Reserved, 409. Only ever said to the owner.</summary>
    public static string NotReopenable(ListingStatus status) => $"Only a Reserved listing can be reopened. This listing is {status}.";

    /// <summary>The create's refusal at the limit (spec §9.4). It names the limit in force.</summary>
    internal static string ListingLimitReached(int limit)
        => "You have reached your limit of " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture)
           + " listings. Listings that are not completed or removed count toward it. Remove one to add another.";

    /// <summary>The listing's version as a strong entity tag, for example <c>"3"</c>.</summary>
    internal static string ETagOf(Artifact artifact)
        => "\"" + artifact.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"";

    public static void MapArtifactEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/artifacts");

        group.MapPost("/", CreateArtifact)
            .WithName("CreateArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}", EditArtifact)
            .WithName("EditArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status428PreconditionRequired);

        group.MapPost("/{id:guid}/pause", PauseArtifact)
            .WithName("PauseArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/resume", ResumeArtifact)
            .WithName("ResumeArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/complete", CompleteArtifact)
            .WithName("CompleteArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/reopen", ReopenArtifact)
            .WithName("ReopenArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}", RemoveArtifact)
            .WithName("RemoveArtifact")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}", GetArtifact)
            .WithName("GetArtifact")
            .Produces<ArtifactResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/", ListOwnArtifacts)
            .WithName("ListOwnArtifacts")
            .Produces<List<ArtifactResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> CreateArtifact(
        HttpContext context,
        CreateArtifactRequest request,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IEngineSettingRepository settings,
        IEngineUnitOfWork unitOfWork,
        JwtService jwtService,
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var validation = ArtifactValidator.Validate(request);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", validation.Errors.ToArray() }
                });
        }

        var verdict = await FieldChecks.ListingFieldCheck.Run(fieldCheck, request, cancellationToken);
        if (verdict.Outcome == Dealoware.Domain.FieldChecks.FieldCheck.Deny)
            return Results.BadRequest(new { error = verdict.Reason });
        var prohibited = await PhotoEndpoints.JudgeAsync(db, PhotoEndpoints.ListingText(request), cancellationToken);
        if (prohibited == "block")
            return Results.BadRequest(new { error = "The prohibited list refuses this listing." });

        var artifact = ArtifactMapper.ToDomain(request, sub);
        if (verdict.Outcome == Dealoware.Domain.FieldChecks.FieldCheck.Hold || prohibited == "hold")
            artifact.Hold(DateTimeOffset.UtcNow);

        // T10 (spec §7, §11.3): one transaction whose first statement claims the owner's
        // participant row while it is active and not deleted. The claim holds the row, so a
        // second create by the same owner waits here and then counts this one. Then the count,
        // the limit in force (the owner's override, else the setting), and the listing.
        var signedOut = false;
        var limit = 0;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await participantRepository.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Suspended or deleted since sign-in.
                    signedOut = true;
                    return false;
                }

                limit = EngineSetting.ListingLimitFor(
                    await participantRepository.GetListingLimitOverrideAsync(sub, ct),
                    await settings.GetValueAsync(EngineSetting.ListingLimitKey, ct));
                if (await artifactRepository.CountTowardListingLimitAsync(sub, ct) >= limit)
                    return false;

                await artifactRepository.AddAsync(artifact, ct);
                return true;
            },
            cancellationToken);

        if (!stored)
        {
            // Rolled back, nothing stored.
            return signedOut
                ? Results.Unauthorized()
                : Results.Conflict(new { error = ListingLimitReached(limit) });
        }

        var response = ArtifactMapper.ToResponse(artifact);
        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Created($"/artifacts/{artifact.Id}", response);
    }

    /// <summary>
    /// T10 (spec §5): the owner's edit, a full replace of the listing's
    /// content with the create body. The checks, in this order: sign-in;
    /// <c>If-Match</c> present (428) and well formed (400); the body valid
    /// (400, the create's validator); the listing the caller's and not removed
    /// (404, before any 409, so that no reason tells anyone else the listing's
    /// state); the version the <c>If-Match</c> names (409); a status that
    /// allows an edit (409). The same content writes nothing: 200, the version
    /// as it was.
    /// <para>
    /// Otherwise one transaction (spec §11): its first statement claims the
    /// listing at that version, owner and status; a material change then
    /// cancels the open offers, with conditional updates that move each one's
    /// version (R3, R4); the old content rows are replaced; the save moves the
    /// listing's version, and on a material change its content version. A
    /// claim that matches nothing rolls back with nothing written, and the
    /// listing is read again: 404 when it is gone, otherwise 409.
    /// </para>
    /// </summary>
    private static async Task<IResult> EditArtifact(
        HttpContext context,
        Guid id,
        CreateArtifactRequest request,
        IArtifactRepository artifactRepository,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        switch (ListingIfMatch.Read(context.Request, out var expected))
        {
            case ListingIfMatch.Presented.Missing:
                return Results.Json(new { error = IfMatchRequired }, statusCode: StatusCodes.Status428PreconditionRequired);
            case ListingIfMatch.Presented.Malformed:
                return Results.BadRequest(new { error = IfMatchMalformed });
        }

        var validation = ArtifactValidator.Validate(request);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    { "errors", validation.Errors.ToArray() }
                });
        }

        var verdict = await FieldChecks.ListingFieldCheck.Run(fieldCheck, request, cancellationToken);
        if (!verdict.IsAllowed)
            return Results.BadRequest(new { error = verdict.Reason });
        var prohibited = await PhotoEndpoints.JudgeAsync(db, PhotoEndpoints.ListingText(request), cancellationToken);
        if (prohibited == "block")
            return Results.BadRequest(new { error = "The prohibited list refuses this listing." });

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (artifact is null)
        {
            return Results.NotFound();
        }

        if (artifact.Version != expected)
        {
            return Stale();
        }

        if (!artifact.CanBeEdited)
        {
            return Results.Conflict(new { error = NotEditable(artifact.Status) });
        }

        // The same path from request to content as the create (spec §5.11).
        var content = ArtifactMapper.ToContent(request);
        var change = artifact.CompareContent(content);
        if (change != ListingChange.None)
        {
            var stored = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await artifactRepository.ClaimForOwnerEditAsync(id, sub, expected, ct) != 1)
                        return false;

                    // The edit's time, taken once the claim holds the row: the claim may have
                    // waited on another write, and the time stamped should be close to the commit.
                    var now = DateTimeOffset.UtcNow;

                    // R6: the listing first, then the offers. The cancel runs after the claim,
                    // so it sees every offer whose write held the listing before.
                    if (change == ListingChange.Material)
                        await offerRepository.CancelOpenOffersOfListingAsync(id, now, ct);

                    await artifactRepository.ReplaceContentAsync(artifact, content, now, ct);
                    if (prohibited == "hold")
                        artifact.Hold(now);
                    return true;
                },
                cancellationToken);

            if (!stored)
            {
                // Rolled back, nothing written. Read again: gone (or no longer the caller's)
                // is 404; a status that no longer allows an edit is named; anything else
                // moved the version.
                var again = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
                if (again is null)
                    return Results.NotFound();
                return again.Version == expected && !again.CanBeEdited
                    ? Results.Conflict(new { error = NotEditable(again.Status) })
                    : Stale();
            }
        }

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(ArtifactMapper.ToResponse(artifact));
    }

    /// <summary>An edit prepared against another version: the engine's own 409 for a lost race.</summary>
    private static IResult Stale() => Results.Conflict(new { error = EngineWriteConflictMiddleware.Message });

    /// <summary>T10 (spec §6.1): the owner's pause, only from Active (<see cref="MoveStatusAsync"/>).</summary>
    private static Task<IResult> PauseArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
        => MoveStatusAsync(
            context, id, (listing, now) => listing.Pause(now), NotPausable,
            artifactRepository, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>T10 (spec §6.2): the owner's resume, only from Paused, back to Active (<see cref="MoveStatusAsync"/>).</summary>
    private static Task<IResult> ResumeArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
        => MoveStatusAsync(
            context, id, (listing, now) => listing.Resume(now), NotResumable,
            artifactRepository, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T10 (spec §6.1, §6.2, §11.3): the pause and the resume. The checks, in
    /// this order: sign-in; the listing the caller's and not removed (404,
    /// before any 409, so that no reason tells anyone else the listing's
    /// status); a status the move is made from (409 with the reason, nothing
    /// written). Then one transaction whose one statement is the listing's
    /// save: the concurrency check of the listing row changes it only while
    /// its version is the one read here, and holds it until the commit, so a
    /// start that comes after waits and then sees the pause. A save that finds
    /// the version moved throws <c>DbUpdateConcurrencyException</c>, and
    /// <see cref="EngineWriteConflictMiddleware"/> answers 409 with nothing
    /// written. No offer, no negotiation and not the content version is
    /// touched (spec §6.6). 200, with the listing and its new version in
    /// <c>ETag</c>.
    /// </summary>
    private static async Task<IResult> MoveStatusAsync(
        HttpContext context,
        Guid id,
        Func<Artifact, DateTimeOffset, bool> move,
        Func<ListingStatus, string> refusal,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (artifact is null)
        {
            return Results.NotFound();
        }

        // Only from the status the spec gives, through the move table (spec §4.2); a move
        // refused changes nothing, and its reason names the status, to the owner only.
        if (!move(artifact, DateTimeOffset.UtcNow))
        {
            return Results.Conflict(new { error = refusal(artifact.Status) });
        }

        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await artifactRepository.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(ArtifactMapper.ToResponse(artifact));
    }

    /// <summary>
    /// T13 (spec §7.2): the owner's complete of a Reserved listing (<see cref="ReservedMoveAsync"/>).
    /// After the claim: each Paused negotiation on the listing ended, lapsed ones Expired and the
    /// others Closed, <c>PausedAt</c> kept, and their open offers cancelled; then the listing
    /// Completed. The reservation is kept and the Agreed negotiation is not touched.
    /// </summary>
    private static Task<IResult> CompleteArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
        => ReservedMoveAsync(
            context, id, NotCompletable,
            async (artifact, now, ct) =>
            {
                var ended = await negotiationRepository.EndPausedOfListingAsync(artifact.Id, now, ct);
                await offerRepository.CancelOpenOffersOfNegotiationsAsync(ended, null, now, ct);
                var completed = artifact.Complete(now);
                if (completed)
                    negotiationRepository.StageEvent("listing-completed", now, "owner", artifactId: artifact.Id);
                return completed;
            },
            artifactRepository, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T13 (spec §7.3): the owner's reopen of a Reserved listing (<see cref="ReservedMoveAsync"/>).
    /// After the claim: the holding reservation released; the pause limit read once; each Paused
    /// negotiation on the listing lapsed → Expired, paused past the limit or with no time →
    /// Closed, their open offers cancelled, otherwise → Open with its frozen offers as they are;
    /// then the listing Active (decision 92). The Agreed negotiation is not touched (decision 93).
    /// </summary>
    private static Task<IResult> ReopenArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IListingReservationRepository reservationRepository,
        IEngineSettingRepository settings,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
        => ReservedMoveAsync(
            context, id, NotReopenable,
            async (artifact, now, ct) =>
            {
                await reservationRepository.ReleaseHoldingAsync(artifact.Id, now, ct);
                var limitDays = EngineSetting.PauseLimitDaysFrom(
                    await settings.GetValueAsync(EngineSetting.PauseLimitKey, ct));
                var ended = await negotiationRepository.ResumePausedOfListingAsync(artifact.Id, now, limitDays, ct);
                await offerRepository.CancelOpenOffersOfNegotiationsAsync(ended, null, now, ct);
                var reopened = artifact.Reopen(now);
                if (reopened)
                    negotiationRepository.StageEvent("listing-reopened", now, "owner", artifactId: artifact.Id);
                return reopened;
            },
            artifactRepository, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T13 (spec §7.1): the complete and the reopen. The checks, in this order: sign-in (401);
    /// the listing the caller's and not removed (404, before any 409, so no reason tells anyone
    /// else the listing's status); Reserved (409 rows 7 and 8, with the status, nothing written).
    /// Then one transaction, in the order of R6: its first statement claims the listing row at
    /// the version read and while Reserved (<see cref="ListingClaims.ForOwnerReservedMoveAsync"/>;
    /// no match → the engine's 409, nothing written), then <paramref name="move"/>, then the
    /// listing's save. Only the claim failing gives the engine's 409: a negotiation ended
    /// meanwhile is skipped. 200, with the listing and its new version in <c>ETag</c>.
    /// </summary>
    private static async Task<IResult> ReservedMoveAsync(
        HttpContext context,
        Guid id,
        Func<ListingStatus, string> refusal,
        Func<Artifact, DateTimeOffset, CancellationToken, Task<bool>> move,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (artifact is null)
        {
            return Results.NotFound();
        }

        if (artifact.Status != ListingStatus.Reserved)
        {
            return Results.Conflict(new { error = refusal(artifact.Status) });
        }

        var version = artifact.Version;
        var moved = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await ListingClaims.ForOwnerReservedMoveAsync(artifactRepository, id, sub, version, ct);
                return await move(artifact, DateTimeOffset.UtcNow, ct);
            },
            cancellationToken);

        if (!moved)
        {
            // Not reached: the claim matched a Reserved row at the version read.
            return Stale();
        }

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(ArtifactMapper.ToResponse(artifact));
    }

    /// <summary>
    /// T10 (spec §6.3, §11): the owner's removal, from any status. Sign-in;
    /// the listing the caller's and not removed (404 otherwise: to anyone
    /// else, and for a second removal). Then one transaction, in the order of
    /// R6 (the listing, then negotiations, then offers): its first statement
    /// claims the listing at the version read here; the listing's live
    /// negotiations, Open and Paused, are ended, one past its end time Expired
    /// and the others Closed, and an Agreed one is left as it is (T13 spec §8);
    /// the open offers in the listing's negotiations, the frozen ones of a
    /// Paused negotiation included, are cancelled,
    /// with the same conditional update as a material edit's; the listing is
    /// soft-deleted (<see cref="Artifact.MarkRemoved"/>).
    /// Each negotiation and offer it changes takes the next version (R3, R4),
    /// so a party action that read one before fails its save with 409, and
    /// an accept that committed first is skipped and stands. A claim that
    /// matches nothing rolls back with nothing written, and the engine
    /// answers 409 (<see cref="ListingClaims.ForOwnerRemovalAsync"/>).
    /// 204, no body.
    /// </summary>
    private static async Task<IResult> RemoveArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        if (artifact is null)
        {
            return Results.NotFound();
        }

        var version = artifact.Version;
        var removed = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                // The claim comes first: a start, an offer or a counter that held the listing
                // before it is committed by now, so the statements below see what it made.
                await ListingClaims.ForOwnerRemovalAsync(artifactRepository, id, sub, version, ct);

                var now = DateTimeOffset.UtcNow;
                await negotiationRepository.EndLiveNegotiationsOfListingAsync(id, now, ct);
                await offerRepository.CancelOpenOffersOfListingAsync(id, now, ct);
                var removed = artifact.MarkRemoved(now);
                if (removed)
                    negotiationRepository.StageEvent("listing-removed", now, "owner", artifactId: id);
                return removed;
            },
            cancellationToken);

        return removed ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> GetArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        
        if (artifact is null)
        {
            return Results.NotFound();
        }

        var response = ArtifactMapper.ToResponse(artifact);
        response.PublicKnowledge = await KnowledgeEndpoints.PublicBodyAsync(
            db, Dealoware.Domain.Knowledge.KnowledgeFile.Listing, artifact.Id.ToString(), cancellationToken);
        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(response);
    }

    private static async Task<IResult> ListOwnArtifacts(
        HttpContext context,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);
        
        if (string.IsNullOrWhiteSpace(sub))
        {
            return Results.Unauthorized();
        }

        var artifacts = await artifactRepository.GetByOwnerAsync(sub, cancellationToken);
        var response = ArtifactMapper.ToResponseList(artifacts);
        return Results.Ok(response);
    }
}

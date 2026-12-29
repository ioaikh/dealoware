using Dealoware.Api.Auth;
using Dealoware.Api.Moves;
using Dealoware.Api.Photos;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Application.FieldChecks;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Prohibited;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.FieldChecks;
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
/// - GET /artifacts/summaries - List own artifacts in short, in pages (requires valid credential; T28)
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
///
/// T61 (task document 2.5, 2.6): a create and an edit pass the field check before their
/// transaction: a text refused is a 400, and a text the check is in doubt about stores the listing
/// and puts it on hold for the operator. Every answer to the owner names an open hold in <c>hold</c>.
///
/// T23 (E1.6, task document 3.7): just before the field check the same texts pass the prohibited
/// list: a word that blocks is a 400, and one that holds goes with the write into the same hold.
/// </summary>
public static class ArtifactEndpoints
{
    /// <summary>T10 (spec §9.4): an edit sent without <c>If-Match</c>, 428.</summary>
    public const string IfMatchRequired = "Send If-Match with the listing's version from your last read.";

    /// <summary>T10 (spec §9.4): an edit whose <c>If-Match</c> is not one version, 400.</summary>
    public const string IfMatchMalformed = "If-Match must be one version, as the ETag gave it.";

    /// <summary>T28 (E2.1): a page of the short list when the call names no limit.</summary>
    public const int SummariesDefaultLimit = 25;

    /// <summary>T24 (ADM-2, task document 3.8): the owner's 404 of a listing the operator removed, beside the reason.</summary>
    public const string RemovedByOperator = "This listing was removed by the operator.";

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

        group.MapGet("/summaries", ListOwnSummaries)
            .WithName("ListOwnArtifactSummaries")
            .Produces<PartyListResponse<ListingSummaryResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> CreateArtifact(
        HttpContext context,
        CreateArtifactRequest request,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IEngineSettingRepository settings,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        ProhibitedListCheck prohibitedList,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        JwtService jwtService,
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
            return Invalid(validation.Errors);

        // The limit in force: the owner's override, else the setting (T10 spec §7).
        async Task<int> LimitAsync(CancellationToken ct) => EngineSetting.ListingLimitFor(
            await participantRepository.GetListingLimitOverrideAsync(sub, ct),
            await settings.GetValueAsync(EngineSetting.ListingLimitKey, ct));

        // T23 (task document 3.7): the prohibited list, before the field check and its outside calls.
        var texts = ListingFieldTexts.Of(request);
        var listed = await prohibitedList.CheckAsync(texts, cancellationToken);
        if (listed.IsRefused)
        {
            prohibitedList.Log(NewListing, listed);
            return Invalid(listed.Messages);
        }

        // T61 (task document 2.5): the field check, before the transaction.
        var check = await fieldCheck.CheckAsync(
            new FieldCheckRequest(texts)
            {
                ParticipantId = sub,
                RefusedAnyway = async ct =>
                    await artifactRepository.CountTowardListingLimitAsync(sub, ct) >= await LimitAsync(ct)
            },
            cancellationToken);
        if (check.IsRefused)
        {
            await proposals.KeepAsync(check);
            return Invalid(check.Messages);
        }

        var artifact = ArtifactMapper.ToDomain(request, sub);

        // T10 (spec §7, §11.3): one transaction whose first statement claims the owner's
        // participant row while it is active and not deleted. The claim holds the row, so a
        // second create by the same owner waits here and then counts this one. Then the count,
        // the limit in force (the owner's override, else the setting), and the listing.
        var signedOut = false;
        var changedMeanwhile = false;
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

                limit = await LimitAsync(ct);
                if (await artifactRepository.CountTowardListingLimitAsync(sub, ct) >= limit)
                    return false;

                // T61 (2.4): not checked in full, since the owner was at the limit a moment ago.
                if (check.NotAsked)
                {
                    changedMeanwhile = true;
                    return false;
                }

                await artifactRepository.AddAsync(artifact, ct);
                // T61 (2.6), T23 (3.7): a doubt stores the listing Held, in the same transaction.
                await holds.TextCheckedAsync(artifact, DoubtsOf(listed, check), eventLog, DateTimeOffset.UtcNow, ct);
                return true;
            },
            cancellationToken);
        // T61 (2.7): a word the AI model proposed waits for the operator, whatever became of the write.
        await proposals.KeepAsync(check);

        if (!stored)
        {
            // Rolled back, nothing stored.
            return signedOut
                ? Results.Unauthorized()
                : Results.Conflict(new { error = changedMeanwhile ? EngineWriteConflictMiddleware.Message : ListingLimitReached(limit) });
        }

        prohibitedList.Log(ListingName(artifact.Id), listed);
        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Created(
            $"/artifacts/{artifact.Id}",
            await OwnerAnswerAsync(artifact, sub, holds, fieldPolicy, photos, cancellationToken));
    }

    /// <summary>The create's and the edit's 400: the validator's lines, or the field check's (T61, task document 3.2).</summary>
    private static IResult Invalid(IEnumerable<string> errors)
        => Results.ValidationProblem(new Dictionary<string, string[]> { { "errors", errors.ToArray() } });

    /// <summary>T23 (task document 3.2, 3.7): the doubts of both checks of a listing's texts, which go into its one hold: the listed words, then the field check's.</summary>
    private static ListingHoldFindings DoubtsOf(ProhibitedCheckResult listed, FieldCheckResult check)
        => listed.Doubts.With(check.Doubt is { } doubt ? new ListingDoubt(ListingHold.SourceFieldCheck, doubt.Kind, doubt.Reason) : null);

    /// <summary>What the prohibited list's log line calls a create that stores nothing.</summary>
    private const string NewListing = "New listing";

    /// <summary>What the prohibited list's log line calls a stored listing.</summary>
    internal static string ListingName(Guid id) => $"Listing {id:D}";

    /// <summary>
    /// T61 (task document 2.6, 2.8): the listing's answer to its owner, with its open hold as the
    /// field policy allows. The hold is read in every status, as the accept reads it: the release
    /// before T61 knows no holds and can leave an open one on an Active or a Completed listing.
    /// </summary>
    private static async Task<ArtifactResponse> OwnerAnswerAsync(
        Artifact artifact,
        string sub,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        CancellationToken cancellationToken)
        => (await OwnerAnswersAsync([artifact], sub, holds, fieldPolicy, photos, cancellationToken))[0];

    private static async Task<List<ArtifactResponse>> OwnerAnswersAsync(
        IReadOnlyList<Artifact> artifacts,
        string sub,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        CancellationToken cancellationToken)
    {
        var mayRead = fieldPolicy.Evaluate(
            FieldPrincipal.User(sub), FieldClass.ListingHold, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub));
        var openHolds = await holds.GetOpenOfAsync(
            mayRead ? artifacts.Select(a => a.Id).ToList() : [],
            cancellationToken);
        return await photos.WithPhotosAsync(ArtifactMapper.ToResponseList(artifacts, openHolds), sub, cancellationToken);
    }

    /// <summary>
    /// T10 (spec §5): the owner's edit, a full replace of the listing's
    /// content with the create body. The checks, in this order: sign-in;
    /// <c>If-Match</c> present (428) and well formed (400); the body valid
    /// (400, the create's validator); the listing the caller's and not removed
    /// (404, before any 409, so that no reason tells anyone else the listing's
    /// state); the version the <c>If-Match</c> names (409); a status that
    /// allows an edit (409). The same content writes nothing: 200, the version
    /// as it was. T61 (task document 2.5): other content passes the field check,
    /// every text of it, before the transaction: refused is a 400, and a doubt puts
    /// the listing on hold with the edit (an Active one becomes Held, a Paused one
    /// stays Paused until its owner's resume). T23 (task document 3.7, 3.8): the prohibited
    /// list just before it, in the same way; an open hold's doubts about the text are replaced by
    /// those of the new text, also when there are none, and only the operator ends the hold.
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
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        ProhibitedListCheck prohibitedList,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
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
            return Invalid(validation.Errors);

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
            var texts = ListingFieldTexts.Of(request);
            var listed = await prohibitedList.CheckEditAsync(id, content, texts, cancellationToken);
            if (listed.IsRefused)
            {
                prohibitedList.Log(ListingName(id), listed);
                return Invalid(listed.Messages);
            }

            var check = await fieldCheck.CheckAsync(
                new FieldCheckRequest(texts) { ParticipantId = sub },
                cancellationToken);
            if (check.IsRefused)
            {
                await proposals.KeepAsync(check);
                return Invalid(check.Messages);
            }

            var stored = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    if (await artifactRepository.ClaimForOwnerEditAsync(id, sub, expected, ct) != 1)
                        return false;

                    // The edit's time, taken once the claim holds the row: the claim may have
                    // waited on another write, and the time stamped should be close to the commit.
                    var now = DateTimeOffset.UtcNow;

                    // R6: the listing first, then the offers. The cancel runs after the claim,
                    // so it sees every offer whose write held the listing before. T16 (E3.7): a
                    // cancelled entry by the owner for each offer cancelled.
                    if (change == ListingChange.Material)
                        await offerRepository.CancelOpenOffersOfListingAsync(id, now, sub, EngineEvent.ReasonListingChanged, ct);

                    await artifactRepository.ReplaceContentAsync(artifact, content, now, ct);
                    await holds.TextCheckedAsync(artifact, DoubtsOf(listed, check), eventLog, now, ct);
                    return true;
                },
                cancellationToken);
            await proposals.KeepAsync(check);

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

            prohibitedList.Log(ListingName(id), listed);
        }

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(await OwnerAnswerAsync(artifact, sub, holds, fieldPolicy, photos, cancellationToken));
    }

    /// <summary>An edit prepared against another version: the engine's own 409 for a lost race.</summary>
    private static IResult Stale() => Results.Conflict(new { error = EngineWriteConflictMiddleware.Message });

    /// <summary>T10 (spec §6.1): the owner's pause, only from Active (<see cref="MoveStatusAsync"/>).</summary>
    private static Task<IResult> PauseArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
        => MoveStatusAsync(
            context, id, (listing, now) => listing.Pause(now), NotPausable, (_, _, _, _) => Task.CompletedTask,
            artifactRepository, holds, fieldPolicy, photos, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T10 (spec §6.2): the owner's resume, only from Paused, back to Active (<see cref="MoveStatusAsync"/>).
    /// T61 (task document 2.6): its transaction claims the listing first and then reads its open
    /// hold; with one, the listing becomes Held at once, and the answer says so. T23 (task document
    /// 3.9): the event went when the hold opened, and goes here only for a hold opened before T23.
    /// </summary>
    private static Task<IResult> ResumeArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
        => MoveStatusAsync(
            context, id, (listing, now) => listing.Resume(now), NotResumable,
            async (listing, versionRead, now, ct) =>
            {
                await ListingClaims.ForOwnerResumeAsync(artifactRepository, id, listing.OwnerParticipantId, versionRead, ct);
                await holds.HoldIfOpenAsync(listing, eventLog, now, ct);
            },
            artifactRepository, holds, fieldPolicy, photos, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T10 (spec §6.1, §6.2, §11.3): the pause and the resume. The checks, in
    /// this order: sign-in; the listing the caller's and not removed (404,
    /// before any 409, so that no reason tells anyone else the listing's
    /// status); a status the move is made from (409 with the reason, nothing
    /// written). Then one transaction: <paramref name="beforeSave"/> (nothing for
    /// a pause; the claim and the open hold for a resume, T61) and the listing's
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
        Func<Artifact, uint, DateTimeOffset, CancellationToken, Task> beforeSave,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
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

        var versionRead = artifact.Version;
        var now = DateTimeOffset.UtcNow;

        // Only from the status the spec gives, through the move table (spec §4.2); a move
        // refused changes nothing, and its reason names the status, to the owner only.
        if (!move(artifact, now))
        {
            return Results.Conflict(new { error = refusal(artifact.Status) });
        }

        await unitOfWork.ExecuteAsync(
            async ct =>
            {
                await beforeSave(artifact, versionRead, now, ct);
                await artifactRepository.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(await OwnerAnswerAsync(artifact, sub, holds, fieldPolicy, photos, cancellationToken));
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
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
        => ReservedMoveAsync(
            context, id, NotCompletable,
            async (artifact, now, ct) =>
            {
                // T17 (E7.1): the events in the order of the moves; the owner moved them, the
                // end time the lapsed ones.
                var owner = artifact.OwnerParticipantId;
                var ended = await negotiationRepository.EndPausedOfListingAsync(artifact.Id, now, ct);
                eventLog.StageMoved(ended, now, owner, EngineEvent.ReasonListingCompleted);
                await offerRepository.CancelOpenOffersOfNegotiationsAsync(
                    ended.Ended, null, now, owner, EngineEvent.ReasonNegotiationEnded, doorwayBotId: null, ct);
                if (!artifact.Complete(now))
                    return false;
                eventLog.StageListing(EngineEvent.ListingCompleted, artifact.Id, now, owner);
                return true;
            },
            artifactRepository, holds, fieldPolicy, photos, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

    /// <summary>
    /// T13 (spec §7.3): the owner's reopen of a Reserved listing (<see cref="ReservedMoveAsync"/>).
    /// After the claim: the holding reservation released; the pause limit read once; each Paused
    /// negotiation on the listing lapsed → Expired, paused past the limit or with no time →
    /// Closed, their open offers cancelled, otherwise → Open with its frozen offers as they are;
    /// then the listing Active (decision 92). The Agreed negotiation is not touched (decision 93).
    /// T61 (task document 2.6): with an open hold the listing becomes Held at once. None is expected,
    /// since a listing on hold takes no accept.
    /// </summary>
    private static Task<IResult> ReopenArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IListingReservationRepository reservationRepository,
        IEngineSettingRepository settings,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
        => ReservedMoveAsync(
            context, id, NotReopenable,
            async (artifact, now, ct) =>
            {
                var owner = artifact.OwnerParticipantId;
                await reservationRepository.ReleaseHoldingAsync(artifact.Id, now, ct);
                var limitDays = EngineSetting.PauseLimitDaysFrom(
                    await settings.GetValueAsync(EngineSetting.PauseLimitKey, ct));
                var moved = await negotiationRepository.ResumePausedOfListingAsync(artifact.Id, now, limitDays, ct);
                // T17 (E7.1): those paused past the limit close with the pause-limit reason, by the
                // engine (the limit closed them, as the pause-limit task does); the resumed by the owner.
                eventLog.StageMoved(moved, now, owner, EngineEvent.ReasonPauseLimit, closedActor: EngineEvent.ActorEngine);
                await offerRepository.CancelOpenOffersOfNegotiationsAsync(
                    moved.Ended, null, now, owner, EngineEvent.ReasonNegotiationEnded, doorwayBotId: null, ct);
                if (!artifact.Reopen(now))
                    return false;
                eventLog.StageListing(EngineEvent.ListingReopened, artifact.Id, now, owner);
                await holds.HoldIfOpenAsync(artifact, eventLog, now, ct);
                return true;
            },
            artifactRepository, holds, fieldPolicy, photos, participantRepository, apiKeyRepository, jwtService, unitOfWork, cancellationToken);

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
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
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
        return Results.Ok(await OwnerAnswerAsync(artifact, sub, holds, fieldPolicy, photos, cancellationToken));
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
    /// soft-deleted (<see cref="Artifact.MarkRemoved"/>) and its open hold ended (T61).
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
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        ListingRemoval removal,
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

        // T24 (task document 3.8): the steps are the shared removal's, which the operator's queue
        // calls too.
        var removed = await unitOfWork.ExecuteAsync(
            async ct => await removal.ByOwnerAsync(artifact, ct) is not null,
            cancellationToken);

        return removed ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> GetArtifact(
        HttpContext context,
        Guid id,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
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

        var artifact = await artifactRepository.GetByIdForOwnerAsync(id, sub, cancellationToken);
        
        if (artifact is null)
        {
            // T24 (ADM-2, task document 3.8): the owner of a listing the operator removed from a
            // report reads why. Everyone else, and every other listing, gets the empty 404.
            if (await artifactRepository.GetRemovalReasonAsync(id, sub, cancellationToken) is { } reason
                && fieldPolicy.Evaluate(
                    FieldPrincipal.User(sub), FieldClass.ListingRemovalReason, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub)))
            {
                return Results.NotFound(new { error = RemovedByOperator, reason });
            }

            return Results.NotFound();
        }

        context.Response.Headers.ETag = ETagOf(artifact);
        return Results.Ok(await OwnerAnswerAsync(artifact, sub, holds, fieldPolicy, photos, cancellationToken));
    }

    private static async Task<IResult> ListOwnArtifacts(
        HttpContext context,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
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
        return Results.Ok(await OwnerAnswersAsync(artifacts, sub, holds, fieldPolicy, photos, cancellationToken));
    }

    /// <summary>
    /// T28 (E2.1): the caller's own listings in short, in pages, newest first, without the removed
    /// ones, as <see cref="ListOwnArtifacts"/> leaves them out. Whether one is on hold and its photos
    /// are asked of the field policy, as there.
    /// </summary>
    private static async Task<IResult> ListOwnSummaries(
        HttpContext context,
        IArtifactRepository artifactRepository,
        IListingHoldRepository holds,
        IFieldPolicy fieldPolicy,
        ListingPhotoAnswers photos,
        CancellationToken cancellationToken)
    {
        if ((await AuthHelper.GetCallerAsync(context, cancellationToken))?.Sub is not { Length: > 0 } sub)
            return Results.Unauthorized();
        if (!PartyList.TryRead(context.Request, out var limit, out _, out var after, out var error, SummariesDefaultLimit))
            return Results.BadRequest(new { error });

        var rows = await artifactRepository.PageSummariesOfOwnerAsync(sub, limit + 1, after, cancellationToken);
        var page = PartyList.Page(rows, limit, l => new PartyListPlace(l.CreatedAt, l.Id), l => l);
        var ids = page.Items.ConvertAll(l => l.Id);
        var openHolds = await holds.GetOpenOfAsync(
            fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.ListingHold, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub)) ? ids : [],
            cancellationToken);
        var covers = await photos.CoversAsync(photos.OwnerMayRead(sub) ? ids : [], cancellationToken);
        return Results.Ok(new PartyListResponse<ListingSummaryResponse>
        {
            Items = page.Items.ConvertAll(l =>
            {
                var (cover, photoCount) = covers.GetValueOrDefault(l.Id);
                return new ListingSummaryResponse
                {
                    Id = l.Id,
                    Name = l.Name,
                    Status = l.Status.ToString(),
                    OnHold = l.Status == ListingStatus.Held || openHolds.ContainsKey(l.Id),
                    Intent = l.Intent,
                    Values = [.. l.Prices.Select(p => new DiscoverableValueDto { Amount = p.Amount, Currency = p.Currency })],
                    Cover = cover,
                    PhotoCount = photoCount,
                    CreatedAt = l.CreatedAt
                };
            }),
            NextCursor = page.NextCursor
        });
    }
}

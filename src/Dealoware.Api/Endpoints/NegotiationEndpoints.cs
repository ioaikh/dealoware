using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Moves;
using Dealoware.Api.Negotiations;
using Dealoware.Application.FieldChecks;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Auth;
using Dealoware.Infrastructure.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// Negotiation API endpoints with fail-closed authentication.
/// 
/// All endpoints require valid Authorization header (Bearer JWT or ApiKey).
/// Party-only access: non-party requests return 404 (no information leak).
/// 
/// D7-D10 Implementation:
/// - D7: 1:1 Negotiation creation, from a listing (T12)
/// - D8: Place offers (via /negotiations/{id}/offers)
/// - D9: Close negotiation (cancels all open offers)
/// - D10: Expiration check on mutating operations
/// 
/// T10 (spec §6.4): a negotiation starts only on an Active listing.
/// T12 (spec §3): a negotiation starts from a listing. The caller sends the listing and
/// their own intent; the caller is party A, and the listing's owner, read from the claimed
/// listing row, is party B with the listing's intent. The request that names the other
/// participant or the other intent is retired and refused (decision 79). The checks run in
/// the order of the spec's table §3.5: sign-in; the retired fields; the body; the listing
/// there; then, in one transaction, the claim, the read of the owner and intent, the owner
/// active, the own listing, the intents, and the caller's live negotiation on the listing.
/// T10 (spec §5.8, §11.3): placing an offer claims the listing at the content
/// version the offer records; 409 when the listing changed during the request.
/// T62 (task document 2.2): in the start's transaction, after the negotiation is added, the
/// seller's live copy on the listing is copied onto it for the seller's side (the start copy),
/// and the negotiation is marked; its answer does not change.
/// T62b (task document 2.4, 2.14, 3.3, 3.4): the start may name one of the caller's own originals
/// (<c>strategyId</c>), with the assignment's <c>strategyParameters</c> and <c>saveAsMyDefaults</c>.
/// The body's faults first; then the policy's Write on StrategyAttachment (404
/// <c>Strategy not found.</c>) before the listing check; in the transaction, the original held
/// after the daily start limit and before the listing's claim (404 <c>Strategy not found.</c>),
/// and the parameters found there (400); a date given checked again against the negotiation's
/// start time once it is known (400, T62d); the caller's copy made after the negotiation, in the same
/// transaction, and the save to the profile last. The 201 carries <c>defaultsNotSaved</c> only
/// when a save asked for was skipped.
/// T63f (E5.8, task document 2.2, 2.3, 2.7, 3.3): after T62's copies, each side left without one
/// (the seller with no live listing copy, the buyer who named no strategy) gets its default copy,
/// and each side its goal row (the buyer's from the optional <c>goal</c>, else its profile goal);
/// the negotiation holds the new marker. None of it changes the start's answer or its refusals;
/// <c>goal</c>'s fault is one of the body's.
/// T28 (E3.10): the list and the read of one negotiation also name its listing and where its offers
/// stand (<see cref="PartyNegotiationAnswers"/>).
/// </summary>
public static class NegotiationEndpoints
{
    /// <summary>
    /// T10 (spec §9.4): the start's refusal on a listing that is not Active.
    /// The caller is often not the owner, so it does not name the status.
    /// </summary>
    public const string ListingNotTakingNegotiations = "This listing is not taking new negotiations.";

    /// <summary>T12 (spec §3.5, row 2): a retired field of the start's body (decision 79).</summary>
    public const string RetiredField =
        "This field is retired. A negotiation starts from a listing: send artifactId and callerIntent, and startsAt and endsAt if you want them. The listing's owner is the other party, with the listing's intent.";

    /// <summary>T12 (spec §3.5): the key under which rows 3, 4, 5 and 11 are reported.</summary>
    public const string CallerIntentField = "callerIntent";

    /// <summary>T12 (spec §4.1, §4.2): the longest caller's intent, after trimming.</summary>
    public const int CallerIntentMaxLength = 50;

    /// <summary>T12 (spec §3.5, row 3).</summary>
    public const string CallerIntentRequired = "callerIntent is required: your own intent, such as buy.";

    /// <summary>T12 (spec §3.5, row 4).</summary>
    public const string CallerIntentNullCharacter = "callerIntent must not contain the null character (U+0000).";

    /// <summary>T12 (spec §3.5, row 5).</summary>
    public const string CallerIntentTooLong = "callerIntent must be at most 50 characters.";

    /// <summary>Row 6, kept (<c>Negotiation.Create</c>'s words, with no full stop).</summary>
    public const string EndsNotAfterStarts = "EndsAt must be after StartsAt";

    /// <summary>Row 7, kept.</summary>
    public const string ArtifactNotFound = "Artifact not found";

    /// <summary>T12 (spec §3.5, row 9).</summary>
    public const string OwnListing = "You cannot start a negotiation on your own listing.";

    /// <summary>T12 (spec §3.5, row 12), with the live negotiation's ID beside it.</summary>
    public const string LiveNegotiationExists = "You already have an open negotiation on this listing.";

    /// <summary>T20 (E3.1, task document 3.4): under the verified-email rule, a caller with no mark.</summary>
    public const string VerifiedEmailNeededToStart = "A verified contact email is needed to start a negotiation.";

    /// <summary>T62 (task document 3.3): the key of <c>strategyId</c>'s faults.</summary>
    public const string StrategyIdField = "strategyId";

    /// <summary>T62 (task document 3.3): the key of the start's parameter faults, of form and not found.</summary>
    public const string StrategyParametersField = "strategyParameters";

    /// <summary>T62 (task document 3.3): <c>strategyParameters</c> or <c>saveAsMyDefaults</c> sent without <c>strategyId</c>.</summary>
    public const string StrategyMembersNeedId = "strategyParameters and saveAsMyDefaults need strategyId.";

    /// <summary>T63f (task document 3.3): the key of <c>goal</c>'s fault.</summary>
    public const string GoalField = "goal";

    public static void MapNegotiationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/negotiations");

        group.MapGet("/", ListNegotiations)
            .WithName("ListNegotiations")
            .Produces<PartyListResponse<PartyNegotiationResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/", CreateNegotiation)
            .WithName("CreateNegotiation")
            .Produces<StartNegotiationResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict)
            .Produces(StatusCodes.Status429TooManyRequests);

        group.MapGet("/{id:guid}", GetNegotiation)
            .WithName("GetNegotiation")
            .Produces<PartyNegotiationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/history", GetNegotiationHistory)
            .WithName("GetNegotiationHistory")
            .Produces<List<OfferHistoryEntryResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/offers", PlaceOffer)
            .WithName("PlaceOffer")
            .Produces<OfferResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/close", CloseNegotiation)
            .WithName("CloseNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListNegotiations(
        HttpContext context,
        INegotiationRepository negotiationRepository,
        PartyNegotiationAnswers answers,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // T15 (E3.10): one page, newest first. A read only: the end-time task expires
        // negotiations past their end time (E3.9), not this list.
        if (!PartyList.TryRead(context.Request, out var limit, out var statusText, out var after, out var error))
            return Results.BadRequest(new { error });

        NegotiationStatus? status = null;
        if (statusText is not null)
        {
            // A comma list (or a repeated status=, which arrives joined by a comma) would parse
            // as the bitwise OR of two values and name a third status: refused.
            if (statusText.Contains(',') || !Enum.TryParse<NegotiationStatus>(statusText, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return Results.BadRequest(new { error = "status is not a negotiation status." });
            status = parsed;
        }

        var rows = await negotiationRepository.PageForPartyAsync(sub, status, limit + 1, after, cancellationToken);
        // T28 (E3.10): each with its listing and where its offers stand.
        var page = PartyList.Page(rows, limit, n => new PartyListPlace(n.CreatedAt, n.Id), n => n);
        return Results.Ok(new PartyListResponse<PartyNegotiationResponse>
        {
            Items = [.. await answers.OfPageAsync(page.Items, sub, cancellationToken)],
            NextCursor = page.NextCursor
        });
    }

    private static async Task<IResult> CreateNegotiation(
        HttpContext context,
        CreateNegotiationRequest request,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IParticipantBlockRepository blocks,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        IEngineEventLog eventLog,
        IStrategyCopyRepository strategyCopies,
        IStrategyDefaultsRepository strategyDefaults,
        DefaultStrategyCopies defaultCopies,
        IFieldPolicy fieldPolicy,
        Dealoware.Infrastructure.Speed.SpeedSettings speedSettings,
        Dealoware.Api.Platform.PlatformSettings platform,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals,
        CancellationToken cancellationToken)
    {
        // Row 1: sign-in.
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // T16 (E3.4): the key, then a stored answer, before every other check. The start names no
        // record yet; the stored answer's negotiation is checked to be still the caller's.
        if (DealIdempotency.Begin(context, sub, request, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, () => StartAsync(
            request, sub, key, negotiationRepository, artifactRepository, participantRepository, blocks, unitOfWork, eventLog, strategyCopies,
            strategyDefaults, defaultCopies, fieldPolicy, speedSettings, platform.VerifiedEmailRuleApplies, fieldCheck, proposals,
            cancellationToken), cancellationToken);
    }

    private static async Task<IResult> StartAsync(
        CreateNegotiationRequest request,
        string sub,
        DealKey? key,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IParticipantBlockRepository blocks,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        IStrategyCopyRepository strategyCopies,
        IStrategyDefaultsRepository strategyDefaults,
        DefaultStrategyCopies defaultCopies,
        IFieldPolicy fieldPolicy,
        Dealoware.Infrastructure.Speed.SpeedSettings speedSettings,
        bool verifiedEmailRule,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals,
        CancellationToken cancellationToken)
    {
        if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
            return replay;

        // Row 2: the retired fields, before anything else is read (decision 79).
        var retired = RetiredFieldErrors(request);
        if (retired.Count > 0)
            return Results.ValidationProblem(retired);

        // Rows 3 to 6: the body, every failing check in one answer. No database statement.
        // T62 (task document 3.3): with them, strategyId's fault and the parameters' faults of form.
        var requestedAt = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var (bodyErrors, given) = BodyErrors(request, requestedAt);
        if (bodyErrors.Count > 0)
            return Results.ValidationProblem(bodyErrors);

        // T62 (task document 2.4, 3.4): with strategyId, the policy's Write on StrategyAttachment
        // for the caller's principal, after the body and before the listing check; with
        // saveAsMyDefaults true, also Write and Read on StrategyDefaults, as an attach asks them
        // (with Read denied the profile would be taken as empty). Denied: 404, nothing stored. On
        // the API routes the caller is always User, so it is always allowed.
        Guid? strategyId = request.StrategyId is null ? null : Guid.Parse(request.StrategyId);
        var save = strategyId is not null && request.SaveAsMyDefaults == true;
        var readsProfile = false;
        if (strategyId is not null)
        {
            var principal = FieldPrincipal.User(sub);
            var self = FieldResourceContext.ForSelfProfile(sub);
            readsProfile = fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Read, self);
            if (!fieldPolicy.Evaluate(principal, FieldClass.StrategyAttachment, FieldAction.Write, self)
                || (save && (!fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Write, self) || !readsProfile)))
                return Results.NotFound(new { error = StrategyCopyEndpoints.StrategyNotFound });
        }

        // Row 7: only whether the listing is there; its status is the claim's below.
        if (!await artifactRepository.ExistsAsync(request.ArtifactId, cancellationToken))
            return Results.NotFound(new { error = ArtifactNotFound });

        var startsPerDay = (await speedSettings.CurrentAsync(cancellationToken)).StartsPerDay;

        // T61 (E3.1, task document 2.5): the caller's intent passes the chain of intents, before the
        // transaction. A refusal and a doubt are both 400, nothing
        // stored: a negotiation is never held.
        var check = await fieldCheck.CheckAsync(
            new FieldCheckRequest([new CheckedText(FieldKinds.Intent, CallerIntentField, request.CallerIntent!)])
            {
                ParticipantId = sub,
                RefusedAnyway = async ct =>
                    !await artifactRepository.TakesStartOfAsync(request.ArtifactId, sub, ct)
                    || await StartLimitWaitAsync(negotiationRepository, sub, startsPerDay, DateTimeOffset.UtcNow, ct) is not null
            },
            cancellationToken);
        if (check.IsRefused || check.Doubt is not null)
        {
            await proposals.KeepAsync(check);
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                { CallerIntentField, check.IsRefused ? check.Messages : [FieldCheckCopy.NotAccepted(CallerIntentField)] }
            });
        }

        // Rows 8 to 12 (spec §8.1): one transaction whose first statement claims the listing
        // while it is Active and not removed. The claim holds the row to the commit, and every
        // writer of the owner or the intent claims it first, so what is read after it cannot
        // change before the commit. A refusal rolls back; nothing is stored.
        Negotiation? negotiation = null;
        StartNegotiationResponse? response = null;
        IResult? refusal = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                // T16 (E3.4): a key's claim comes first, so a twin of this request waits on it.
                await DealIdempotency.ClaimAsync(key, ct);

                // T18 (NEG-9, task document §2.5): the caller's participant row is held (the hold
                // a new listing takes), then its starts of the last 24 hours are counted, so two
                // starts by one caller count one after the other. Then the listing's claim: the
                // order of a listing create (participant, then listing).
                if (await participantRepository.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Deactivated or removed since its credential was checked.
                    refusal = Results.Unauthorized();
                    return false;
                }

                // T20 (E3.1, task document 2.7): under the verified-email rule, right after the
                // hold and before the daily start limit, a caller with no verified mark is refused.
                // A mark is never removed, so what is read here holds to the commit.
                if (verifiedEmailRule && !await participantRepository.HasVerifiedContactEmailAsync(sub, ct))
                {
                    refusal = Results.Json(new { error = VerifiedEmailNeededToStart }, statusCode: StatusCodes.Status403Forbidden);
                    return false;
                }

                if (await StartLimitWaitAsync(negotiationRepository, sub, startsPerDay, DateTimeOffset.UtcNow, ct) is { } wait)
                {
                    refusal = Speed.SpeedLimited.StartLimited(wait);
                    return false;
                }

                // T62 (task document 2.4, 2.8, 2.14): the named original's row held where it is the
                // caller's and not deleted, and read after the hold, before the listing's claim
                // (T21's lock order: participant, strategy, listing); the caller's profile defaults
                // read with it (no lock); then each parameter found, before the listing's claim, so
                // a parameter not found is 400 before the listing's own refusals. Each refusal rolls
                // back: no negotiation, copy, event or receipt.
                Strategy? original = null;
                ResolvedParameters? parameters = null;
                ParameterDefaults? profile = null;
                var profileVersion = 0u;
                if (strategyId is { } chosen)
                {
                    original = await strategyCopies.HoldOriginalAsync(chosen, sub, ct);
                    if (original is null)
                    {
                        refusal = Results.NotFound(new { error = StrategyCopyEndpoints.StrategyNotFound });
                        return false;
                    }

                    var profileRow = readsProfile ? await strategyDefaults.GetAsync(sub, ct) : null;
                    profile = profileRow?.Defaults;
                    profileVersion = profileRow?.Version ?? 0u;

                    // Found as for a listing, so a duration stays a duration until the negotiation's
                    // start time is known (task document 2.14, "The end time on the copy").
                    var (found, missing) = StrategyParameters.Resolve(given!, original.Defaults, profile ?? ParameterDefaults.None, StrategyTargetKind.Listing, requestedAt);
                    if (found is null)
                    {
                        refusal = Results.ValidationProblem(new Dictionary<string, string[]>
                        {
                            { StrategyParametersField, missing.ToArray() }
                        });
                        return false;
                    }

                    parameters = found;
                }

                if (await artifactRepository.ClaimForNewNegotiationAsync(request.ArtifactId, ct) != 1)
                    return false;

                var listing = await artifactRepository.GetOwnerAndIntentAsync(request.ArtifactId, ct);
                if (listing is null)
                {
                    // Not reached: the claim matched a row that is not removed, and holds it.
                    refusal = Results.Conflict(new { error = ListingNotTakingNegotiations });
                    return false;
                }

                (negotiation, refusal) = await CheckStartAsync(
                    request, sub, listing, participantRepository, blocks, negotiationRepository, verifiedEmailRule, ct);
                if (refusal is not null)
                    return false;

                var startedAt = StrategyRules.ToStoredInstant(negotiation!.CreatedAt);

                // T62 (task document 2.14, "Where the 400 falls"): a date given for the end time was
                // checked against the time of the request, before the holds; the copy is attached at
                // the negotiation's start time, known only now. A start that waited on a hold past
                // that date is refused as the body's check refuses it, so no copy starts ended;
                // the refusal rolls back, nothing stored.
                if (given?.LatestEndAt is { } date && date <= startedAt)
                {
                    refusal = Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        { StrategyParametersField, [StrategyRules.LatestEndAtNotAfterNow] }
                    });
                    return false;
                }

                // T61 (task document 2.4): the intent was not checked in full, since the start would
                // have been refused a moment ago; it would not be now, so the caller asks again.
                if (check.NotAsked)
                {
                    refusal = Results.Conflict(new { error = EngineWriteConflictMiddleware.Message });
                    return false;
                }

                // T28 (E4.1): under the verified-email rule each side starts with its participant's
                // contact email, "the address used last", read as stored now: the caller's row is held,
                // and the copy of it the sign-in loaded may be older. The answer and its receipt never
                // hold either.
                if (verifiedEmailRule)
                {
                    foreach (var party in new[] { sub, listing.OwnerParticipantId })
                    {
                        if (await participantRepository.GetVerifiedContactAsync(party, ct) is { } contact)
                            negotiation!.SetContact(party, contact);
                    }
                }

                await negotiationRepository.AddAsync(negotiation!, ct);

                // T62 (task document 2.2, 2.8): the seller's live copy on the listing, if there is
                // one, is copied onto the new negotiation for the seller's side, as stored, by the
                // engine (the policy is not asked: the caller is the buyer). Read with no lock of its
                // own: every writer of that copy takes the listing row first, which the claim above
                // holds, so it is one committed state. Made after every check, so the start's
                // answer and refusals never depend on it (4.3).
                var listingCopy = await strategyCopies.GetLiveCopyAsync(listing.OwnerParticipantId, StrategyTargetKind.Listing, request.ArtifactId, ct);
                if (listingCopy is not null)
                    await strategyCopies.AddAsync(AttachedStrategy.CopyAtStart(listingCopy, negotiation.Id, 0u, startedAt, startedAt), ct);

                // T62 (task document 2.4, 2.14): the caller's copy of the named original on the new
                // negotiation, version 0, attached at the negotiation's start time, its end time as a
                // duration being that time plus it; then the save to the profile asked for, last: the
                // save flushes the rows tracked so far (the negotiation, the copies) before its own
                // statement, so it is last on the wire too (task document 2.8).
                string? defaultsNotSaved = null;
                if (original is not null)
                {
                    var onNegotiation = parameters!.EndsAfterMinutes is { } minutes
                        ? parameters with { LatestEndAt = StrategyRules.EndOf(startedAt, minutes), EndsAfterMinutes = null }
                        : parameters;
                    await strategyCopies.AddAsync(AttachedStrategy.CopyOf(original, StrategyTargetKind.Negotiation, negotiation.Id, 0u, startedAt, onNegotiation), ct);

                    var (outcome, notSaved) = await StrategyCopyEndpoints.SaveToProfileAsync(
                        strategyDefaults, sub, save, profile, profileVersion, parameters, startedAt, ct);
                    if (outcome == StrategyCopyEndpoints.ProfileSave.ParticipantInactive)
                    {
                        // Not reached while the participant row is held above; as an attach does.
                        refusal = Results.Unauthorized();
                        return false;
                    }

                    defaultsNotSaved = notSaved;
                }

                // T63f (E5.8, task document 2.2, 2.3, 2.7, 2.15): each side the steps above left
                // without a copy gets its default copy (the seller with no live listing copy; the
                // buyer who named no strategy), version 0, made at the start's time; then each
                // side's goal row. Plain inserts of what is read here with no lock, after every
                // check, so the start's answer and refusals never depend on them (4.3); the seller's
                // default is read after the listing's claim and never held (T21's lock order).
                var withoutCopy = new List<string>(2);
                if (original is null)
                    withoutCopy.Add(sub);
                if (listingCopy is null)
                    withoutCopy.Add(listing.OwnerParticipantId);
                var defaults = await defaultCopies.GiveAsync(negotiation.Id, NegotiationTypes.Of(negotiation), withoutCopy, startedAt, ct);
                await defaultCopies.AddStartGoalsAsync(negotiation.Id, sub, request.Goal, listing.OwnerParticipantId, startedAt, ct);

                eventLog.Stage(EngineEvent.Record(
                    EngineEvent.NegotiationStarted, DateTimeOffset.UtcNow, sub, negotiationId: negotiation!.Id));
                await defaultCopies.StageParametersNeededAsync(defaults, ct);
                response = NegotiationMapper.ToResponse<StartNegotiationResponse>(negotiation!, includeOffers: false);
                response.DefaultsNotSaved = defaultsNotSaved;
                DealIdempotency.Fill(key, StatusCodes.Status201Created, response, $"/negotiations/{negotiation!.Id}", negotiation.Id, null);
                return true;
            },
            cancellationToken);

        // T61 (2.7): a word the AI model proposed waits for the operator, whatever became of the start.
        await proposals.KeepAsync(check);

        if (refusal is not null)
            return refusal;

        if (!stored)
        {
            // Row 8: the claim matched nothing. Rolled back, nothing stored. Read again: gone
            // is row 7; still there is 409, with no word about its status.
            return await artifactRepository.ExistsAsync(request.ArtifactId, cancellationToken)
                ? Results.Conflict(new { error = ListingNotTakingNegotiations })
                : Results.NotFound(new { error = ArtifactNotFound });
        }

        return Results.Created($"/negotiations/{negotiation!.Id}", response);
    }

    /// <summary>The window of the daily start limit (NEG-9): any 24 hours.</summary>
    public static readonly TimeSpan StartWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// T18 (NEG-9, task document §2.5): null when the caller may start one more negotiation;
    /// otherwise the whole seconds (at least 1) until enough of its starts are 24 hours old. With
    /// C starts counted in the last 24 hours and a limit of L, that is until the (C - L + 1)-th
    /// oldest of them is 24 hours old: usually the oldest; a later one when the operator lowered
    /// the limit below C. Removed negotiations count; a refused start stored nothing.
    /// </summary>
    public static async Task<int?> StartLimitWaitAsync(
        INegotiationRepository negotiations, string sub, int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - StartWindow;
        var count = await negotiations.CountStartsSinceAsync(sub, since, cancellationToken);
        if (count < limit)
            return null;
        var decisive = await negotiations.StartTimeSinceAsync(sub, since, count - limit, cancellationToken) ?? now;
        return Math.Max(1, (int)Math.Ceiling((decisive + StartWindow - now).TotalSeconds));
    }

    /// <summary>
    /// T12 (spec §3.3, rule 4): rows 9 to 12, in the transaction, after the claim and the read
    /// of the listing's owner and intent. The owner is looked up first (row 10), then the
    /// factory applies the own-listing rule (row 9) and the intent rule (row 11), and the live
    /// check comes last (row 12). A caller who owns the listing is active, so row 10 never
    /// hides row 9. T20's verified-email refusal and T24's suspension are in row 10's one
    /// condition; T24's block is asked beside it. Returns the negotiation to store, or the refusal.
    /// </summary>
    private static async Task<(Negotiation? Negotiation, IResult? Refusal)> CheckStartAsync(
        CreateNegotiationRequest request,
        string callerSub,
        ListingOwnerAndIntent listing,
        IParticipantRepository participantRepository,
        IParticipantBlockRepository blocks,
        INegotiationRepository negotiationRepository,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        // Row 10: the owner not found, removed, or suspended (T24, E6.7). The same body as row 8,
        // byte for byte: nothing tells the two apart. The listing is held by this start, and a
        // suspension holds the owner's listings too (T24 task document 3.5), so this read is after a
        // suspension that came first, and before one that comes later.
        // T20 (E3.1, task document 2.7): under the verified-email rule, an owner with no verified
        // mark too, in the same answer, so the caller learns nothing about the owner.
        var owner = await participantRepository.GetBySubAsync(listing.OwnerParticipantId, cancellationToken);
        if (owner is null || !owner.IsActive || (verifiedEmailRule && owner.ContactEmailVerifiedAt is null))
            return (null, Results.Conflict(new { error = ListingNotTakingNegotiations }));

        // T24 (E6.8, task document 3.9): beside row 10, the owner has blocked the caller: the same
        // answer again, so no answer says that there is a block. Only in this direction.
        if (await blocks.IsBlockedAsync(listing.OwnerParticipantId, callerSub, cancellationToken))
            return (null, Results.Conflict(new { error = ListingNotTakingNegotiations }));

        // Rows 9 and 11, and row 6 again (the factory never builds a bad negotiation).
        var (negotiation, startRefusal) = Negotiation.StartFromListing(
            request.ArtifactId,
            callerSub,
            request.CallerIntent!,
            listing.OwnerParticipantId,
            listing.Intent,
            request.StartsAt,
            request.EndsAt);

        if (startRefusal is not null)
        {
            return (null, startRefusal.Kind switch
            {
                StartRefusalKind.OwnListing => Results.Conflict(new { error = OwnListing }),
                StartRefusalKind.IntentsNotComplementary => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { CallerIntentField, new[] { IntentsNotComplementary(startRefusal.ListingIntent!, startRefusal.Partners) } }
                    }),
                _ => Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { EndsNotAfterStarts } }
                    })
            });
        }

        // Row 12, last: a live negotiation of the caller on the listing, whichever side
        // started it. "Now" is taken once, in UTC.
        var live = await negotiationRepository.FindLiveNegotiationAsync(
            request.ArtifactId, callerSub, DateTimeOffset.UtcNow, cancellationToken);
        if (live is { } liveId)
            return (null, Results.Conflict(new { error = LiveNegotiationExists, negotiationId = liveId }));

        return (negotiation, null);
    }

    /// <summary>
    /// Row 2 (spec §3.2, §3.5): one entry for each retired property present with a value other
    /// than JSON <c>null</c>, under its own name. An empty string counts as present.
    /// </summary>
    private static Dictionary<string, string[]> RetiredFieldErrors(CreateNegotiationRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (IsPresent(request.CounterpartyParticipantId))
            errors["counterpartyParticipantId"] = new[] { RetiredField };
        if (IsPresent(request.CounterpartyIntent))
            errors["counterpartyIntent"] = new[] { RetiredField };
        return errors;

        static bool IsPresent(JsonElement? value)
            => value is { } element && element.ValueKind != JsonValueKind.Null;
    }

    /// <summary>
    /// Rows 3 to 6 (spec §3.5, §4.1): the caller's own intent and the times. Every check that
    /// fails is reported together. What the intent says is checked after these, by the field check
    /// (T61, in <see cref="StartAsync"/>). T62 (task document 3.3): with them,
    /// <c>strategyId</c> a string that is not a GUID, and <c>strategyParameters</c> or
    /// <c>saveAsMyDefaults</c> sent without it (under <c>strategyId</c>); the parameters' faults
    /// of form (under <c>strategyParameters</c>), a date checked against
    /// <paramref name="requestedAt"/>. On success, the parameters given.
    /// </summary>
    private static (Dictionary<string, string[]> Errors, GivenParameters? Given) BodyErrors(CreateNegotiationRequest request, DateTimeOffset requestedAt)
    {
        var errors = new Dictionary<string, string[]>();

        var intentErrors = new List<string>();
        if (string.IsNullOrWhiteSpace(request.CallerIntent))
        {
            intentErrors.Add(CallerIntentRequired);
        }
        else
        {
            var trimmed = request.CallerIntent.Trim();
            if (trimmed.Contains('\0'))
                intentErrors.Add(CallerIntentNullCharacter);
            if (trimmed.Length > CallerIntentMaxLength)
                intentErrors.Add(CallerIntentTooLong);
        }

        if (intentErrors.Count > 0)
            errors[CallerIntentField] = intentErrors.ToArray();

        if (request.StartsAt.HasValue && request.EndsAt.HasValue && request.StartsAt.Value >= request.EndsAt.Value)
            errors["errors"] = new[] { EndsNotAfterStarts };

        if (request.StrategyId is { } strategyId)
        {
            if (!Guid.TryParse(strategyId, out _))
                errors[StrategyIdField] = new[] { StrategyCopyEndpoints.StrategyIdFault };
        }
        else if (request.StrategyParameters is not null || request.SaveAsMyDefaults is not null)
        {
            errors[StrategyIdField] = new[] { StrategyMembersNeedId };
        }

        var (given, parameterErrors) = StrategyParameters.CheckForm(StrategyMapper.ToInput(request.StrategyParameters), requestedAt);
        if (parameterErrors.Count > 0)
            errors[StrategyParametersField] = parameterErrors.ToArray();

        // T63f (task document 3.3): goal, when sent, one of the seven codes.
        if (request.Goal is { } goal && !NegotiationGoals.All.Contains(goal, StringComparer.Ordinal))
            errors[GoalField] = new[] { NegotiationGoalEndpoints.GoalNotInList };

        return (errors, given);
    }

    /// <summary>
    /// Row 11 (spec §3.5): names the listing's intent and its partners, each in double quotes,
    /// in the table's order: one partner, or "p1" or "p2".
    /// </summary>
    public static string IntentsNotComplementary(string listingIntent, IReadOnlyList<string> partners)
    {
        var quoted = partners.Select(p => $"\"{p}\"").ToList();
        var named = quoted.Count <= 1
            ? string.Concat(quoted)
            : string.Join(", ", quoted.Take(quoted.Count - 1)) + " or " + quoted[^1];
        return $"Intents are not complementary. This listing's intent is \"{listingIntent}\"; send callerIntent {named}.";
    }

    private static async Task<IResult> GetNegotiation(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IAcceptGrantRepository acceptGrantRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        PartyNegotiationAnswers answers,
        JwtService jwtService,
        DealowareDbContext db,
        Dealoware.Api.Platform.PlatformSettings platform,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        // T16: a read is never refused because another write got in ahead of its expiry.
        negotiation = await ExpiryOnRead.ApplyOnReadAsync(
            negotiation, db, ct => negotiationRepository.GetByIdForPartyAsync(id, sub, ct), cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        var response = await answers.OfOneAsync(negotiation, sub, cancellationToken);
        var released = await ContactRelease.ForNegotiationAsync(
            acceptGrantRepository, negotiationRepository, participantRepository, fieldPolicy, negotiation.Id, sub, platform.VerifiedEmailRuleApplies, cancellationToken);
        if (released.Allowed)
            NegotiationMapper.ReleaseContact(response, released.ContactEmail, released.Verified);

        // T28 (E4.1): what the other side gets, or would get, from the caller, so always a verified
        // address: only under the verified-email rule, and only here.
        if (platform.VerifiedEmailRuleApplies
            && fieldPolicy.Evaluate(FieldPrincipal.User(sub), FieldClass.ContactEmail, FieldAction.Read, FieldResourceContext.ForSelfProfile(sub)))
        {
            var own = negotiation.Contacts().Of(sub) ?? await participantRepository.GetVerifiedContactAsync(sub, cancellationToken);
            response.MyContactEmail = own?.Email;
        }

        return Results.Ok(response);
    }

    /// <summary>
    /// T10 (spec §5.8, §11.3), T13 (spec §6.1), T15 (E3.8), T16, T17: a party places an offer.
    /// Since T22b the place's checks and statements are <see cref="DealMoves.PlaceAsync"/>, unchanged.
    /// </summary>
    private static async Task<IResult> PlaceOffer(
        HttpContext context,
        Guid id,
        CreateOfferRequest request,
        DealMoves moves,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // T16 (E3.4): the key, before every other check.
        if (DealIdempotency.Begin(context, sub, request, receipts, out var key) is { } badKey)
            return badKey;

        // T22b (task document 2.2): the place's checks and statements, moved unchanged into DealMoves.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.PlaceAsync(
                MoveOrigin.ByHand(key), sub, id, request.Amount, request.Currency, request.Terms, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    /// <summary>
    /// A party's close. T13 (spec §3.3, §6.1): Open or Paused; an Agreed one is refused with
    /// row 4. One transaction, the listing not claimed: the negotiation to Closed by a
    /// conditional write at the status and version read, not soft-deleted and not lapsed; then
    /// its open, not soft-deleted offers cancelled, the frozen ones of a Paused negotiation
    /// included. A write that matches nothing rolls back and is answered by reading the
    /// negotiation again (§6.2): Agreed → row 4, anything else → the engine's 409.
    /// T16: a <c>cancelled</c> entry by the closer for each offer cancelled; a key's claim first.
    /// Since T22b the close's checks and statements are <see cref="DealMoves.CloseAsync"/>, unchanged.
    /// </summary>
    private static async Task<IResult> CloseNegotiation(
        HttpContext context,
        Guid id,
        DealMoves moves,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        // T22b (task document 2.2): the close's checks and statements, moved unchanged into
        // DealMoves. By hand, it takes no hold before CloseAsync, as built.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await moves.CloseAsync(MoveOrigin.ByHand(key), sub, id, cancellationToken)).ToHttpResult(),
            cancellationToken);
    }

    /// <summary>
    /// T16 (E3.7): a party's read of the negotiation's offer history. Sign-in (401); the
    /// negotiation the caller's and not soft-deleted (404, no body). Every entry, oldest first
    /// (time, then the order of one move's entries, then ID). An entry of an offer the operator
    /// has since removed stays, without its terms (<c>termsWithheld</c>).
    /// </summary>
    private static async Task<IResult> GetNegotiationHistory(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken) is null)
            return Results.NotFound();

        var rows = await offerRepository.ListHistoryAsync(id, cancellationToken);
        return Results.Ok(rows.Select(r => new OfferHistoryEntryResponse
        {
            Id = r.Entry.Id,
            OfferId = r.Entry.OfferId,
            Action = r.Entry.Action,
            Actor = r.Entry.Actor,
            Amount = r.Entry.Amount,
            Currency = r.Entry.Currency,
            Terms = r.OfferRemoved ? null : r.Entry.Terms,
            TermsWithheld = r.OfferRemoved,
            CreatedAt = r.Entry.CreatedAt
        }).ToList());
    }
}

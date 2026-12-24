using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Auth;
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

    public static void MapNegotiationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/negotiations");

        group.MapGet("/", ListNegotiations)
            .WithName("ListNegotiations")
            .Produces<PartyListResponse<NegotiationResponse>>(StatusCodes.Status200OK)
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
            .Produces<NegotiationResponse>(StatusCodes.Status200OK)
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
        return Results.Ok(PartyList.Page(
            rows,
            limit,
            n => new PartyListPlace(n.CreatedAt, n.Id),
            n => NegotiationMapper.ToResponse(n, includeOffers: false)));
    }

    private static async Task<IResult> CreateNegotiation(
        HttpContext context,
        CreateNegotiationRequest request,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        IEngineEventLog eventLog,
        IStrategyCopyRepository strategyCopies,
        IStrategyDefaultsRepository strategyDefaults,
        IFieldPolicy fieldPolicy,
        Dealoware.Infrastructure.Speed.SpeedSettings speedSettings,
        Dealoware.Api.Platform.PlatformSettings platform,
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
            request, sub, key, negotiationRepository, artifactRepository, participantRepository, unitOfWork, eventLog, strategyCopies, strategyDefaults,
            fieldPolicy, speedSettings, platform.VerifiedEmailRuleApplies, cancellationToken), cancellationToken);
    }

    private static async Task<IResult> StartAsync(
        CreateNegotiationRequest request,
        string sub,
        DealKey? key,
        INegotiationRepository negotiationRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        IStrategyCopyRepository strategyCopies,
        IStrategyDefaultsRepository strategyDefaults,
        IFieldPolicy fieldPolicy,
        Dealoware.Infrastructure.Speed.SpeedSettings speedSettings,
        bool verifiedEmailRule,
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

        // Rows 8 to 12 (spec §8.1): one transaction whose first statement claims the listing
        // while it is Active and not removed. The claim holds the row to the commit, and every
        // writer of the owner or the intent claims it first, so what is read after it cannot
        // change before the commit. A refusal rolls back; nothing is stored.
        Negotiation? negotiation = null;
        StartNegotiationResponse? response = null;
        IResult? refusal = null;
        var startsPerDay = (await speedSettings.CurrentAsync(cancellationToken)).StartsPerDay;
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
                    request, sub, listing, participantRepository, negotiationRepository, verifiedEmailRule, ct);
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

                await negotiationRepository.AddAsync(negotiation!, ct);

                // T62 (task document 2.2, 2.8): the seller's live copy on the listing, if there is
                // one, is copied onto the new negotiation for the seller's side, as stored, by the
                // engine (the policy is not asked: the caller is the buyer). Read with no lock of its
                // own: every writer of that copy takes the listing row first, which the claim above
                // holds, so it is one committed state. Made after every check, so the start's
                // answer and refusals never depend on it (4.3).
                if (await strategyCopies.GetLiveCopyAsync(listing.OwnerParticipantId, StrategyTargetKind.Listing, request.ArtifactId, ct) is { } listingCopy)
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

                eventLog.Stage(EngineEvent.Record(
                    EngineEvent.NegotiationStarted, DateTimeOffset.UtcNow, sub, negotiationId: negotiation!.Id));
                response = NegotiationMapper.ToResponse<StartNegotiationResponse>(negotiation!, includeOffers: false);
                response.DefaultsNotSaved = defaultsNotSaved;
                DealIdempotency.Fill(key, StatusCodes.Status201Created, response, $"/negotiations/{negotiation!.Id}", negotiation.Id, null);
                return true;
            },
            cancellationToken);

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
    /// hides row 9. T20's verified-email refusal and T24's suspension and blocking are each
    /// one line here. Returns the negotiation to store, or the refusal.
    /// </summary>
    private static async Task<(Negotiation? Negotiation, IResult? Refusal)> CheckStartAsync(
        CreateNegotiationRequest request,
        string callerSub,
        ListingOwnerAndIntent listing,
        IParticipantRepository participantRepository,
        INegotiationRepository negotiationRepository,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        // Row 10: the owner not found, removed, or not active (the stand-in for suspended,
        // until T24). The same body as row 8, byte for byte: nothing tells the two apart.
        // T20 (E3.1, task document 2.7): under the verified-email rule, an owner with no verified
        // mark too, in the same answer, so the caller learns nothing about the owner.
        var owner = await participantRepository.GetBySubAsync(listing.OwnerParticipantId, cancellationToken);
        if (owner is null || !owner.IsActive || (verifiedEmailRule && owner.ContactEmailVerifiedAt is null))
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
    /// fails is reported together. The intent is checked for nothing else in T12 (spec §4.3):
    /// the field-check step beside T23 adds its check here. T62 (task document 3.3): with them,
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

        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        var released = await ContactRelease.ForNegotiationAsync(
            acceptGrantRepository, participantRepository, fieldPolicy, negotiation.Id, sub, platform.VerifiedEmailRuleApplies, cancellationToken);
        if (released.Allowed)
            NegotiationMapper.ReleaseContact(response, released.ContactEmail, released.Verified);
        return Results.Ok(response);
    }

    private static async Task<IResult> PlaceOffer(
        HttpContext context,
        Guid id,
        CreateOfferRequest request,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IArtifactRepository artifactRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // T16 (E3.4): the key, before every other check.
        if (DealIdempotency.Begin(context, sub, request, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            // T16 (E3.4): a stored answer, once the caller is known to see the negotiation.
            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (OfferEndpoints.StatusRefusal(negotiation.Status) is { } statusRefusal)
                return Results.Conflict(new { error = statusRefusal });

            if (negotiation.Status != NegotiationStatus.Open)
                return Results.Conflict(new { error = $"Negotiation is {negotiation.Status}, cannot place offer" });

            if (negotiation.HasOpenOfferFrom(sub))
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { "You already have an open offer in this negotiation" } }
                    });

            var toParticipantId = negotiation.GetOtherParty(sub)!;

            // T10 (spec §5.8, §11.3): the offer records the listing's content version it is made
            // against, and that version is what its transaction claims on the listing row.
            var contentVersion = await artifactRepository.GetContentVersionAsync(negotiation.ArtifactId, cancellationToken);

            var (offer, errors) = Offer.Create(
                negotiation.Id,
                sub,
                toParticipantId,
                request.Amount,
                request.Currency,
                request.Terms,
                contentVersion);

            if (errors.Count > 0)
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", errors.ToArray() }
                    });

            // One transaction whose first statement claims the listing at that content version. A
            // material edit that got in first makes the claim match nothing: the transaction rolls
            // back and the engine answers 409 (ListingClaims). One that comes after waits for this
            // commit, and its cancel then sees this offer. T13 (spec §6.1): then the negotiation is
            // claimed while Open and not lapsed, so no offer gets into a negotiation that has just
            // become Agreed or Paused; matching nothing, it rolls back and the answer is read again
            // from the negotiation (§6.2). T15 (E3.8): the offer holds the party's open-offer slot in
            // the same transaction, after freeing a slot the previous release left held for an offer
            // no longer Open; a second offer that passed the check above at the same time breaks the
            // slot's unique index and gets the check's answer. T16: a key's claim comes before the
            // listing's; the offer's placed entry and the key's answer are saved with the offer.
            var response = NegotiationMapper.ToOfferResponse(offer!);
            var location = $"/offers/{offer!.Id}";
            bool placed;
            try
            {
                placed = await unitOfWork.ExecuteAsync(
                    async ct =>
                    {
                        await DealIdempotency.ClaimAsync(key, ct);
                        await ListingClaims.ForOfferAsync(artifactRepository, negotiation.ArtifactId, contentVersion, ct);
                        var now = DateTimeOffset.UtcNow;
                        if (await negotiationRepository.ClaimOpenAsync(negotiation.Id, now, ct) != 1)
                            return false;
                        await offerRepository.AddAsync(offer!, ct);
                        await offerRepository.ReleaseStaleOpenSlotAsync(offer!.NegotiationId, offer.FromParticipantId, now, ct);
                        offerRepository.HoldOpenSlot(OfferOpenSlot.Hold(offer.NegotiationId, offer.FromParticipantId, offer.Id, now));
                        offerRepository.RecordHistory(offer, OfferHistoryEntry.Placed, sub, now);
                        eventLog.Stage(EngineEvent.Record(
                            EngineEvent.OfferPlaced, now, sub, negotiationId: offer.NegotiationId, offerId: offer.Id,
                            amount: offer.Amount, currency: offer.Currency));
                        DealIdempotency.Fill(key, StatusCodes.Status201Created, response, location, offer.NegotiationId, offer.Id);
                        return true;
                    },
                    cancellationToken);
            }
            catch (Exception ex) when (OfferEndpoints.IsOpenSlotTaken(ex))
            {
                return Results.ValidationProblem(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { "You already have an open offer in this negotiation" } }
                    });
            }

            if (!placed)
                return Results.Conflict(new { error = await OfferEndpoints.LostRaceAnswerAsync(negotiationRepository, negotiation.Id, OfferEndpoints.PausedRefusal, cancellationToken) });

            return Results.Created(location, response);
        }, cancellationToken);
    }

    /// <summary>
    /// A party's close. T13 (spec §3.3, §6.1): Open or Paused; an Agreed one is refused with
    /// row 4. One transaction, the listing not claimed: the negotiation to Closed by a
    /// conditional write at the status and version read, not soft-deleted and not lapsed; then
    /// its open, not soft-deleted offers cancelled, the frozen ones of a Paused negotiation
    /// included. A write that matches nothing rolls back and is answered by reading the
    /// negotiation again (§6.2): Agreed → row 4, anything else → the engine's 409.
    /// T16: a <c>cancelled</c> entry by the closer for each offer cancelled; a key's claim first.
    /// </summary>
    private static async Task<IResult> CloseNegotiation(
        HttpContext context,
        Guid id,
        INegotiationRepository negotiationRepository,
        IOfferRepository offerRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IEngineUnitOfWork unitOfWork,
        IRequestReceiptRepository receipts,
        DealowareDbContext db,
        IEngineEventLog eventLog,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        if (DealIdempotency.Begin(context, sub, null, receipts, out var key) is { } badKey)
            return badKey;

        return await DealIdempotency.RunAsync(key, async () =>
        {
            var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
            if (negotiation is null)
                return Results.NotFound();

            if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
                return replay;

            if (await ExpiryOnRead.ApplyAsync(negotiation, db, cancellationToken))
            {
                return Results.Conflict(new { error = "Negotiation has expired" });
            }

            if (negotiation.Status == NegotiationStatus.Agreed)
                return Results.Conflict(new { error = OfferEndpoints.AgreedRefusal });

            if (!NegotiationMoves.IsAllowed(negotiation.Status, NegotiationStatus.Closed))
                return Results.Conflict(new { error = $"Cannot close negotiation in status {negotiation.Status}" });

            var statusRead = negotiation.Status;
            var version = negotiation.Version;
            NegotiationResponse? response = null;
            var closed = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await DealIdempotency.ClaimAsync(key, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await negotiationRepository.CloseAsync(id, statusRead, version, now, ct) != 1)
                        return false;
                    eventLog.Stage(EngineEvent.Record(
                        EngineEvent.NegotiationClosed, now, sub, negotiationId: id, reason: EngineEvent.ReasonParty));
                    await offerRepository.CancelOpenOffersOfNegotiationsAsync([id], null, now, sub, EngineEvent.ReasonNegotiationEnded, ct);

                    // The answer, as built: the read copy, shown closed with its open offers
                    // cancelled, at the write's time, which the write found not lapsed. Built on the
                    // answer, not on the tracked copy, which nothing saves again.
                    response = ClosedAnswer(negotiation);
                    DealIdempotency.Fill(key, StatusCodes.Status200OK, response, null, id, null);
                    return true;
                },
                cancellationToken);
            if (!closed)
                return Results.Conflict(new { error = await OfferEndpoints.LostRaceAnswerAsync(negotiationRepository, id, null, cancellationToken) });

            return Results.Ok(response);
        }, cancellationToken);
    }

    /// <summary>The close's answer: the negotiation as read, Closed, its open offers Cancelled.</summary>
    private static NegotiationResponse ClosedAnswer(Negotiation negotiation)
    {
        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        response.Status = nameof(NegotiationStatus.Closed);
        foreach (var offer in response.Offers ?? [])
        {
            if (offer.Status == nameof(OfferStatus.Open))
                offer.Status = nameof(OfferStatus.Cancelled);
        }

        return response;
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

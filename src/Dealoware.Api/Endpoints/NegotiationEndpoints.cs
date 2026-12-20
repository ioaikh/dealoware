using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;
using Dealoware.Application.Negotiations.Mapping;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Api.RateLimiting;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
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

    public static void MapNegotiationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/negotiations");

        group.MapGet("/", ListNegotiations)
            .WithName("ListNegotiations")
            .Produces<List<NegotiationResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/", CreateNegotiation)
            .WithName("CreateNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status201Created)
            .Produces<ValidationProblemDetails>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound)
            .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/history", GetHistory)
            .WithName("GetNegotiationHistory")
            .Produces(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}", GetNegotiation)
            .WithName("GetNegotiation")
            .Produces<NegotiationResponse>(StatusCodes.Status200OK)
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

        if (!PartyList.TryRead(context.Request, out var limit, out var statusText, out var after, out var error))
            return Results.BadRequest(new { error });

        NegotiationStatus? status = null;
        if (statusText is not null)
        {
            if (!Enum.TryParse<NegotiationStatus>(statusText, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
                return Results.BadRequest(new { error = "status is not a negotiation status." });
            status = parsed;
        }

        var page = await negotiationRepository.PageForPartyAsync(sub, status, limit, after, cancellationToken);
        return Results.Ok(new PartyListResponse<NegotiationResponse>
        {
            Items = page.Items.Select(n => NegotiationMapper.ToResponse(n, includeOffers: false)).ToList(),
            NextCursor = page.NextCursor
        });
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
        ISpeedGate speeds,
        IEngineSettingRepository settings,
        IConfiguration configuration,
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        // Row 1: sign-in.
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        // Row 2: the retired fields, before anything else is read (decision 79).
        var retired = RetiredFieldErrors(request);
        if (retired.Count > 0)
            return Results.ValidationProblem(retired);

        // Rows 3 to 6: the body, every failing check in one answer. No database statement.
        var bodyErrors = BodyErrors(request);
        if (bodyErrors.Count > 0)
            return Results.ValidationProblem(bodyErrors);

        // Row 7: only whether the listing is there; its status is the claim's below.
        if (!await artifactRepository.ExistsAsync(request.ArtifactId, cancellationToken))
            return Results.NotFound(new { error = ArtifactNotFound });

        // Rows 8 to 12 (spec §8.1): one transaction whose first statement claims the listing
        // while it is Active and not removed. The claim holds the row to the commit, and every
        // writer of the owner or the intent claims it first, so what is read after it cannot
        // change before the commit. A refusal rolls back; nothing is stored.
        Negotiation? negotiation = null;
        IResult? refusal = null;
        var stored = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                if (await artifactRepository.ClaimForNewNegotiationAsync(request.ArtifactId, ct) != 1)
                    return false;

                var listing = await artifactRepository.GetOwnerAndIntentAsync(request.ArtifactId, ct);
                if (listing is null)
                {
                    // Not reached: the claim matched a row that is not removed, and holds it.
                    refusal = Results.Conflict(new { error = ListingNotTakingNegotiations });
                    return false;
                }

                var requireVerified = !await OpenSignUp.IsOnAsync(
                    configuration[OpenSignUp.ConfigKey], token => settings.GetValueAsync(OpenSignUp.Key, token), ct);
                (negotiation, refusal) = await CheckStartAsync(
                    request, sub, listing, participantRepository, negotiationRepository, requireVerified, fieldCheck, db, ct);
                if (refusal is not null)
                    return false;

                // T18 (NEG-9): the daily limit, counted with the speed limits, only once the start will be stored.
                var pace = await speeds.TakeStartAsync(sub, ct);
                if (!pace.Allowed)
                {
                    refusal = SpeedLimited.Result(pace.RetryAfterSeconds);
                    return false;
                }

                await negotiationRepository.AddAsync(negotiation!, ct);
                negotiationRepository.StageEvent(
                    "negotiation-started", DateTimeOffset.UtcNow, sub, negotiation!.Id, artifactId: request.ArtifactId);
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

        var response = NegotiationMapper.ToResponse(negotiation!, includeOffers: false);
        return Results.Created($"/negotiations/{negotiation!.Id}", response);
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
        bool requireVerified,
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        var intent = await fieldCheck.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Intent, request.CallerIntent, cancellationToken);
        if (!intent.IsAllowed)
            return (null, Results.BadRequest(new { error = intent.Reason }));
        if (await ReportEndpoints.EitherBlockedAsync(db, callerSub, listing.OwnerParticipantId, cancellationToken))
            return (null, Results.Conflict(new { error = "A block stops this negotiation." }));

        // Row 10: the owner not found, removed, or not active (the stand-in for suspended,
        // until T24). The same body as row 8, byte for byte: nothing tells the two apart.
        var owner = await participantRepository.GetBySubAsync(listing.OwnerParticipantId, cancellationToken);
        if (owner is null || !owner.IsActive)
            return (null, Results.Conflict(new { error = ListingNotTakingNegotiations }));

        if (requireVerified)
        {
            var caller = await participantRepository.GetBySubAsync(callerSub, cancellationToken);
            if (caller?.ContactEmailVerified != true || owner.ContactEmailVerified != true)
                return (null, Results.Conflict(new { error = "Both parties need a verified contact email." }));
        }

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
    /// the field-check step beside T23 adds its check here.
    /// </summary>
    private static Dictionary<string, string[]> BodyErrors(CreateNegotiationRequest request)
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

        return errors;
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
        IAcceptGrantRepository acceptGrantRepository,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        IFieldPolicy fieldPolicy,
        IEngineSettingRepository settings,
        IConfiguration configuration,
        JwtService jwtService,
        Dealoware.Infrastructure.Persistence.DealowareDbContext db,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        negotiation.CheckAndApplyExpiration();
        await negotiationRepository.SaveChangesAsync(cancellationToken);

        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        var requireVerified = !await OpenSignUp.IsOnAsync(
            configuration[OpenSignUp.ConfigKey], ct => settings.GetValueAsync(OpenSignUp.Key, ct), cancellationToken);
        var released = await ContactRelease.ForNegotiationAsync(
            acceptGrantRepository, participantRepository, fieldPolicy, negotiation.Id, sub, requireVerified, cancellationToken);
        if (released.Allowed)
            NegotiationMapper.ReleaseContact(response, released.ContactEmail);
        response.ListingPublicKnowledge = await KnowledgeEndpoints.PublicBodyAsync(
            db, Dealoware.Domain.Knowledge.KnowledgeFile.Listing, negotiation.ArtifactId.ToString(), cancellationToken);
        var other = negotiation.GetOtherParty(sub);
        if (other is not null)
            response.CounterpartyPublicKnowledge = await KnowledgeEndpoints.PublicBodyAsync(
                db, Dealoware.Domain.Knowledge.KnowledgeFile.Participant, other, cancellationToken);
        return Results.Ok(response);
    }

    private static async Task<IResult> GetHistory(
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

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        var rows = await offerRepository.ListHistoryForPartyAsync(id, sub, cancellationToken);
        return Results.Ok(rows.Select(e => new
        {
            e.Id,
            e.OfferId,
            e.Action,
            e.Actor,
            e.Amount,
            e.Currency,
            e.Terms,
            e.CreatedAt
        }));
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
        Dealoware.Domain.FieldChecks.IFieldCheck fieldCheck,
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var key = DealIdempotency.ReadKey(context.Request);
        if (DealIdempotency.RejectKey(key) is { } badKey)
            return badKey;
        if (await DealIdempotency.ReplayAsync(receipts, sub, key, context.Request.Path, cancellationToken) is { } replay)
            return replay;

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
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

        var termsCheck = await fieldCheck.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Terms, request.Terms, cancellationToken);
        if (!termsCheck.IsAllowed)
            return Results.BadRequest(new { error = termsCheck.Reason });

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
        // from the negotiation (§6.2).
        bool placed;
        try
        {
            placed = await unitOfWork.ExecuteAsync(
                async ct =>
                {
                    await ListingClaims.ForOfferAsync(artifactRepository, negotiation.ArtifactId, contentVersion, ct);
                    var now = DateTimeOffset.UtcNow;
                    if (await negotiationRepository.ClaimOpenAsync(negotiation.Id, now, ct) != 1)
                        return false;
                    await offerRepository.AddAsync(offer!, ct);
                    offerRepository.HoldOpenSlot(OfferOpenSlot.Hold(offer!.NegotiationId, offer.FromParticipantId, offer.Id, now));
                    offerRepository.StageHistory(offer, "placed", sub, now);
                    negotiationRepository.StageEvent("offer-placed", now, sub, offer.NegotiationId, offer.Id, negotiation.ArtifactId);
                    DealIdempotency.Stage(
                        receipts, sub, key, context.Request.Path, StatusCodes.Status201Created,
                        NegotiationMapper.ToOfferResponse(offer), $"/offers/{offer.Id}", now);
                    return true;
                },
                cancellationToken);
        }
        catch (Exception ex) when (OfferEndpoints.IsOpenSlotTaken(ex))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                { "errors", new[] { "You already have an open offer in this negotiation" } }
            });
        }
        catch (Exception ex) when (DealIdempotency.IsReceiptRace(ex))
        {
            var prior = key is null ? null : await receipts.FindAsync(sub, key, cancellationToken);
            return prior is null
                ? Results.Conflict(new { error = DealIdempotency.InProgress })
                : DealIdempotency.Replay(prior);
        }

        if (!placed)
            return Results.Conflict(new { error = await OfferEndpoints.LostRaceAnswerAsync(negotiationRepository, negotiation.Id, OfferEndpoints.PausedRefusal, cancellationToken) });

        return DealIdempotency.Respond(
            StatusCodes.Status201Created, NegotiationMapper.ToOfferResponse(offer!), $"/offers/{offer!.Id}");
    }

    /// <summary>
    /// A party's close. T13 (spec §3.3, §6.1): Open or Paused; an Agreed one is refused with
    /// row 4. One transaction, the listing not claimed: the negotiation to Closed by a
    /// conditional write at the status and version read, not soft-deleted and not lapsed; then
    /// its open, not soft-deleted offers cancelled, the frozen ones of a Paused negotiation
    /// included. A write that matches nothing rolls back and is answered by reading the
    /// negotiation again (§6.2): Agreed → row 4, anything else → the engine's 409.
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
        CancellationToken cancellationToken)
    {
        var (sub, _) = await AuthHelper.GetAuthenticatedSub(
            context, participantRepository, apiKeyRepository, jwtService, cancellationToken);

        if (string.IsNullOrWhiteSpace(sub))
            return Results.Unauthorized();

        var (key, stop) = await DealIdempotency.BeginAsync(context, sub, receipts, cancellationToken);
        if (stop is not null)
            return stop;

        var negotiation = await negotiationRepository.GetByIdForPartyAsync(id, sub, cancellationToken);
        if (negotiation is null)
            return Results.NotFound();

        if (negotiation.CheckAndApplyExpiration())
        {
            await negotiationRepository.SaveChangesAsync(cancellationToken);
            return Results.Conflict(new { error = "Negotiation has expired" });
        }

        if (negotiation.Status == NegotiationStatus.Agreed)
            return Results.Conflict(new { error = OfferEndpoints.AgreedRefusal });

        if (!NegotiationMoves.IsAllowed(negotiation.Status, NegotiationStatus.Closed))
            return Results.Conflict(new { error = $"Cannot close negotiation in status {negotiation.Status}" });

        var statusRead = negotiation.Status;
        var version = negotiation.Version;
        var now = DateTimeOffset.UtcNow;
        var closed = await unitOfWork.ExecuteAsync(
            async ct =>
            {
                now = DateTimeOffset.UtcNow;
                if (await negotiationRepository.CloseAsync(id, statusRead, version, now, ct) != 1)
                    return false;
                await offerRepository.CancelOpenOffersOfNegotiationsAsync([id], null, now, ct, sub);
                negotiationRepository.StageEvent("negotiation-closed", now, sub, id);
                return true;
            },
            cancellationToken);
        if (!closed)
            return Results.Conflict(new { error = await OfferEndpoints.LostRaceAnswerAsync(negotiationRepository, id, null, cancellationToken) });

        // The answer, as built: the read copy shows it closed and its open offers cancelled.
        // Nothing saves it again. At the write's time, which the write found not lapsed, so the
        // copy says Closed as the row does, even if its end time has passed since.
        negotiation.Close(now);

        var response = NegotiationMapper.ToResponse(negotiation, includeOffers: true);
        return Results.Ok(response);
    }
}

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
        PartyNegotiationPages pages,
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

        // T15 (E3.10): one page, newest first.
        if (!PartyList.TryRead(context.Request, out var limit, out var statusText, out var after, out var error))
            return Results.BadRequest(new { error });

        if (!PartyNegotiationPages.TryStatus(statusText, out var status))
            return Results.BadRequest(new { error = PartyNegotiationPages.BadStatus });

        // T28 (E3.10): each with its listing and where its offers stand.
        var page = await pages.PageAsync(sub, status, limit, after, cancellationToken);
        return Results.Ok(new PartyListResponse<PartyNegotiationResponse>
        {
            Items = [.. await answers.OfPageAsync(page.Items, sub, cancellationToken)],
            NextCursor = page.NextCursor
        });
    }

    private static async Task<IResult> CreateNegotiation(
        HttpContext context,
        CreateNegotiationRequest request,
        NegotiationStarts starts,
        IParticipantRepository participantRepository,
        IApiKeyRepository apiKeyRepository,
        JwtService jwtService,
        IRequestReceiptRepository receipts,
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

        // T67 (E5.11): the start itself is NegotiationStarts', which the doorway calls too.
        return await DealIdempotency.RunAsync(
            key,
            async () => (await starts.StartAsync(StartOrigin.ByHand(key), request, sub, cancellationToken)).ToHttpResult(),
            cancellationToken);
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

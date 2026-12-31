using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Platform;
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
using Dealoware.Infrastructure.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;

namespace Dealoware.Api.Moves;

/// <summary>
/// T67 (E5.11): the start of a negotiation from a listing, moved out of the handler of
/// <c>POST /negotiations</c> unchanged, as T22b moved the six moves (<see cref="DealMoves"/>). It
/// holds the route's checks, its statements and their order, after sign-in and T16's <c>Begin</c>,
/// which stay with the caller, and answers a neutral <see cref="StartResult"/>. So the route and the
/// doorway's <c>start_negotiation</c> run the same code, and no public answer changes. The checks and
/// the transaction are described at <see cref="NegotiationEndpoints"/>, which keeps the texts.
/// </summary>
public sealed class NegotiationStarts
{
    private readonly INegotiationRepository _negotiations;
    private readonly IArtifactRepository _artifacts;
    private readonly IParticipantRepository _participants;
    private readonly IParticipantBlockRepository _blocks;
    private readonly IEngineUnitOfWork _unitOfWork;
    private readonly IEngineEventLog _eventLog;
    private readonly IStrategyCopyRepository _strategyCopies;
    private readonly IStrategyDefaultsRepository _strategyDefaults;
    private readonly DefaultStrategyCopies _defaultCopies;
    private readonly IFieldPolicy _fieldPolicy;
    private readonly SpeedSettings _speedSettings;
    private readonly PlatformSettings _platform;
    private readonly FieldCheckRunner _fieldCheck;
    private readonly FieldTermIntake _proposals;

    public NegotiationStarts(
        INegotiationRepository negotiations,
        IArtifactRepository artifacts,
        IParticipantRepository participants,
        IParticipantBlockRepository blocks,
        IEngineUnitOfWork unitOfWork,
        IEngineEventLog eventLog,
        IStrategyCopyRepository strategyCopies,
        IStrategyDefaultsRepository strategyDefaults,
        DefaultStrategyCopies defaultCopies,
        IFieldPolicy fieldPolicy,
        SpeedSettings speedSettings,
        PlatformSettings platform,
        FieldCheckRunner fieldCheck,
        FieldTermIntake proposals)
    {
        _negotiations = negotiations;
        _artifacts = artifacts;
        _participants = participants;
        _blocks = blocks;
        _unitOfWork = unitOfWork;
        _eventLog = eventLog;
        _strategyCopies = strategyCopies;
        _strategyDefaults = strategyDefaults;
        _defaultCopies = defaultCopies;
        _fieldPolicy = fieldPolicy;
        _speedSettings = speedSettings;
        _platform = platform;
        _fieldCheck = fieldCheck;
        _proposals = proposals;
    }

    /// <summary>
    /// The start for <paramref name="sub"/>: T16's stored answer first, then the rows of the spec's
    /// table (T12 §3.5) in their order, then the one transaction that stores it.
    /// </summary>
    public async Task<StartResult> StartAsync(
        StartOrigin origin, CreateNegotiationRequest request, string sub, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(request);
        var key = origin.Key;
        var verifiedEmailRule = _platform.VerifiedEmailRuleApplies;
        if (await DealIdempotency.ReplayAsync(key, cancellationToken) is { } replay)
            return StartResult.Replayed(replay);

        // Row 2: the retired fields, before anything else is read (decision 79).
        var retired = RetiredFieldErrors(request);
        if (retired.Count > 0)
            return StartResult.Invalid(retired);

        // Rows 3 to 6: the body, every failing check in one answer. No database statement.
        // T62 (task document 3.3): with them, strategyId's fault and the parameters' faults of form.
        var requestedAt = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var (bodyErrors, given) = BodyErrors(request, requestedAt);
        if (bodyErrors.Count > 0)
            return StartResult.Invalid(bodyErrors);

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
            readsProfile = _fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Read, self);
            if (!_fieldPolicy.Evaluate(principal, FieldClass.StrategyAttachment, FieldAction.Write, self)
                || (save && (!_fieldPolicy.Evaluate(principal, FieldClass.StrategyDefaults, FieldAction.Write, self) || !readsProfile)))
                return StartResult.NotFound(StrategyCopyEndpoints.StrategyNotFound);
        }

        // Row 7: only whether the listing is there; its status is the claim's below.
        if (!await _artifacts.ExistsAsync(request.ArtifactId, cancellationToken))
            return StartResult.NotFound(NegotiationEndpoints.ArtifactNotFound);

        var startsPerDay = (await _speedSettings.CurrentAsync(cancellationToken)).StartsPerDay;

        // T61 (E3.1, task document 2.5): the caller's intent passes the chain of intents, before the
        // transaction. A refusal and a doubt are both 400, nothing
        // stored: a negotiation is never held.
        var check = await _fieldCheck.CheckAsync(
            new FieldCheckRequest([new CheckedText(FieldKinds.Intent, NegotiationEndpoints.CallerIntentField, request.CallerIntent!)])
            {
                ParticipantId = sub,
                RefusedAnyway = async ct =>
                    !await _artifacts.TakesStartOfAsync(request.ArtifactId, sub, ct)
                    || await NegotiationEndpoints.StartLimitWaitAsync(_negotiations, sub, startsPerDay, DateTimeOffset.UtcNow, ct) is not null
            },
            cancellationToken);
        if (check.IsRefused || check.Doubt is not null)
        {
            await _proposals.KeepAsync(check);
            return StartResult.Invalid(new Dictionary<string, string[]>
            {
                { NegotiationEndpoints.CallerIntentField, check.IsRefused ? check.Messages : [FieldCheckCopy.NotAccepted(NegotiationEndpoints.CallerIntentField)] }
            });
        }

        // Rows 8 to 12 (spec §8.1): one transaction whose first statement claims the listing
        // while it is Active and not removed. The claim holds the row to the commit, and every
        // writer of the owner or the intent claims it first, so what is read after it cannot
        // change before the commit. A refusal rolls back; nothing is stored.
        Negotiation? negotiation = null;
        StartAnswer? answer = null;
        StartResult? refusal = null;
        var stored = await _unitOfWork.ExecuteAsync(
            async ct =>
            {
                // T16 (E3.4): a key's claim comes first, so a twin of this request waits on it.
                await DealIdempotency.ClaimAsync(key, ct);

                // T18 (NEG-9, task document §2.5): the caller's participant row is held (the hold
                // a new listing takes), then its starts of the last 24 hours are counted, so two
                // starts by one caller count one after the other. Then the listing's claim: the
                // order of a listing create (participant, then listing).
                if (await _participants.ClaimForNewListingAsync(sub, ct) != 1)
                {
                    // Deactivated or removed since its credential was checked.
                    refusal = StartResult.Unauthorized();
                    return false;
                }

                // T20 (E3.1, task document 2.7): under the verified-email rule, right after the
                // hold and before the daily start limit, a caller with no verified mark is refused.
                // A mark is never removed, so what is read here holds to the commit.
                if (verifiedEmailRule && !await _participants.HasVerifiedContactEmailAsync(sub, ct))
                {
                    refusal = StartResult.Forbidden(NegotiationEndpoints.VerifiedEmailNeededToStart);
                    return false;
                }

                if (await NegotiationEndpoints.StartLimitWaitAsync(_negotiations, sub, startsPerDay, DateTimeOffset.UtcNow, ct) is { } wait)
                {
                    refusal = StartResult.StartLimited(wait);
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
                    original = await _strategyCopies.HoldOriginalAsync(chosen, sub, ct);
                    if (original is null)
                    {
                        refusal = StartResult.NotFound(StrategyCopyEndpoints.StrategyNotFound);
                        return false;
                    }

                    var profileRow = readsProfile ? await _strategyDefaults.GetAsync(sub, ct) : null;
                    profile = profileRow?.Defaults;
                    profileVersion = profileRow?.Version ?? 0u;

                    // Found as for a listing, so a duration stays a duration until the negotiation's
                    // start time is known (task document 2.14, "The end time on the copy").
                    var (found, missing) = StrategyParameters.Resolve(given!, original.Defaults, profile ?? ParameterDefaults.None, StrategyTargetKind.Listing, requestedAt);
                    if (found is null)
                    {
                        refusal = StartResult.Invalid(new Dictionary<string, string[]>
                        {
                            { NegotiationEndpoints.StrategyParametersField, missing.ToArray() }
                        });
                        return false;
                    }

                    parameters = found;
                }

                if (await _artifacts.ClaimForNewNegotiationAsync(request.ArtifactId, ct) != 1)
                    return false;

                var listing = await _artifacts.GetOwnerAndIntentAsync(request.ArtifactId, ct);
                if (listing is null)
                {
                    // Not reached: the claim matched a row that is not removed, and holds it.
                    refusal = StartResult.Conflict(NegotiationEndpoints.ListingNotTakingNegotiations);
                    return false;
                }

                (negotiation, refusal) = await CheckStartAsync(
                    request, sub, listing, verifiedEmailRule, ct);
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
                    refusal = StartResult.Invalid(new Dictionary<string, string[]>
                    {
                        { NegotiationEndpoints.StrategyParametersField, [StrategyRules.LatestEndAtNotAfterNow] }
                    });
                    return false;
                }

                // T61 (task document 2.4): the intent was not checked in full, since the start would
                // have been refused a moment ago; it would not be now, so the caller asks again.
                if (check.NotAsked)
                {
                    refusal = StartResult.Conflict(EngineWriteConflictMiddleware.Message);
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
                        if (await _participants.GetVerifiedContactAsync(party, ct) is { } contact)
                            negotiation!.SetContact(party, contact);
                    }
                }

                await _negotiations.AddAsync(negotiation!, ct);

                // T62 (task document 2.2, 2.8): the seller's live copy on the listing, if there is
                // one, is copied onto the new negotiation for the seller's side, as stored, by the
                // engine (the policy is not asked: the caller is the buyer). Read with no lock of its
                // own: every writer of that copy takes the listing row first, which the claim above
                // holds, so it is one committed state. Made after every check, so the start's
                // answer and refusals never depend on it (4.3).
                var listingCopy = await _strategyCopies.GetLiveCopyAsync(listing.OwnerParticipantId, StrategyTargetKind.Listing, request.ArtifactId, ct);
                if (listingCopy is not null)
                    await _strategyCopies.AddAsync(AttachedStrategy.CopyAtStart(listingCopy, negotiation.Id, 0u, startedAt, startedAt), ct);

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
                    await _strategyCopies.AddAsync(AttachedStrategy.CopyOf(original, StrategyTargetKind.Negotiation, negotiation.Id, 0u, startedAt, onNegotiation), ct);

                    var (outcome, notSaved) = await StrategyCopyEndpoints.SaveToProfileAsync(
                        _strategyDefaults, sub, save, profile, profileVersion, parameters, startedAt, ct);
                    if (outcome == StrategyCopyEndpoints.ProfileSave.ParticipantInactive)
                    {
                        // Not reached while the participant row is held above; as an attach does.
                        refusal = StartResult.Unauthorized();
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
                var defaults = await _defaultCopies.GiveAsync(negotiation.Id, NegotiationTypes.Of(negotiation), withoutCopy, startedAt, ct);
                await _defaultCopies.AddStartGoalsAsync(negotiation.Id, sub, request.Goal, listing.OwnerParticipantId, startedAt, ct);

                _eventLog.Stage(EngineEvent.Record(
                    EngineEvent.NegotiationStarted, DateTimeOffset.UtcNow, sub, negotiationId: negotiation!.Id,
                    doorwayBotId: origin.DoorwayBotId));
                await _defaultCopies.StageParametersNeededAsync(defaults, ct);
                var response = NegotiationMapper.ToResponse<StartNegotiationResponse>(negotiation!, includeOffers: false);
                response.DefaultsNotSaved = defaultsNotSaved;
                answer = origin.BuildAnswer(
                    new StartAnswer(negotiation!, defaults, StatusCodes.Status201Created, response, $"/negotiations/{negotiation!.Id}"));
                DealIdempotency.Fill(key, answer.StatusCode, answer.Answer, answer.Location, negotiation.Id, null);
                return true;
            },
            cancellationToken);

        // T61 (2.7): a word the AI model proposed waits for the operator, whatever became of the start.
        await _proposals.KeepAsync(check);

        if (refusal is not null)
            return refusal;

        if (!stored)
        {
            // Row 8: the claim matched nothing. Rolled back, nothing stored. Read again: gone
            // is row 7; still there is 409, with no word about its status.
            return await _artifacts.ExistsAsync(request.ArtifactId, cancellationToken)
                ? StartResult.Conflict(NegotiationEndpoints.ListingNotTakingNegotiations)
                : StartResult.NotFound(NegotiationEndpoints.ArtifactNotFound);
        }

        return StartResult.Started(answer!);
    }

    /// <summary>
    /// T12 (spec §3.3, rule 4): rows 9 to 12, in the transaction, after the claim and the read
    /// of the listing's owner and intent. The owner is looked up first (row 10), then the
    /// factory applies the own-listing rule (row 9) and the intent rule (row 11), and the live
    /// check comes last (row 12). A caller who owns the listing is active, so row 10 never
    /// hides row 9. T20's verified-email refusal and T24's suspension are in row 10's one
    /// condition; T24's block is asked beside it. Returns the negotiation to store, or the refusal.
    /// </summary>
    private async Task<(Negotiation? Negotiation, StartResult? Refusal)> CheckStartAsync(
        CreateNegotiationRequest request,
        string callerSub,
        ListingOwnerAndIntent listing,
        bool verifiedEmailRule,
        CancellationToken cancellationToken)
    {
        // Row 10: the owner not found, removed, or suspended (T24, E6.7). The same body as row 8,
        // byte for byte: nothing tells the two apart. The listing is held by this start, and a
        // suspension holds the owner's listings too (T24 task document 3.5), so this read is after a
        // suspension that came first, and before one that comes later.
        // T20 (E3.1, task document 2.7): under the verified-email rule, an owner with no verified
        // mark too, in the same answer, so the caller learns nothing about the owner.
        var owner = await _participants.GetBySubAsync(listing.OwnerParticipantId, cancellationToken);
        if (owner is null || !owner.IsActive || (verifiedEmailRule && owner.ContactEmailVerifiedAt is null))
            return (null, StartResult.Conflict(NegotiationEndpoints.ListingNotTakingNegotiations));

        // T24 (E6.8, task document 3.9): beside row 10, the owner has blocked the caller: the same
        // answer again, so no answer says that there is a block. Only in this direction.
        if (await _blocks.IsBlockedAsync(listing.OwnerParticipantId, callerSub, cancellationToken))
            return (null, StartResult.Conflict(NegotiationEndpoints.ListingNotTakingNegotiations));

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
                StartRefusalKind.OwnListing => StartResult.Conflict(NegotiationEndpoints.OwnListing),
                StartRefusalKind.IntentsNotComplementary => StartResult.Invalid(
                    new Dictionary<string, string[]>
                    {
                        { NegotiationEndpoints.CallerIntentField, new[] { NegotiationEndpoints.IntentsNotComplementary(startRefusal.ListingIntent!, startRefusal.Partners) } }
                    }),
                _ => StartResult.Invalid(
                    new Dictionary<string, string[]>
                    {
                        { "errors", new[] { NegotiationEndpoints.EndsNotAfterStarts } }
                    })
            });
        }

        // Row 12, last: a live negotiation of the caller on the listing, whichever side
        // started it. "Now" is taken once, in UTC.
        var live = await _negotiations.FindLiveNegotiationAsync(
            request.ArtifactId, callerSub, DateTimeOffset.UtcNow, cancellationToken);
        if (live is { } liveId)
            return (null, StartResult.Conflict(NegotiationEndpoints.LiveNegotiationExists, liveId));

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
            errors["counterpartyParticipantId"] = new[] { NegotiationEndpoints.RetiredField };
        if (IsPresent(request.CounterpartyIntent))
            errors["counterpartyIntent"] = new[] { NegotiationEndpoints.RetiredField };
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
            intentErrors.Add(NegotiationEndpoints.CallerIntentRequired);
        }
        else
        {
            var trimmed = request.CallerIntent.Trim();
            if (trimmed.Contains('\0'))
                intentErrors.Add(NegotiationEndpoints.CallerIntentNullCharacter);
            if (trimmed.Length > NegotiationEndpoints.CallerIntentMaxLength)
                intentErrors.Add(NegotiationEndpoints.CallerIntentTooLong);
        }

        if (intentErrors.Count > 0)
            errors[NegotiationEndpoints.CallerIntentField] = intentErrors.ToArray();

        if (request.StartsAt.HasValue && request.EndsAt.HasValue && request.StartsAt.Value >= request.EndsAt.Value)
            errors["errors"] = new[] { NegotiationEndpoints.EndsNotAfterStarts };

        if (request.StrategyId is { } strategyId)
        {
            if (!Guid.TryParse(strategyId, out _))
                errors[NegotiationEndpoints.StrategyIdField] = new[] { StrategyCopyEndpoints.StrategyIdFault };
        }
        else if (request.StrategyParameters is not null || request.SaveAsMyDefaults is not null)
        {
            errors[NegotiationEndpoints.StrategyIdField] = new[] { NegotiationEndpoints.StrategyMembersNeedId };
        }

        var (given, parameterErrors) = StrategyParameters.CheckForm(StrategyMapper.ToInput(request.StrategyParameters), requestedAt);
        if (parameterErrors.Count > 0)
            errors[NegotiationEndpoints.StrategyParametersField] = parameterErrors.ToArray();

        // T63f (task document 3.3): goal, when sent, one of the seven codes.
        if (request.Goal is { } goal && !NegotiationGoals.All.Contains(goal, StringComparer.Ordinal))
            errors[NegotiationEndpoints.GoalField] = new[] { NegotiationGoalEndpoints.GoalNotInList };

        return (errors, given);
    }
}

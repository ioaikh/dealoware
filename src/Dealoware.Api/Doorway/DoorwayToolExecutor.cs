using System.Globalization;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Knowledge;
using Dealoware.Api.Negotiations;
using Dealoware.Api.Platform;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Search;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22 (task document 2.2, step 4; 2.3; 3.2): the assistant doorway's executor, in place of the
/// Stage C stub. Each tool finds its target as the caller may see it (404, no body, otherwise) and
/// answers fields built here, one value and one class each, named by path:
/// <list type="bullet">
/// <item><c>get_negotiation</c>: the party read of <c>GET /negotiations/{id}</c>, with
/// <see cref="ExpiryOnRead"/>;</item>
/// <item><c>list_negotiations</c> (T67, E5.11): the list of <c>GET /negotiations</c>
/// (<see cref="PartyNegotiationPages"/>), in pages;</item>
/// <item><c>get_strategy</c>: the copy that applies to the caller's side
/// (<see cref="IStrategyResolver.ForSideAsync"/>), never an original and never the other side's;</item>
/// <item><c>get_listing</c>: the caller's own listing as <c>GET /artifacts/{id}</c> shows it to its
/// owner, or a listing <c>GET /search/artifacts</c> would show the caller;</item>
/// <item><c>list_artifacts</c>: T11's one search function, <see cref="ListingSearch"/>;</item>
/// <item><c>get_profile</c>: the caller's safety allowance only (T22e2; 2.7, 3.2): the limit, the
/// day's count (this call included, the handler having taken it) and the next UTC midnight.</item>
/// <item><c>read_knowledge</c> (T47, its task document 2.5): the knowledge files
/// <see cref="KnowledgeAccess"/> lets the caller read, each text judged by the scrubber as its real
/// reader.</item>
/// </list>
/// <c>suggest_knowledge</c> is <see cref="DoorwayKnowledgeSuggestions"/>', and
/// <c>start_negotiation</c> <see cref="DoorwayStarts"/>'.
/// T22e2 (2.7): a read that names a negotiation (<c>get_negotiation</c>, <c>get_strategy</c>,
/// <c>read_knowledge</c> with one) takes the caller's side's daily counter once the negotiation is found as the caller may see it, so a
/// call on a negotiation the caller cannot see is 404 and not counted there.
/// No field holds a name, an email, a bot's name or any participant's sub, the caller's own
/// included: a participant is <c>you</c> or <c>other-party</c>, and a listing's owner is left out
/// (2.3, wall 1). T67 (E5.6): one field alone may hold an email, <c>dealContactEmail</c> of a
/// <c>get_negotiation</c> that asks for it (<see cref="DealContactAsync"/>). Text a user wrote is
/// answered as written (point M).
/// </summary>
public sealed class DoorwayToolExecutor : IToolExecutor
{
    /// <summary>At most this many offers in a <c>get_negotiation</c> answer, newest first (3.2).</summary>
    public const int OffersShown = DoorwayNegotiationFields.OffersShown;

    private readonly INegotiationRepository _negotiations;
    private readonly IArtifactRepository _artifacts;
    private readonly IStrategyResolver _strategies;
    private readonly ListingSearch _search;
    private readonly DealowareDbContext _db;
    private readonly DoorwayMoveRunner _moves;
    private readonly DoorwayLimits _limits;
    private readonly KnowledgeAccess _knowledge;
    private readonly DoorwayKnowledgeSuggestions _suggestions;
    private readonly DoorwayStarts _starts;
    private readonly PartyNegotiationPages _pages;
    private readonly PartyNegotiationAnswers _answers;
    private readonly IAcceptGrantRepository _acceptGrants;
    private readonly IParticipantRepository _participants;
    private readonly IFieldPolicy _fieldPolicy;
    private readonly PlatformSettings _platform;
    private readonly ILogger _logger;

    public DoorwayToolExecutor(
        INegotiationRepository negotiations,
        IArtifactRepository artifacts,
        IStrategyResolver strategies,
        ListingSearch search,
        DealowareDbContext db,
        DoorwayMoveRunner moves,
        DoorwayLimits limits,
        KnowledgeAccess knowledge,
        DoorwayKnowledgeSuggestions suggestions,
        DoorwayStarts starts,
        PartyNegotiationPages pages,
        PartyNegotiationAnswers answers,
        IAcceptGrantRepository acceptGrants,
        IParticipantRepository participants,
        IFieldPolicy fieldPolicy,
        PlatformSettings platform,
        ILoggerFactory loggerFactory)
    {
        _negotiations = negotiations;
        _artifacts = artifacts;
        _strategies = strategies;
        _search = search;
        _db = db;
        _moves = moves;
        _limits = limits;
        _knowledge = knowledge;
        _suggestions = suggestions;
        _starts = starts;
        _pages = pages;
        _answers = answers;
        _acceptGrants = acceptGrants;
        _participants = participants;
        _fieldPolicy = fieldPolicy;
        _platform = platform;
        _logger = loggerFactory.CreateLogger(AssistantEndpoints.DoorwayLogCategory);
    }

    public async Task<ToolResponse> ExecuteAsync(AgentTool tool, ToolInvocationRequest request)
    {
        // Only the doorway's handler calls the gateway with this executor, and it always names its
        // caller; anything else is a fault, answered with the gateway's fixed text.
        var caller = request.Caller ?? throw new InvalidOperationException("A doorway call names its caller.");
        var cancellationToken = CancellationToken.None;

        return tool.Name switch
        {
            DoorwayTools.GetProfile => await GetProfileAsync(tool.Name, caller, cancellationToken),
            DoorwayTools.GetNegotiation => await GetNegotiationAsync(tool.Name, caller, Parameters<NegotiationReadParameters>(request), cancellationToken),
            DoorwayTools.ListNegotiations => await ListNegotiationsAsync(tool.Name, caller, Parameters<NegotiationListParameters>(request), cancellationToken),
            DoorwayTools.StartNegotiation => await _starts.StartAsync(tool, caller, Parameters<StartParameters>(request), request.RequestKey, cancellationToken),
            DoorwayTools.GetStrategy => await GetStrategyAsync(tool.Name, caller, Parameters<NegotiationTarget>(request).NegotiationId, cancellationToken),
            DoorwayTools.GetListing => await GetListingAsync(tool.Name, caller, Parameters<ListingTarget>(request).ArtifactId, cancellationToken),
            DoorwayTools.ListArtifacts => await ListArtifactsAsync(tool.Name, caller, Parameters<SearchParameters>(request), cancellationToken),
            DoorwayTools.ReadKnowledge => await ReadKnowledgeAsync(tool.Name, caller, Parameters<KnowledgeReadParameters>(request), cancellationToken),
            DoorwayTools.SuggestKnowledge => await _suggestions.SuggestAsync(tool, caller, Parameters<KnowledgeSuggestionParameters>(request), request.RequestKey, cancellationToken),
            // T22e1 (2.2): the moves, through the shared move code with the guard.
            _ when DoorwayTools.IsMove(tool.Name) => await _moves.RunAsync(tool, caller, request.Parameters, request.RequestKey, cancellationToken),
            _ => throw new InvalidOperationException("The doorway has no such tool.")
        };
    }

    private static T Parameters<T>(ToolInvocationRequest request) where T : DoorwayParameters
        => request.Parameters as T ?? throw new InvalidOperationException("The call's parameters are not the tool's.");

    /// <summary>
    /// T22e2 (2.2, 2.7; 3.2): the caller's safety allowance and nothing else: <c>safetyLimit</c>
    /// (the setting), <c>safetyUsed</c> (the day's count, read by <c>PeekAsync</c>, which adds
    /// nothing: this call is in it once) and <c>safetyResetsAt</c> (the next UTC midnight).
    /// </summary>
    private async Task<ToolResponse> GetProfileAsync(string toolName, DoorwayCaller caller, CancellationToken cancellationToken)
    {
        DoorwayLimits.Allowance allowance;
        try
        {
            allowance = await _limits.AllowanceAsync(caller.ParticipantId, cancellationToken);
        }
        catch (Dealoware.Infrastructure.Speed.SpeedCounterUnavailableException)
        {
            return ToolResponse.Refused(toolName, DoorwayLimits.Unavailable);
        }

        return ToolResponse.Ok(toolName, new List<AgentContextField>
        {
            Field("safetyLimit", FieldClass.DoorwayFacts, allowance.Limit),
            Field("safetyUsed", FieldClass.DoorwayFacts, allowance.Used),
            Field("safetyResetsAt", FieldClass.DoorwayFacts, allowance.ResetsAt)
        });
    }

    /// <summary>T22e2 (2.7): the side's daily counter for a read on a negotiation; null when the call goes on.</summary>
    private async Task<ToolRefusal?> DailyAsync(Negotiation negotiation, DoorwayCaller caller, CancellationToken cancellationToken)
    {
        if (await _limits.TakeDailyAsync(negotiation, caller.Sub, cancellationToken) is not { } refused)
            return null;
        if (refused.Stop is { } stop)
            await _limits.TellDailyAsync(stop, cancellationToken);
        return refused.Refusal;
    }

    private async Task<ToolResponse> GetNegotiationAsync(
        string toolName, DoorwayCaller caller, NegotiationReadParameters sent, CancellationToken cancellationToken)
    {
        var id = sent.NegotiationId;
        var negotiation = await _negotiations.GetByIdForPartyAsync(id, caller.Sub, cancellationToken);
        if (negotiation is null)
            return ToolResponse.Refused(toolName, ToolRefusal.NotFound);

        if (await DailyAsync(negotiation, caller, cancellationToken) is { } limited)
            return ToolResponse.Refused(toolName, limited);

        // As GET /negotiations/{id}: a read ends a negotiation past its end time.
        negotiation = await ExpiryOnRead.ApplyOnReadAsync(
            negotiation, _db, ct => _negotiations.GetByIdForPartyAsync(id, caller.Sub, ct), cancellationToken);
        if (negotiation is null)
            return ToolResponse.Refused(toolName, ToolRefusal.NotFound);

        // T22f (2.6, 3.2): the caller's own waiting accept there, only while it waits.
        var waiting = await WaitingAcceptEndpoints.StillWaiting(_db)
            .Where(w => w.NegotiationId == negotiation.Id && w.ParticipantId == caller.ParticipantId)
            .OrderByDescending(w => w.CreatedAt)
            .Select(w => new { w.Id, w.OfferId })
            .FirstOrDefaultAsync(cancellationToken);

        // T22e1 (2.5, 2.8, 3.2): whether a stop applies to the caller's side, and whether its one
        // final move (an accept, a decline or a close) is still left.
        var side = DoorwayGuard.SideOf(negotiation, caller.Sub);
        var stopped = await _db.DoorwayStops.AsNoTracking()
            .AnyAsync(s => s.NegotiationId == negotiation.Id && (s.Side == side || s.Side == DoorwaySide.Both), cancellationToken);
        var finalMoveUsed = stopped && await _db.DoorwayFinalMoves.AsNoTracking()
            .AnyAsync(m => m.NegotiationId == negotiation.Id && m.Side == side, cancellationToken);

        var fields = DoorwayNegotiationFields.Of(negotiation, caller.Sub, new DoorwayNegotiationFields.OwnState(
            waiting is null ? null : (waiting.Id, waiting.OfferId),
            await OwnerRejectedAsync(caller, [negotiation.Id], cancellationToken),
            stopped,
            stopped && !finalMoveUsed));
        if (sent.IncludeContact && await DealContactAsync(negotiation, caller, cancellationToken) is { } contact)
            fields.Add(contact);
        return ToolResponse.Ok(toolName, fields);
    }

    /// <summary>T67: the offers in these negotiations whose accept the caller's owner refused; only that owner's own answers.</summary>
    private async Task<IReadOnlySet<Guid>> OwnerRejectedAsync(DoorwayCaller caller, IReadOnlyCollection<Guid> negotiationIds, CancellationToken cancellationToken)
        => (await _db.WaitingAccepts.AsNoTracking()
            .Where(w => negotiationIds.Contains(w.NegotiationId) && w.ParticipantId == caller.ParticipantId && w.Status == WaitingAccept.Rejected)
            .Select(w => w.OfferId)
            .ToListAsync(cancellationToken)).ToHashSet();

    /// <summary>
    /// T67 (E5.6): the contact email the other party gave in this negotiation, exactly when the
    /// caller's person would be given it (<see cref="ContactRelease"/>), and then only on a call the
    /// Platform signed, and to an assistant bot that made a move there or asked to accept there; null
    /// otherwise, with no word why. The log says that it was given, never the address.
    /// </summary>
    private async Task<AgentContextField?> DealContactAsync(Negotiation negotiation, DoorwayCaller caller, CancellationToken cancellationToken)
    {
        if (!caller.SignedByPlatform)
            return null;

        var tookPart = await _db.OfferHistory.AsNoTracking()
                           .AnyAsync(h => h.NegotiationId == negotiation.Id && h.DoorwayBotId == caller.BotId, cancellationToken)
                       || await _db.WaitingAccepts.AsNoTracking()
                           .AnyAsync(w => w.NegotiationId == negotiation.Id && w.BotId == caller.BotId, cancellationToken);
        if (!tookPart)
            return null;

        var released = await ContactRelease.ForNegotiationAsync(
            _acceptGrants, _negotiations, _participants, _fieldPolicy, negotiation.Id, caller.Sub, _platform.VerifiedEmailRuleApplies, cancellationToken);
        if (!released.Allowed || !released.Verified || string.IsNullOrEmpty(released.ContactEmail))
            return null;

        _logger.LogInformation("Doorway: the contact of a deal given to assistant bot {BotId}, negotiation {NegotiationId}", caller.BotId, negotiation.Id);
        return AgentContextField.Create(
            "dealContactEmail",
            FieldClass.DealContactEmail,
            released.ContactEmail,
            FieldResourceContext.ForAcceptedNegotiation(caller.Sub, negotiation.GetOtherParty(caller.Sub)!));
    }

    /// <summary>
    /// T67 (E5.11): the caller's negotiations, both sides', as <c>GET /negotiations</c> pages them.
    /// It names no negotiation, so no daily counter is taken; the safety limit counts it as every call.
    /// </summary>
    private async Task<ToolResponse> ListNegotiationsAsync(
        string toolName, DoorwayCaller caller, NegotiationListParameters sent, CancellationToken cancellationToken)
    {
        ToolResponse Refused(string text) => ToolResponse.Refused(toolName, ToolRefusal.WithText(StatusCodes.Status400BadRequest, text));

        if (!PartyNegotiationPages.TryStatus(string.IsNullOrWhiteSpace(sent.Status) ? null : sent.Status, out var status))
            return Refused(PartyNegotiationPages.BadStatus);
        var limit = sent.Limit ?? NegotiationsShown;
        if (limit is < 1 or > NegotiationsShown)
            return Refused(BadListLimit);
        PartyListPlace? after = null;
        if (!string.IsNullOrWhiteSpace(sent.Cursor) && !PartyList.TryPlace(sent.Cursor, out after))
            return Refused(PartyList.BadCursor);

        var page = await _pages.PageAsync(caller.Sub, status, limit, after, cancellationToken);
        var ids = page.Items.Select(n => n.Id).ToList();
        var waiting = (await WaitingAcceptEndpoints.StillWaiting(_db)
            .Where(w => ids.Contains(w.NegotiationId) && w.ParticipantId == caller.ParticipantId)
            .Select(w => w.NegotiationId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var ownerRejected = await OwnerRejectedAsync(caller, ids, cancellationToken);

        var fields = new List<AgentContextField>();
        var items = await _answers.ShortOfPageAsync(page.Items, caller.Sub, cancellationToken);
        for (var i = 0; i < items.Count; i++)
            fields.AddRange(ListedFields($"items.{i}.", items[i], caller.Sub, ownerRejected, waiting.Contains(items[i].Negotiation.Id)));
        fields.Add(Field("nextCursor", FieldClass.DoorwayFacts, page.NextCursor));
        return ToolResponse.Ok(toolName, fields);
    }

    /// <summary>T67: the most negotiations of one <c>list_negotiations</c> page, and how many when the call does not say.</summary>
    public const int NegotiationsShown = 50;

    public const string BadListLimit = "limit must be from 1 to 50.";

    private static IEnumerable<AgentContextField> ListedFields(
        string at, ShortNegotiation listed, string callerSub, IReadOnlySet<Guid> ownerRejected, bool acceptWaits)
    {
        var negotiation = listed.Negotiation;
        yield return Field(at + "negotiationId", FieldClass.OfferNegotiationId, negotiation.Id);
        yield return Field(at + "status", FieldClass.NegotiationStatus, negotiation.Status.ToString());
        yield return Field(at + "listingId", FieldClass.NegotiationArtifactId, negotiation.ArtifactId);
        yield return Field(at + "listingName", FieldClass.ArtifactName, listed.ListingName);
        yield return Field(at + "yourSide", FieldClass.DoorwayFacts, DoorwayNegotiationFields.SideOf(negotiation, callerSub));
        yield return Field(at + "yourIntent", FieldClass.ArtifactDescription, DoorwayNegotiationFields.IntentOf(negotiation, callerSub));
        yield return Field(at + "createdAt", FieldClass.EntityCreatedAt, negotiation.CreatedAt);
        yield return Field(at + "startsAt", FieldClass.EntityCreatedAt, negotiation.StartsAt);
        yield return Field(at + "endsAt", FieldClass.NegotiationEndsAt, negotiation.EndsAt);
        foreach (var (name, offer) in new[] { ("yourOpenOffer.", listed.MyOpenOffer), ("theirOpenOffer.", listed.TheirOpenOffer) })
        {
            if (offer is null)
                continue;
            yield return Field(at + name + "offerId", FieldClass.DoorwayFacts, offer.Id);
            yield return Field(at + name + "amount", FieldClass.OfferAmount, offer.Amount);
            yield return Field(at + name + "currency", FieldClass.OfferCurrency, offer.Currency);
            yield return Field(at + name + "createdAt", FieldClass.EntityCreatedAt, offer.CreatedAt);
            if (DoorwayNegotiationFields.IsRejectedByOwner(offer, callerSub, ownerRejected))
                yield return Field(at + name + "ownerRejected", FieldClass.DoorwayFacts, true);
        }

        if (listed.Agreed is { } agreed)
        {
            yield return Field(at + "agreed.amount", FieldClass.OfferAmount, agreed.Amount);
            yield return Field(at + "agreed.currency", FieldClass.OfferCurrency, agreed.Currency);
        }

        yield return Field(at + "acceptWaits", FieldClass.DoorwayFacts, acceptWaits);
    }

    private async Task<ToolResponse> GetStrategyAsync(string toolName, DoorwayCaller caller, Guid id, CancellationToken cancellationToken)
    {
        // A non-party gets 404, as for the negotiation itself.
        var negotiation = await _negotiations.GetByIdForPartyAsync(id, caller.Sub, cancellationToken);
        if (negotiation is null)
            return ToolResponse.Refused(toolName, ToolRefusal.NotFound);

        if (await DailyAsync(negotiation, caller, cancellationToken) is { } limited)
            return ToolResponse.Refused(toolName, limited);

        var applied = await _strategies.ForSideAsync(id, caller.Sub, cancellationToken);
        if (applied is null)
            return ToolResponse.Ok(toolName, Field("applies", FieldClass.DoorwayFacts, false));

        var copy = applied.Copy;
        var guardrails = copy.Guardrails;
        // The end time the guard judges (2.4): the copy's date, or for a listing copy that holds a
        // duration, the negotiation's start plus it.
        var latestEndAt = guardrails.LatestEndAt
            ?? (copy.EndsAfterMinutes is { } minutes ? StrategyRules.EndOf(negotiation.CreatedAt, minutes) : null);

        var fields = new List<AgentContextField>
        {
            Field("applies", FieldClass.DoorwayFacts, true),
            Field("from", FieldClass.StrategyAttachment, applied.From == StrategyTargetKind.Negotiation ? "negotiation" : "listing")
        };
        // T63d (task document 2.11, 2.14, 3.2): on a default copy, which default it was made from
        // (own or platform) and the type a platform default was chosen for (null for an own one).
        if (StrategyMapper.DefaultKindName(copy.DefaultKind) is { } kind)
        {
            fields.Add(Field("default", FieldClass.StrategyAttachment, kind));
            fields.Add(Field("defaultType", FieldClass.StrategyAttachment, copy.DefaultType));
        }

        fields.AddRange(
        [
            Field("name", FieldClass.StrategyBody, copy.Name),
            Field("strategyBody", FieldClass.StrategyBody, copy.StrategyBody),
            Field("guardrails.lowestValue", FieldClass.StrategyGuardrails, guardrails.LowestValue),
            Field("guardrails.highestValue", FieldClass.StrategyGuardrails, guardrails.HighestValue),
            Field("guardrails.currency", FieldClass.StrategyGuardrails, guardrails.Currency),
            Field("guardrails.maxRounds", FieldClass.StrategyGuardrails, guardrails.MaxRounds),
            Field("guardrails.latestEndAt", FieldClass.StrategyGuardrails, latestEndAt),
            Field("guardrails.acceptNeedsOwner", FieldClass.StrategyGuardrails, guardrails.AcceptNeedsOwner)
        ]);
        var terms = guardrails.AcceptedTerms.Entries;
        for (var i = 0; i < terms.Count; i++)
            fields.Add(Field($"guardrails.acceptedTerms.{i}", FieldClass.StrategyGuardrails, terms[i]));
        fields.Add(Field("guardrails.stricterAfterDeal", FieldClass.StrategyGuardrails, guardrails.StricterAfterDeal));
        fields.AddRange(DoorwayNegotiationFields.NotSet(copy));
        fields.Add(Field("version", FieldClass.StrategyAttachment, copy.Version));
        return ToolResponse.Ok(toolName, fields);
    }

    private async Task<ToolResponse> GetListingAsync(string toolName, DoorwayCaller caller, Guid id, CancellationToken cancellationToken)
    {
        // The caller's own listing, in any status, as GET /artifacts/{id} shows it to its owner.
        var own = await _artifacts.GetByIdForOwnerAsync(id, caller.Sub, cancellationToken);
        if (own is not null)
        {
            var fields = ListingFields(string.Empty, ArtifactMapper.ToDiscoverableResponse(own));
            fields.Add(Field("status", FieldClass.DoorwayFacts, own.Status.ToString()));
            return ToolResponse.Ok(toolName, fields);
        }

        // Else a listing search shows the caller, by T11's rules of who is shown; anything else 404.
        var shown = await _artifacts.LoadSearchPageAsync([id], caller.Sub, cancellationToken);
        var listing = shown.FirstOrDefault(a => a.Id == id);
        if (listing is null)
            return ToolResponse.Refused(toolName, ToolRefusal.NotFound);

        return ToolResponse.Ok(toolName, ListingFields(string.Empty, ArtifactMapper.ToDiscoverableResponse(listing)));
    }

    private async Task<ToolResponse> ListArtifactsAsync(string toolName, DoorwayCaller caller, SearchParameters parameters, CancellationToken cancellationToken)
    {
        var request = new ListingSearchRequest(
            Q: parameters.Q,
            Limit: parameters.Limit,
            Sort: parameters.Sort,
            Cursor: parameters.Cursor,
            Intent: parameters.Intent,
            Category: parameters.Category,
            State: parameters.State,
            City: parameters.City,
            Zip: parameters.Zip,
            ValueUnit: parameters.ValueUnit,
            ValueMin: parameters.ValueMin,
            ValueMax: parameters.ValueMax,
            TimeFrom: parameters.TimeFrom,
            TimeTo: parameters.TimeTo);

        var result = await _search.SearchAsync(caller.Sub, request, cancellationToken);
        switch (result.Outcome)
        {
            case ListingSearchOutcome.Refused:
                return ToolResponse.Refused(toolName, ToolRefusal.WithText(StatusCodes.Status400BadRequest, result.Error!));
            case ListingSearchOutcome.TimeLimitReached:
                // The search function has written its one Warning line (T11 spec §10.3).
                return ToolResponse.Refused(toolName, ToolRefusal.WithText(StatusCodes.Status422UnprocessableEntity, result.Error!));
        }

        var fields = new List<AgentContextField>();
        var items = ArtifactMapper.ToDiscoverableResponseList(result.Listings);
        for (var i = 0; i < items.Count; i++)
            fields.AddRange(ListingFields($"items.{i}.", items[i]));
        fields.Add(Field("nextCursor", FieldClass.DoorwayFacts, result.NextCursor));
        return ToolResponse.Ok(toolName, fields);
    }

    /// <summary>
    /// T47 (its task document 2.5): whole knowledge files, as their owners wrote them. With no
    /// member, the caller's own side's; with a negotiation, those and what a party may read of it,
    /// the daily counter and then the end time applied first, as <c>get_negotiation</c> does; with a
    /// listing, its files alone. Which files is <see cref="KnowledgeAccess"/>'s to say.
    /// </summary>
    private async Task<ToolResponse> ReadKnowledgeAsync(
        string toolName, DoorwayCaller caller, KnowledgeReadParameters parameters, CancellationToken cancellationToken)
    {
        var reader = new KnowledgeReader(caller.Sub, caller.ParticipantId);
        if (parameters.ArtifactId is { } listingId)
        {
            return await _knowledge.ListingForAssistantAsync(reader, listingId, cancellationToken) is { } files
                ? ToolResponse.Ok(toolName, KnowledgeFields(files))
                : ToolResponse.Refused(toolName, ToolRefusal.NotFound);
        }

        Negotiation? negotiation = null;
        if (parameters.NegotiationId is { } id)
        {
            negotiation = await _negotiations.GetByIdForPartyAsync(id, caller.Sub, cancellationToken);
            if (negotiation is null)
                return ToolResponse.Refused(toolName, ToolRefusal.NotFound);

            if (await DailyAsync(negotiation, caller, cancellationToken) is { } limited)
                return ToolResponse.Refused(toolName, limited);

            negotiation = await ExpiryOnRead.ApplyOnReadAsync(
                negotiation, _db, ct => _negotiations.GetByIdForPartyAsync(id, caller.Sub, ct), cancellationToken);
            if (negotiation is null)
                return ToolResponse.Refused(toolName, ToolRefusal.NotFound);
        }

        return ToolResponse.Ok(
            toolName, KnowledgeFields(await _knowledge.ForAssistantAsync(reader, caller.BotId, negotiation, cancellationToken)));
    }

    /// <summary>
    /// T47 (2.5, 3.2): the fields of the files picked for the caller: whose side, about what, for
    /// whom, the version for the own side alone, and the text when there is any. The text's class and
    /// context come from the stored row, never from <see cref="AssistantKnowledge.Own"/>: a private
    /// row of somebody else's, taken for the caller's by a mistake of the code, is stripped by the
    /// scrubber.
    /// </summary>
    internal static List<AgentContextField> KnowledgeFields(IReadOnlyList<AssistantKnowledge> files)
    {
        var fields = new List<AgentContextField>();
        for (var i = 0; i < files.Count; i++)
        {
            var (own, subject, audience, read) = files[i];
            var at = $"files.{i}.";
            fields.Add(Field(at + "whose", FieldClass.DoorwayFacts, own ? "you" : "other-party"));
            fields.Add(Field(at + "subject", FieldClass.DoorwayFacts, subject));
            fields.Add(Field(at + "audience", FieldClass.DoorwayFacts, audience));
            if (own)
                fields.Add(Field(at + "version", FieldClass.DoorwayFacts, (read?.File.Version ?? 0).ToString(CultureInfo.InvariantCulture)));
            if (read is { File.Body.Length: > 0 })
                fields.Add(AgentContextField.Create(at + "text", read.FieldClass, read.File.Body, read.Context));
        }

        return fields;
    }

    /// <summary>
    /// A listing at the doorway (3.2's table): the members of a search item under their own
    /// names, each path with one class. Never the owner.
    /// </summary>
    internal static List<AgentContextField> ListingFields(string prefix, DiscoverableArtifactResponse listing)
    {
        var fields = new List<AgentContextField> { Field(prefix + "id", FieldClass.DoorwayFacts, listing.Id) };

        for (var n = 0; n < listing.Entities.Count; n++)
        {
            var entity = listing.Entities[n];
            var at = $"{prefix}entities.{n}.";
            fields.Add(Field(at + "name", FieldClass.ArtifactName, entity.Name));
            fields.Add(Field(at + "description", FieldClass.ArtifactDescription, entity.Description));
            for (var m = 0; m < entity.Properties.Count; m++)
            {
                var property = entity.Properties[m];
                fields.Add(Field($"{at}properties.{m}.name", FieldClass.ArtifactDescription, property.Name));
                fields.Add(Field($"{at}properties.{m}.type", FieldClass.ArtifactDescription, property.Type));
                fields.Add(Field($"{at}properties.{m}.value", FieldClass.ArtifactDescription, property.Value));
            }

            for (var m = 0; m < entity.Facts.Count; m++)
                fields.Add(Field($"{at}facts.{m}", FieldClass.ArtifactDescription, entity.Facts[m]));
        }

        // A listing's intent is text its owner wrote (3.2).
        fields.Add(Field(prefix + "intent", FieldClass.ArtifactDescription, listing.Intent));

        for (var n = 0; n < listing.Values.Count; n++)
        {
            fields.Add(Field($"{prefix}values.{n}.amount", FieldClass.DoorwayFacts, listing.Values[n].Amount));
            fields.Add(Field($"{prefix}values.{n}.currency", FieldClass.ArtifactDescription, listing.Values[n].Currency));
        }

        for (var n = 0; n < listing.Locations.Count; n++)
            fields.Add(Field($"{prefix}locations.{n}", FieldClass.ArtifactDescription, listing.Locations[n]));

        for (var n = 0; n < listing.TimePeriods.Count; n++)
        {
            fields.Add(Field($"{prefix}timePeriods.{n}.start", FieldClass.DoorwayFacts, listing.TimePeriods[n].Start));
            fields.Add(Field($"{prefix}timePeriods.{n}.end", FieldClass.DoorwayFacts, listing.TimePeriods[n].End));
        }

        fields.Add(Field(prefix + "createdAt", FieldClass.EntityCreatedAt, listing.CreatedAt));
        return fields;
    }

    private static AgentContextField Field(string name, FieldClass fieldClass, object? value)
        => AgentContextField.Create(name, fieldClass, value);
}

/// <summary>T22 (task document 2.2): the names of the doorway's tools, as the list holds them.</summary>
public static class DoorwayTools
{
    public const string GetProfile = "get_profile";
    public const string GetNegotiation = "get_negotiation";
    public const string GetStrategy = "get_strategy";
    /// <summary>T67 (E5.11).</summary>
    public const string ListNegotiations = "list_negotiations";
    public const string GetListing = "get_listing";
    public const string ListArtifacts = "list_artifacts";

    /// <summary>T67 (E5.11): the start, which changes something but is no move of a negotiation.</summary>
    public const string StartNegotiation = "start_negotiation";

    // T22e1 (task document 2.2): the moves; T22f: the accept.
    public const string CreateOffer = "create_offer";
    public const string CounterOffer = "counter_offer";
    public const string AcceptOffer = "accept_offer";
    public const string DeclineOffer = "decline_offer";
    public const string WithdrawOffer = "withdraw_offer";
    public const string CloseNegotiation = "close_negotiation";

    // T47 (its task document 2.5): the knowledge tools.
    public const string ReadKnowledge = "read_knowledge";
    public const string SuggestKnowledge = "suggest_knowledge";

    /// <summary>T22e1: a negotiation move, which the guard judges (2.4).</summary>
    public static bool IsMove(string toolName)
        => toolName is CreateOffer or CounterOffer or AcceptOffer or DeclineOffer or WithdrawOffer or CloseNegotiation;

    /// <summary>
    /// A tool that changes something, which takes T16's request key (3.3): the moves, from T47
    /// <c>suggest_knowledge</c> and from T67 <c>start_negotiation</c>, which are no moves. A read
    /// ignores the key.
    /// </summary>
    public static bool TakesRequestKey(string toolName) => IsMove(toolName) || toolName is SuggestKnowledge or StartNegotiation;
}

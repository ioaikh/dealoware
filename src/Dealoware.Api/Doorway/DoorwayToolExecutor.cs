using System.Globalization;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Knowledge;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.Artifacts.Mapping;
using Dealoware.Application.Search;
using Dealoware.Application.Strategies.Mapping;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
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
/// <c>suggest_knowledge</c> is <see cref="DoorwayKnowledgeSuggestions"/>'.
/// T22e2 (2.7): a read that names a negotiation (<c>get_negotiation</c>, <c>get_strategy</c>,
/// <c>read_knowledge</c> with one) takes the caller's side's daily counter once the negotiation is found as the caller may see it, so a
/// call on a negotiation the caller cannot see is 404 and not counted there.
/// No field holds a name, an email, a bot's name or any participant's sub, the caller's own
/// included: a participant is <c>you</c> or <c>other-party</c>, and a listing's owner is left out
/// (2.3, wall 1). Text a user wrote is answered as written (point M).
/// </summary>
public sealed class DoorwayToolExecutor : IToolExecutor
{
    /// <summary>At most this many offers in a <c>get_negotiation</c> answer, newest first (3.2).</summary>
    public const int OffersShown = 50;

    private readonly INegotiationRepository _negotiations;
    private readonly IArtifactRepository _artifacts;
    private readonly IStrategyResolver _strategies;
    private readonly ListingSearch _search;
    private readonly DealowareDbContext _db;
    private readonly DoorwayMoveRunner _moves;
    private readonly DoorwayLimits _limits;
    private readonly KnowledgeAccess _knowledge;
    private readonly DoorwayKnowledgeSuggestions _suggestions;

    public DoorwayToolExecutor(
        INegotiationRepository negotiations,
        IArtifactRepository artifacts,
        IStrategyResolver strategies,
        ListingSearch search,
        DealowareDbContext db,
        DoorwayMoveRunner moves,
        DoorwayLimits limits,
        KnowledgeAccess knowledge,
        DoorwayKnowledgeSuggestions suggestions)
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
            DoorwayTools.GetNegotiation => await GetNegotiationAsync(tool.Name, caller, Parameters<NegotiationTarget>(request).NegotiationId, cancellationToken),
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

    private async Task<ToolResponse> GetNegotiationAsync(string toolName, DoorwayCaller caller, Guid id, CancellationToken cancellationToken)
    {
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

        var fields = new List<AgentContextField>
        {
            Field("negotiationId", FieldClass.OfferNegotiationId, negotiation.Id),
            Field("status", FieldClass.NegotiationStatus, negotiation.Status.ToString()),
            Field("startsAt", FieldClass.EntityCreatedAt, negotiation.StartsAt),
            Field("endsAt", FieldClass.NegotiationEndsAt, negotiation.EndsAt),
            Field("listingId", FieldClass.NegotiationArtifactId, negotiation.ArtifactId),
            // T62's words: the listing's owner (party B) sells, the party who started buys.
            Field("yourSide", FieldClass.DoorwayFacts, negotiation.PartyBParticipantId == caller.Sub ? "seller" : "buyer")
        };

        var offers = negotiation.Offers
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();
        for (var i = 0; i < Math.Min(offers.Count, OffersShown); i++)
        {
            var offer = offers[i];
            var at = $"offers.{i}.";
            fields.Add(Field(at + "offerId", FieldClass.DoorwayFacts, offer.Id));
            fields.Add(Field(at + "from", FieldClass.DoorwayFacts, offer.FromParticipantId == caller.Sub ? "you" : "other-party"));
            fields.Add(Field(at + "amount", FieldClass.OfferAmount, offer.Amount));
            fields.Add(Field(at + "currency", FieldClass.OfferCurrency, offer.Currency));
            fields.Add(Field(at + "terms", FieldClass.OfferTerms, offer.Terms));
            fields.Add(Field(at + "status", FieldClass.OfferStatus, offer.Status.ToString()));
            fields.Add(Field(at + "createdAt", FieldClass.EntityCreatedAt, offer.CreatedAt));
        }

        fields.Add(Field("offersMore", FieldClass.DoorwayFacts, offers.Count > OffersShown));

        // T22f (2.6, 3.2): the caller's own waiting accept there, only while it waits.
        var waiting = await WaitingAcceptEndpoints.StillWaiting(_db)
            .Where(w => w.NegotiationId == negotiation.Id && w.ParticipantId == caller.ParticipantId)
            .OrderByDescending(w => w.CreatedAt)
            .Select(w => new { w.Id, w.OfferId })
            .FirstOrDefaultAsync(cancellationToken);
        if (waiting is not null)
        {
            fields.Add(Field("waitingAccept.id", FieldClass.DoorwayFacts, waiting.Id));
            fields.Add(Field("waitingAccept.offerId", FieldClass.DoorwayFacts, waiting.OfferId));
        }

        // T22e1 (2.5, 2.8, 3.2): whether a stop applies to the caller's side, and whether its one
        // final move (an accept, a decline or a close) is still left.
        var side = DoorwayGuard.SideOf(negotiation, caller.Sub);
        var stopped = await _db.DoorwayStops.AsNoTracking()
            .AnyAsync(s => s.NegotiationId == negotiation.Id && (s.Side == side || s.Side == DoorwaySide.Both), cancellationToken);
        var finalMoveUsed = stopped && await _db.DoorwayFinalMoves.AsNoTracking()
            .AnyAsync(m => m.NegotiationId == negotiation.Id && m.Side == side, cancellationToken);
        fields.Add(Field("assistantStopped", FieldClass.DoorwayFacts, stopped));
        fields.Add(Field("finalMoveLeft", FieldClass.DoorwayFacts, stopped && !finalMoveUsed));
        return ToolResponse.Ok(toolName, fields);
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
        // T63d (task document 2.8, 2.14): the parameters the side's owner has not set yet, by name,
        // as the copy's answer names them; none on every other copy.
        var notSet = StrategyParameters.NotSetNamesOf(copy.NotSetInForce);
        for (var i = 0; i < notSet.Count; i++)
            fields.Add(Field($"guardrails.notSet.{i}", FieldClass.StrategyGuardrails, notSet[i]));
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
    public const string GetListing = "get_listing";
    public const string ListArtifacts = "list_artifacts";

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
    /// A tool that changes something, which takes T16's request key (3.3): the moves and, from T47,
    /// <c>suggest_knowledge</c>, which is no move. A read ignores the key.
    /// </summary>
    public static bool TakesRequestKey(string toolName) => IsMove(toolName) || toolName == SuggestKnowledge;
}

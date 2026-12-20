using System.Globalization;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Application.Search;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Assistant;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Strategies;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dealoware.Api.Assistant;

/// <summary>
/// T22 (E5.3 to E5.7, E6.4): the doorway runs the same writes as the public API,
/// after the guardrails, and never returns a name or a contact email.
/// </summary>
public sealed class DoorwayToolExecutor : IToolExecutor
{
    public const string EveryAcceptWaitsKey = "every-accept-waits";
    public const string ActionsPerDayKey = "doorway-actions-per-day";
    public const string RoundLimitKey = "doorway-round-limit";
    public const int ActionsPerDayDefault = 100;
    public const int RoundLimitDefault = 20;

    private readonly DealowareDbContext _db;
    private readonly INegotiationRepository _negotiations;
    private readonly IOfferRepository _offers;
    private readonly IArtifactRepository _artifacts;
    private readonly IStrategyRepository _strategies;
    private readonly IEngineSettingRepository _settings;
    private readonly IEngineUnitOfWork _unit;
    private readonly ISpeedGate _speeds;
    private readonly ListingSearch _search;
    private readonly IListingReservationRepository _reservations;
    private readonly IAcceptGrantRepository _grants;
    private readonly IAfterDealRule _afterDeal;
    private readonly IParticipantRepository _participants;
    private readonly IConfiguration _configuration;
    private readonly Dealoware.Domain.FieldChecks.IFieldCheck _fields;

    public DoorwayToolExecutor(
        DealowareDbContext db,
        INegotiationRepository negotiations,
        IOfferRepository offers,
        IArtifactRepository artifacts,
        IStrategyRepository strategies,
        IEngineSettingRepository settings,
        IEngineUnitOfWork unit,
        ISpeedGate speeds,
        ListingSearch search,
        IListingReservationRepository reservations,
        IAcceptGrantRepository grants,
        IAfterDealRule afterDeal,
        IParticipantRepository participants,
        IConfiguration configuration,
        Dealoware.Domain.FieldChecks.IFieldCheck fields)
    {
        _db = db;
        _negotiations = negotiations;
        _offers = offers;
        _artifacts = artifacts;
        _strategies = strategies;
        _settings = settings;
        _unit = unit;
        _speeds = speeds;
        _search = search;
        _reservations = reservations;
        _grants = grants;
        _afterDeal = afterDeal;
        _participants = participants;
        _configuration = configuration;
        _fields = fields;
    }

    public async Task<ToolResponse> ExecuteAsync(AgentTool tool, ToolInvocationRequest request)
    {
        var sub = request.Principal.Sub;
        if (string.IsNullOrWhiteSpace(sub))
            return ToolResponse.Error(tool.Name, "Sign-in is required.");

        var actions = await ReadIntAsync(ActionsPerDayKey, ActionsPerDayDefault);
        var pace = await _speeds.TakeDoorwayAsync(sub, actions);
        if (!pace.Allowed)
            return ToolResponse.Denied(tool.Name, "The doorway limit for this period is used.");

        return tool.Name.ToLowerInvariant() switch
        {
            "get_profile" => Ok(tool.Name, Field("sub", FieldClass.NegotiationPartyA, sub)),
            "get_negotiation" => await ReadNegotiationAsync(tool.Name, sub, request),
            "get_listing" => await ReadListingAsync(tool.Name, sub, request),
            "search" or "list_artifacts" => await SearchAsync(tool.Name, sub, request),
            "get_strategy" => await ReadStrategyAsync(tool.Name, sub, request),
            "create_offer" => await PlaceAsync(tool.Name, sub, request),
            "counter_offer" => await CounterAsync(tool.Name, sub, request),
            "decline_offer" => await DeclineAsync(tool.Name, sub, request),
            "accept_offer" => await AcceptAsync(tool.Name, sub, request),
            "close_negotiation" => await CloseAsync(tool.Name, sub, request),
            "read_knowledge" => await ReadKnowledgeAsync(tool.Name, sub, request),
            "suggest_knowledge" => await SuggestKnowledgeAsync(tool.Name, sub, request),
            _ => ToolResponse.Error(tool.Name, "Unknown tool")
        };
    }

    private async Task<ToolResponse> ReadNegotiationAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "negotiationId") is not { } id)
            return ToolResponse.Error(tool, "negotiationId is required.");
        var negotiation = await _negotiations.GetByIdForPartyAsync(id, sub);
        if (negotiation is null)
            return ToolResponse.Denied(tool, "Not found.");
        var fields = new List<AgentContextField>
        {
            Field("id", FieldClass.OfferNegotiationId, negotiation.Id),
            Field("status", FieldClass.NegotiationStatus, negotiation.Status.ToString()),
            Field("artifactId", FieldClass.NegotiationArtifactId, negotiation.ArtifactId)
        };
        foreach (var offer in negotiation.Offers.OrderBy(o => o.CreatedAt))
        {
            fields.Add(Field("offerId", FieldClass.OfferNegotiationId, offer.Id));
            fields.Add(Field("offerStatus", FieldClass.OfferStatus, offer.Status.ToString()));
            fields.Add(Field("amount", FieldClass.OfferAmount, offer.Amount));
            fields.Add(Field("currency", FieldClass.OfferCurrency, offer.Currency));
            fields.Add(Field("terms", FieldClass.OfferTerms, offer.Terms));
        }
        return Ok(tool, fields);
    }

    private async Task<ToolResponse> ReadListingAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "artifactId") is not { } id)
            return ToolResponse.Error(tool, "artifactId is required.");
        var listing = await _artifacts.GetByIdAsync(id);
        if (listing is null || (listing.OwnerParticipantId != sub && listing.Status != ListingStatus.Active))
            return ToolResponse.Denied(tool, "Not found.");
        var name = listing.Entities.FirstOrDefault()?.Name;
        return Ok(tool,
            Field("id", FieldClass.NegotiationArtifactId, listing.Id),
            Field("name", FieldClass.ArtifactName, name),
            Field("status", FieldClass.NegotiationStatus, listing.Status.ToString()),
            Field("intent", FieldClass.ArtifactDescription, listing.Intent));
    }

    private async Task<ToolResponse> SearchAsync(string tool, string sub, ToolInvocationRequest request)
    {
        var q = Text(request, "q");
        if (string.IsNullOrWhiteSpace(q))
            return ToolResponse.Error(tool, "q is required.");
        var result = await _search.SearchAsync(sub, new ListingSearchRequest(q, 20), CancellationToken.None);
        var fields = new List<AgentContextField>();
        foreach (var listing in result.Listings)
        {
            fields.Add(Field("id", FieldClass.NegotiationArtifactId, listing.Id));
            fields.Add(Field("name", FieldClass.ArtifactName, listing.Entities.FirstOrDefault()?.Name));
        }
        return Ok(tool, fields);
    }

    private async Task<ToolResponse> ReadStrategyAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "strategyId") is not { } id)
            return ToolResponse.Error(tool, "strategyId is required.");
        var strategy = await _strategies.GetByIdForOwnerAsync(id, sub);
        if (strategy is null)
            return ToolResponse.Denied(tool, "Not found.");
        return Ok(tool,
            Field("strategyBody", FieldClass.StrategyBody, strategy.StrategyBody),
            Field("lowestValue", FieldClass.OfferAmount, strategy.LowestValue),
            Field("highestValue", FieldClass.OfferAmount, strategy.HighestValue),
            Field("valueCurrency", FieldClass.OfferCurrency, strategy.ValueCurrency),
            Field("acceptNeedsOwner", FieldClass.NegotiationStatus, strategy.NeedsOwnerToAccept));
    }

    private async Task<ToolResponse> PlaceAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "negotiationId") is not { } id)
            return ToolResponse.Error(tool, "negotiationId is required.");
        var negotiation = await _negotiations.GetByIdForPartyAsync(id, sub);
        if (negotiation is null || negotiation.Status != NegotiationStatus.Open)
            return ToolResponse.Denied(tool, "The negotiation is not open.");
        var amount = Money(request, "amount");
        var currency = Text(request, "currency");
        var terms = Text(request, "terms");
        if (await GuardAsync(sub, negotiation, amount, currency) is { } reason)
            return ToolResponse.Denied(tool, reason);
        var version = await _artifacts.GetContentVersionAsync(negotiation.ArtifactId);
        var termsCheck = await _fields.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Terms, terms);
        if (!termsCheck.IsAllowed)
            return ToolResponse.Denied(tool, termsCheck.Reason ?? "The terms were refused.");
        var (offer, errors) = Offer.Create(negotiation.Id, sub, negotiation.GetOtherParty(sub)!, amount, currency, terms, version);
        if (errors.Count > 0)
            return ToolResponse.Denied(tool, errors[0]);
        var placed = await _unit.ExecuteAsync(async ct =>
        {
            await ListingClaims.ForOfferAsync(_artifacts, negotiation.ArtifactId, version, ct);
            var now = DateTimeOffset.UtcNow;
            if (await _negotiations.ClaimOpenAsync(negotiation.Id, now, ct) != 1)
                return false;
            await _offers.AddAsync(offer!, ct);
            _offers.HoldOpenSlot(OfferOpenSlot.Hold(offer!.NegotiationId, offer.FromParticipantId, offer.Id, now));
            _offers.StageHistory(offer, "placed", sub, now);
            _negotiations.StageEvent("offer-placed", now, sub, offer.NegotiationId, offer.Id, negotiation.ArtifactId);
            _db.DoorwayMoves.Add(DoorwayMove.Record(negotiation.Id, sub, amount, currency, now));
            return true;
        });
        return placed
            ? Ok(tool, Field("offerId", FieldClass.OfferNegotiationId, offer!.Id), Field("status", FieldClass.OfferStatus, "Open"))
            : ToolResponse.Denied(tool, "The offer was not placed.");
    }

    private async Task<ToolResponse> CounterAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "offerId") is not { } id)
            return ToolResponse.Error(tool, "offerId is required.");
        var offer = await _offers.GetByIdForPartyAsync(id, sub);
        if (offer is null || offer.Status != OfferStatus.Open || offer.ToParticipantId != sub)
            return ToolResponse.Denied(tool, "The offer is not open for you.");
        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub);
        if (negotiation is null || negotiation.Status != NegotiationStatus.Open)
            return ToolResponse.Denied(tool, "The negotiation is not open.");
        var amount = Money(request, "amount");
        var currency = Text(request, "currency");
        var terms = Text(request, "terms");
        if (await GuardAsync(sub, negotiation, amount, currency) is { } reason)
            return ToolResponse.Denied(tool, reason);
        var version = await _artifacts.GetContentVersionAsync(negotiation.ArtifactId);
        var termsCheck = await _fields.JudgeAsync(Dealoware.Domain.FieldChecks.FieldCheck.Terms, terms);
        if (!termsCheck.IsAllowed)
            return ToolResponse.Denied(tool, termsCheck.Reason ?? "The terms were refused.");
        var (counter, errors) = Offer.Create(negotiation.Id, sub, offer.FromParticipantId, amount, currency, terms, version);
        if (errors.Count > 0)
            return ToolResponse.Denied(tool, errors[0]);
        var original = offer.Version;
        var countered = await _unit.ExecuteAsync(async ct =>
        {
            await ListingClaims.ForOfferAsync(_artifacts, negotiation.ArtifactId, version, ct);
            var now = DateTimeOffset.UtcNow;
            if (await _negotiations.ClaimOpenAsync(negotiation.Id, now, ct) != 1
                || await _offers.MoveOpenOfferAsync(id, original, OfferStatus.Superseded, now, ct, sub) != 1)
                return false;
            await _offers.AddAsync(counter!, ct);
            _offers.HoldOpenSlot(OfferOpenSlot.Hold(counter!.NegotiationId, counter.FromParticipantId, counter.Id, now));
            _offers.StageHistory(counter, "countered", sub, now);
            _db.DoorwayMoves.Add(DoorwayMove.Record(negotiation.Id, sub, amount, currency, now));
            return true;
        });
        return countered
            ? Ok(tool, Field("offerId", FieldClass.OfferNegotiationId, counter!.Id), Field("status", FieldClass.OfferStatus, "Open"))
            : ToolResponse.Denied(tool, "The counter was not placed.");
    }

    private async Task<ToolResponse> DeclineAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "offerId") is not { } id)
            return ToolResponse.Error(tool, "offerId is required.");
        var offer = await _offers.GetByIdForPartyAsync(id, sub);
        if (offer is null || offer.ToParticipantId != sub || offer.Status != OfferStatus.Open)
            return ToolResponse.Denied(tool, "The offer is not open for you.");
        var version = offer.Version;
        var negotiationId = offer.NegotiationId;
        var declined = await _unit.ExecuteAsync(async ct =>
        {
            var now = DateTimeOffset.UtcNow;
            if (await _negotiations.ClaimOpenAsync(negotiationId, now, ct) != 1)
                return false;
            return await _offers.MoveOpenOfferAsync(id, version, OfferStatus.Declined, now, ct, sub) == 1;
        });
        return declined
            ? Ok(tool, Field("status", FieldClass.OfferStatus, "Declined"))
            : ToolResponse.Denied(tool, "The offer was not declined.");
    }

    private async Task<ToolResponse> AcceptAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "offerId") is not { } id)
            return ToolResponse.Error(tool, "offerId is required.");
        var offer = await _offers.GetByIdForPartyAsync(id, sub);
        if (offer is null || offer.ToParticipantId != sub || offer.Status != OfferStatus.Open)
            return ToolResponse.Denied(tool, "The offer is not open for you.");
        var negotiation = await _negotiations.GetByIdForPartyAsync(offer.NegotiationId, sub);
        if (negotiation is null || negotiation.Status != NegotiationStatus.Open)
            return ToolResponse.Denied(tool, "The negotiation is not open.");
        if (await GuardAsync(sub, negotiation, offer.Amount, offer.Currency) is { } reason)
            return ToolResponse.Denied(tool, reason);

        var strategy = await StrategyForAsync(sub, negotiation);
        var setting = await _settings.GetValueAsync(EveryAcceptWaitsKey);
        var waits = setting is null || !OpenSignUp.IsOff(setting);
        var needsOwner = strategy?.NeedsOwnerToAccept ?? false;
        var termsWait = TermsWait(strategy, offer.Terms);
        if (waits || needsOwner || termsWait)
        {
            var existing = await _db.WaitingAccepts.FirstOrDefaultAsync(w => w.OfferId == offer.Id && w.Status == "pending");
            if (existing is null)
            {
                existing = WaitingAccept.Record(offer.Id, negotiation.Id, sub, DateTimeOffset.UtcNow);
                _db.WaitingAccepts.Add(existing);
                _negotiations.StageEvent("approval-needed", DateTimeOffset.UtcNow, sub, negotiation.Id, offer.Id, negotiation.ArtifactId);
                await _db.SaveChangesAsync();
            }
            return Ok(tool,
                Field("waitingId", FieldClass.OfferNegotiationId, existing.Id),
                Field("status", FieldClass.OfferStatus, "waiting"));
        }

        var requireVerified = !await OpenSignUp.IsOnAsync(
            _configuration[OpenSignUp.ConfigKey], ct => _settings.GetValueAsync(OpenSignUp.Key, ct));
        var (agreed, refusal) = await OfferEndpoints.RunAcceptTransactionAsync(
            sub, negotiation.Id, negotiation.Version, offer.Id, offer.Version, negotiation.ArtifactId,
            negotiation.PartyAParticipantId, negotiation.PartyBParticipantId, offer.FromParticipantId,
            offer.Amount, offer.Currency, offer.Terms, requireVerified,
            _artifacts, _negotiations, _offers, _reservations, _grants, _participants, _afterDeal, _unit, CancellationToken.None);
        return agreed
            ? Ok(tool, Field("status", FieldClass.OfferStatus, "accepted"))
            : ToolResponse.Denied(tool, refusal ?? "The offer was not accepted.");
    }

    private async Task<ToolResponse> CloseAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "negotiationId") is not { } id)
            return ToolResponse.Error(tool, "negotiationId is required.");
        var negotiation = await _negotiations.GetByIdForPartyAsync(id, sub);
        if (negotiation is null || negotiation.Status is not (NegotiationStatus.Open or NegotiationStatus.Paused))
            return ToolResponse.Denied(tool, "The negotiation cannot be closed.");
        var status = negotiation.Status;
        var version = negotiation.Version;
        var closed = await _unit.ExecuteAsync(async ct =>
        {
            var now = DateTimeOffset.UtcNow;
            if (await _negotiations.CloseAsync(id, status, version, now, ct) != 1)
                return false;
            await _offers.CancelOpenOffersOfNegotiationsAsync([id], null, now, ct, sub);
            _negotiations.StageEvent("negotiation-closed", now, sub, id);
            return true;
        });
        return closed
            ? Ok(tool, Field("status", FieldClass.NegotiationStatus, "Closed"))
            : ToolResponse.Denied(tool, "The negotiation was not closed.");
    }

    private async Task<ToolResponse> ReadKnowledgeAsync(string tool, string sub, ToolInvocationRequest request)
    {
        if (GuidOf(request, "negotiationId") is { } negotiationId)
        {
            var negotiation = await _negotiations.GetByIdForPartyAsync(negotiationId, sub);
            if (negotiation is null)
                return ToolResponse.Denied(tool, "Not found.");
            var other = negotiation.GetOtherParty(sub);
            var fields = new List<AgentContextField>();
            Add(fields, "ownPublic", FieldClass.KnowledgePublic, await KnowledgeEndpoints.PublicBodyAsync(_db, KnowledgeFile.Participant, sub));
            Add(fields, "ownPrivate", FieldClass.KnowledgePrivate, await KnowledgeEndpoints.PrivateBodyAsync(_db, KnowledgeFile.Participant, sub));
            if (other is not null)
                Add(fields, "otherPublic", FieldClass.KnowledgePublic, await KnowledgeEndpoints.PublicBodyAsync(_db, KnowledgeFile.Participant, other));
            Add(fields, "listingPublic", FieldClass.KnowledgePublic, await KnowledgeEndpoints.PublicBodyAsync(_db, KnowledgeFile.Listing, negotiation.ArtifactId.ToString()));
            return Ok(tool, fields);
        }

        if (GuidOf(request, "artifactId") is { } artifactId)
        {
            var listing = await _artifacts.GetByIdAsync(artifactId);
            if (listing is null)
                return ToolResponse.Denied(tool, "Not found.");
            var fields = new List<AgentContextField>();
            if (listing.OwnerParticipantId == sub)
            {
                Add(fields, "public", FieldClass.KnowledgePublic, await KnowledgeEndpoints.PublicBodyAsync(_db, KnowledgeFile.Listing, artifactId.ToString()));
                Add(fields, "private", FieldClass.KnowledgePrivate, await KnowledgeEndpoints.PrivateBodyAsync(_db, KnowledgeFile.Listing, artifactId.ToString()));
            }
            else if (listing.Status == ListingStatus.Active)
                Add(fields, "public", FieldClass.KnowledgePublic, await KnowledgeEndpoints.PublicBodyAsync(_db, KnowledgeFile.Listing, artifactId.ToString()));
            else
                return ToolResponse.Denied(tool, "Not found.");
            return Ok(tool, fields);
        }

        return ToolResponse.Error(tool, "negotiationId or artifactId is required.");
    }

    private async Task<ToolResponse> SuggestKnowledgeAsync(string tool, string sub, ToolInvocationRequest request)
    {
        var kind = Text(request, "subjectKind");
        var subjectId = Text(request, "subjectId");
        var audience = Text(request, "audience");
        var text = Text(request, "text");
        if (!KnowledgeFile.KnownKind(kind) || !KnowledgeFile.KnownAudience(audience) || string.IsNullOrWhiteSpace(subjectId))
            return ToolResponse.Error(tool, "subjectKind, subjectId and audience are required.");
        if (!await KnowledgeEndpoints.OwnsAsync(_db, _artifacts, sub, kind, subjectId, CancellationToken.None))
            return ToolResponse.Denied(tool, "Not found.");
        var (filtered, refusal) = KnowledgeText.ForModel(text);
        if (refusal is not null)
            return ToolResponse.Denied(tool, refusal);
        var waits = audience == KnowledgeFile.Public || await KnowledgeEndpoints.PrivateAdditionsWaitAsync(_settings);
        if (waits)
        {
            var suggestion = KnowledgeSuggestion.Propose(sub, kind, subjectId, audience, filtered!, DateTimeOffset.UtcNow);
            _db.KnowledgeSuggestions.Add(suggestion);
            await _db.SaveChangesAsync();
            return Ok(tool,
                Field("suggestionId", FieldClass.OfferNegotiationId, suggestion.Id),
                Field("status", FieldClass.NegotiationStatus, "waiting"));
        }

        var error = await KnowledgeEndpoints.AppendAsync(_db, kind, subjectId, audience, filtered!, CancellationToken.None);
        return error is null
            ? Ok(tool, Field("status", FieldClass.NegotiationStatus, "added"))
            : ToolResponse.Denied(tool, error);
    }

    private static void Add(List<AgentContextField> fields, string name, FieldClass fieldClass, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            fields.Add(Field(name, fieldClass, value));
    }

    private async Task<string?> GuardAsync(string sub, Negotiation negotiation, decimal? amount, string? currency)
    {
        var moves = await _db.DoorwayMoves.AsNoTracking()
            .Where(m => m.NegotiationId == negotiation.Id)
            .OrderByDescending(m => m.CreatedAt)
            .Select(m => m.Amount)
            .Take(4)
            .ToListAsync();
        var roundLimit = await ReadIntAsync(RoundLimitKey, RoundLimitDefault);
        var played = await _db.DoorwayMoves.CountAsync(m => m.NegotiationId == negotiation.Id);
        if (played >= roundLimit || Repeating(moves))
        {
            _negotiations.StageEvent("doorway-stopped", DateTimeOffset.UtcNow, "engine", negotiation.Id, artifactId: negotiation.ArtifactId);
            await _db.SaveChangesAsync();
            return "The doorway has stopped this negotiation.";
        }

        var strategy = await StrategyForAsync(sub, negotiation);
        if (strategy is null)
            return null;
        if (strategy.MaxRounds is { } max && negotiation.Offers.Count >= max)
            return "The strategy's round limit is reached.";
        if (strategy.LatestEndAt is { } end && DateTimeOffset.UtcNow > end)
            return "The strategy's end time has passed.";
        if (strategy.ValueCurrency is { } unit
            && !string.IsNullOrWhiteSpace(currency)
            && !string.Equals(unit, currency.Trim(), StringComparison.OrdinalIgnoreCase))
            return "The strategy's unit is " + unit + ".";
        if (amount is { } value)
        {
            if (strategy.LowestValue is { } low && value < low)
                return "The amount is below the strategy's lowest value.";
            if (strategy.HighestValue is { } high && value > high)
                return "The amount is above the strategy's highest value.";
        }
        return null;
    }

    private async Task<Strategy?> StrategyForAsync(string sub, Negotiation negotiation)
    {
        var onNegotiation = await _db.StrategyAttachments.AsNoTracking()
            .Where(a => a.DetachedAt == null && a.OwnerSub == sub && a.NegotiationId == negotiation.Id)
            .Select(a => a.StrategyId)
            .FirstOrDefaultAsync();
        var id = onNegotiation != Guid.Empty
            ? onNegotiation
            : await _db.StrategyAttachments.AsNoTracking()
                .Where(a => a.DetachedAt == null && a.OwnerSub == sub && a.ArtifactId == negotiation.ArtifactId)
                .Select(a => a.StrategyId)
                .FirstOrDefaultAsync();
        return id == Guid.Empty ? null : await _strategies.GetByIdForOwnerAsync(id, sub);
    }

    private static bool Repeating(IReadOnlyList<decimal?> newestFirst)
    {
        if (newestFirst.Count < 4)
            return false;
        var older = newestFirst.Reverse().ToList();
        return older[0] == older[2] && older[1] == older[3] && older[0] != older[1];
    }

    private static bool TermsWait(Strategy? strategy, string? terms)
    {
        if (string.IsNullOrWhiteSpace(strategy?.AcceptedTerms) || string.IsNullOrWhiteSpace(terms))
            return false;
        var listed = strategy.AcceptedTerms.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var offered = terms.Trim();
        return !listed.Any(line => string.Equals(line, offered, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<int> ReadIntAsync(string key, int fallback)
    {
        var raw = await _settings.GetValueAsync(key);
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;
    }

    private static ToolResponse Ok(string tool, params AgentContextField[] fields) => ToolResponse.Ok(tool, fields);
    private static ToolResponse Ok(string tool, List<AgentContextField> fields) => ToolResponse.Ok(tool, fields);
    private static AgentContextField Field(string name, FieldClass fieldClass, object? value) => AgentContextField.Create(name, fieldClass, value);

    private static string? Text(ToolInvocationRequest request, string key)
    {
        if (!request.Parameters.TryGetValue(key, out var value) || value is null)
            return null;
        if (value is JsonElement element)
            return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static Guid? GuidOf(ToolInvocationRequest request, string key)
        => Guid.TryParse(Text(request, key), out var id) ? id : null;

    private static decimal? Money(ToolInvocationRequest request, string key)
        => decimal.TryParse(Text(request, key), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ? amount : null;
}

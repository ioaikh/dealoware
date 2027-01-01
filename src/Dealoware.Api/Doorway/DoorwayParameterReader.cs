using System.Text.Json;
using Dealoware.Domain.AgentGateway;
using Dealoware.Domain.Knowledge;

namespace Dealoware.Api.Doorway;

/// <summary>
/// T22 (task document 2.2, step 1; 3.3): reads a doorway call's <c>toolParameters</c> once, as raw
/// JSON, into the tool's typed parameters. Members are matched without regard to case. Refused,
/// each fault keyed <c>toolParameters.&lt;member&gt;</c> and every fault found listed (400 in the
/// validation shape <c>main</c> uses):
/// <list type="bullet">
/// <item>a member the tool does not take: <c>toolParameters may hold only &lt;the tool's members&gt;.</c>;</item>
/// <item>a member sent twice, or in two spellings: <c>toolParameters may hold each member once.</c>;</item>
/// <item>an ID missing, not a GUID, or of another JSON kind: <c>negotiationId must be the ID of a
/// negotiation.</c> (and the same for <c>artifactId</c>);</item>
/// <item>a search member of the wrong JSON kind, or text that cannot be read as text (a lone half
/// of a two-unit character, which T11 left to T22 to refuse before the database):
/// <c>&lt;member&gt; must be text.</c>, and for <c>limit</c> <c>limit must be a whole number.</c></item>
/// </list>
/// What the search itself refuses is answered as the search answers it, after this read.
/// </summary>
public static class DoorwayParameterReader
{
    public const string HoldEachOnce = "toolParameters may hold each member once.";
    public const string NotAnObject = "toolParameters must be an object.";

    private const string NegotiationId = "negotiationId";
    private const string ArtifactId = "artifactId";
    private const string OfferId = "offerId";
    private const string Amount = "amount";
    private const string Currency = "currency";
    private const string Terms = "terms";
    private const string Target = "target";
    private const string Audience = "audience";
    private const string Text = "text";
    private const string IncludeContact = "includeContact";
    private const string CallerIntent = "callerIntent";
    private const string Status = "status";
    private const string Limit = "limit";
    private const string Cursor = "cursor";

    /// <summary>T67: <c>includeContact</c> of another JSON kind than true or false.</summary>
    public const string IncludeContactMustBeFlag = "includeContact must be true or false.";

    /// <summary>T22e1 (3.3): an amount of another JSON kind than a number, or one no decimal holds.</summary>
    public const string AmountMustBeNumber = "amount must be a number.";

    /// <summary>T22e1 (3.3): <c>offerId</c> missing or not a GUID.</summary>
    public const string OfferIdMustBeId = "offerId must be the ID of an offer.";

    /// <summary>T47 (its task document 3.3): <c>read_knowledge</c> with both its members.</summary>
    public const string OnlyOneOfTheTwo = "toolParameters may hold only one of negotiationId and artifactId.";

    /// <summary>T47 (3.3): <c>target</c> missing, or not one of the three.</summary>
    public const string TargetMustBeKnown = "target must be participant, bot or listing.";

    /// <summary>T47 (3.3): <c>audience</c> missing, or not one of the two.</summary>
    public const string AudienceMustBeKnown = "audience must be public or private.";

    /// <summary>T47 (3.3): <c>artifactId</c> sent with a target that is no listing.</summary>
    public const string ArtifactIdForListingOnly = "artifactId goes with the target listing only.";

    /// <summary>T47 (3.3): <c>text</c> missing, not text, or longer than a suggestion may be.</summary>
    public const string TextTooLong = "text must be at most 4,000 characters.";

    /// <summary>The members of <c>GET /search/artifacts</c>, in the task document's order (2.2).</summary>
    public static readonly IReadOnlyList<string> SearchMembers =
        ["q", "sort", "cursor", "intent", "category", "state", "city", "zip", "valueUnit", "valueMin", "valueMax", "timeFrom", "timeTo", "limit"];

    /// <summary>Each tool's members.</summary>
    public static IReadOnlyList<string> MembersOf(string toolName) => toolName switch
    {
        DoorwayTools.GetNegotiation => [NegotiationId, IncludeContact],
        DoorwayTools.GetStrategy => [NegotiationId],
        // T67 (E5.11): no strategy, goal, time or party: such a member is refused by its name.
        DoorwayTools.ListNegotiations => [Status, Limit, Cursor],
        DoorwayTools.StartNegotiation => [ArtifactId, CallerIntent],
        DoorwayTools.GetListing => [ArtifactId],
        DoorwayTools.ListArtifacts => SearchMembers,
        // T22e1 (2.2, the tool table): the moves but the accept.
        DoorwayTools.CreateOffer => [NegotiationId, Amount, Currency, Terms],
        DoorwayTools.CounterOffer => [OfferId, Amount, Currency, Terms],
        DoorwayTools.AcceptOffer or DoorwayTools.DeclineOffer or DoorwayTools.WithdrawOffer => [OfferId],
        DoorwayTools.CloseNegotiation => [NegotiationId],
        // T47 (its task document 2.5).
        DoorwayTools.ReadKnowledge => [NegotiationId, ArtifactId],
        DoorwayTools.SuggestKnowledge => [Target, Audience, Text, ArtifactId, NegotiationId],
        _ => []
    };

    /// <summary>The fault of a member the tool does not take.</summary>
    public static string HoldOnly(string toolName)
    {
        var members = MembersOf(toolName);
        return members.Count == 0
            ? "toolParameters may hold no member."
            : $"toolParameters may hold only {string.Join(", ", members)}.";
    }

    public static string MustBeIdOf(string member, string what) => $"{member} must be the ID of a {what}.";

    public static string MustBeText(string member) => $"{member} must be text.";

    public const string LimitMustBeWhole = "limit must be a whole number.";

    /// <summary>
    /// The tool's typed parameters, or the faults found. <paramref name="toolName"/> is the list's
    /// own name for the tool.
    /// </summary>
    public static (DoorwayParameters? Parameters, Dictionary<string, string[]>? Errors) Read(string toolName, JsonElement? toolParameters)
    {
        var faults = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var members = MembersOf(toolName);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        if (toolParameters is { } body && body.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (body.ValueKind != JsonValueKind.Object)
            {
                // Its one fault: what it holds is not read.
                return (null, new Dictionary<string, string[]>(StringComparer.Ordinal) { ["toolParameters"] = [NotAnObject] });
            }
            else
            {
                var twice = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in body.EnumerateObject())
                {
                    string? sent;
                    try
                    {
                        sent = property.Name;
                    }
                    catch (InvalidOperationException)
                    {
                        // A name that cannot be read as text names no member.
                        sent = null;
                    }

                    var member = sent is null
                        ? null
                        : members.FirstOrDefault(m => string.Equals(m, sent, StringComparison.OrdinalIgnoreCase));
                    if (member is null)
                    {
                        Add(faults, "toolParameters." + (sent ?? "?"), HoldOnly(toolName));
                        continue;
                    }

                    if (!values.TryAdd(member, property.Value) && twice.Add(member))
                        Add(faults, "toolParameters." + member, HoldEachOnce);
                }

                foreach (var member in twice)
                    values.Remove(member);
            }
        }

        DoorwayParameters? parameters = null;
        switch (toolName)
        {
            case DoorwayTools.GetNegotiation:
            {
                var read = Id(values, NegotiationId, "negotiation", faults);
                var includeContact = Flag(values, IncludeContact, IncludeContactMustBeFlag, faults);
                if (read is { } id)
                    parameters = new NegotiationReadParameters(id, includeContact);
                break;
            }
            case DoorwayTools.ListNegotiations:
                parameters = new NegotiationListParameters(
                    OptionalText(values, Status, faults), Whole(values, Limit, LimitMustBeWhole, faults), OptionalText(values, Cursor, faults));
                break;
            case DoorwayTools.StartNegotiation:
            {
                var listing = Id(values, ArtifactId, "listing", faults);
                var intent = OptionalText(values, CallerIntent, faults);
                // Left out: said here; what an intent may be is the start's own to check.
                if (intent is null && !faults.ContainsKey("toolParameters." + CallerIntent))
                    Add(faults, "toolParameters." + CallerIntent, MustBeText(CallerIntent));
                if (listing is { } id && intent is not null)
                    parameters = new StartParameters(id, intent);
                break;
            }
            case DoorwayTools.GetStrategy:
                if (Id(values, NegotiationId, "negotiation", faults) is { } negotiationId)
                    parameters = new NegotiationTarget(negotiationId);
                break;
            case DoorwayTools.GetListing:
                if (Id(values, ArtifactId, "listing", faults) is { } artifactId)
                    parameters = new ListingTarget(artifactId);
                break;
            case DoorwayTools.ListArtifacts:
                parameters = Search(values, faults);
                break;
            case DoorwayTools.CreateOffer:
            {
                var placeIn = Id(values, NegotiationId, "negotiation", faults);
                var (amount, currency, terms) = OfferValues(values, faults);
                if (placeIn is { } id)
                    parameters = new PlaceParameters(id, amount, currency, terms);
                break;
            }
            case DoorwayTools.CounterOffer:
            {
                var offerId = Id(values, OfferId, "offer", faults);
                var (amount, currency, terms) = OfferValues(values, faults);
                if (offerId is { } id)
                    parameters = new CounterParameters(id, amount, currency, terms);
                break;
            }
            case DoorwayTools.AcceptOffer:
            case DoorwayTools.DeclineOffer:
            case DoorwayTools.WithdrawOffer:
                if (Id(values, OfferId, "offer", faults) is { } target)
                    parameters = new OfferTarget(target);
                break;
            case DoorwayTools.CloseNegotiation:
                if (Id(values, NegotiationId, "negotiation", faults) is { } closed)
                    parameters = new NegotiationTarget(closed);
                break;
            case DoorwayTools.ReadKnowledge:
                if (IsSent(values, NegotiationId) && IsSent(values, ArtifactId))
                    Add(faults, "toolParameters", OnlyOneOfTheTwo);
                parameters = new KnowledgeReadParameters(
                    OptionalId(values, NegotiationId, "negotiation", faults), OptionalId(values, ArtifactId, "listing", faults));
                break;
            case DoorwayTools.SuggestKnowledge:
                parameters = Suggestion(values, faults);
                break;
            default:
                parameters = DoorwayParameters.None;
                break;
        }

        if (faults.Count > 0)
            return (null, faults.ToDictionary(f => f.Key, f => f.Value.ToArray(), StringComparer.Ordinal));
        return (parameters, null);
    }

    private static Guid? Id(Dictionary<string, JsonElement> values, string member, string what, Dictionary<string, List<string>> faults)
    {
        if (values.TryGetValue(member, out var value)
            && value.ValueKind == JsonValueKind.String
            && TryText(value, out var text)
            && Guid.TryParse(text, out var id))
            return id;

        // Sent twice: that fault alone is listed for it.
        if (!faults.ContainsKey("toolParameters." + member))
            Add(faults, "toolParameters." + member, member == OfferId ? OfferIdMustBeId : MustBeIdOf(member, what));
        return null;
    }

    /// <summary>Whether an optional member was sent: a null is as one left out.</summary>
    private static bool IsSent(Dictionary<string, JsonElement> values, string member)
        => values.TryGetValue(member, out var value) && value.ValueKind != JsonValueKind.Null;

    private static Guid? OptionalId(Dictionary<string, JsonElement> values, string member, string what, Dictionary<string, List<string>> faults)
        => IsSent(values, member) ? Id(values, member, what, faults) : null;

    /// <summary>
    /// T47 (its task document 2.5, 3.3): what an assistant suggests, and for which file. The text is
    /// judged here by its length as sent; what it holds is the filter's to clean (2.6).
    /// </summary>
    private static KnowledgeSuggestionParameters? Suggestion(Dictionary<string, JsonElement> values, Dictionary<string, List<string>> faults)
    {
        string? Known(string member, Func<string?, bool> isKnown, string fault)
        {
            if (values.TryGetValue(member, out var value) && value.ValueKind == JsonValueKind.String
                && TryText(value, out var text) && isKnown(text))
                return text;
            // Sent twice: that fault alone is listed for it.
            if (!faults.ContainsKey("toolParameters." + member))
                Add(faults, "toolParameters." + member, fault);
            return null;
        }

        var target = Known(Target, KnowledgeSubjectKind.IsKnown, TargetMustBeKnown);
        var audience = Known(Audience, KnowledgeAudience.IsKnown, AudienceMustBeKnown);
        var suggested = Known(Text, text => text!.Length <= KnowledgeFilter.MaxKept, TextTooLong);
        var artifactId = target == KnowledgeSubjectKind.Listing
            ? Id(values, ArtifactId, "listing", faults)
            : OptionalId(values, ArtifactId, "listing", faults);
        if (artifactId is not null && target is KnowledgeSubjectKind.Participant or KnowledgeSubjectKind.Bot)
            Add(faults, "toolParameters." + ArtifactId, ArtifactIdForListingOnly);
        var negotiationId = OptionalId(values, NegotiationId, "negotiation", faults);
        return target is null || audience is null || suggested is null
            ? null
            : new KnowledgeSuggestionParameters(target, audience, suggested, artifactId, negotiationId);
    }

    /// <summary>
    /// T22e1 (3.3): a place or counter's amount, currency and terms, each optional (null or left
    /// out). Only the JSON kind is checked here: an amount a number, the currency and the terms
    /// text. What the route refuses of their values (a currency with no amount, the terms check)
    /// it answers itself, after the target is found (3.4's <c>MOVE_REFUSED</c> row).
    /// </summary>
    private static (decimal? Amount, string? Currency, string? Terms) OfferValues(Dictionary<string, JsonElement> values, Dictionary<string, List<string>> faults)
    {
        decimal? amount = null;
        if (values.TryGetValue(Amount, out var sentAmount) && sentAmount.ValueKind != JsonValueKind.Null)
        {
            if (sentAmount.ValueKind == JsonValueKind.Number && sentAmount.TryGetDecimal(out var number))
                amount = number;
            else if (!faults.ContainsKey("toolParameters." + Amount))
                Add(faults, "toolParameters." + Amount, AmountMustBeNumber);
        }

        return (amount, OptionalText(values, Currency, faults), OptionalText(values, Terms, faults));
    }

    private static string? OptionalText(Dictionary<string, JsonElement> values, string member, Dictionary<string, List<string>> faults)
    {
        if (!values.TryGetValue(member, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind == JsonValueKind.String && TryText(value, out var text))
            return text;
        if (!faults.ContainsKey("toolParameters." + member))
            Add(faults, "toolParameters." + member, MustBeText(member));
        return null;
    }

    /// <summary>An optional true or false; false when left out.</summary>
    private static bool Flag(Dictionary<string, JsonElement> values, string member, string fault, Dictionary<string, List<string>> faults)
    {
        if (!IsSent(values, member))
            return false;
        if (values[member].ValueKind is JsonValueKind.True or JsonValueKind.False)
            return values[member].GetBoolean();
        Add(faults, "toolParameters." + member, fault);
        return false;
    }

    /// <summary>An optional whole number; null when left out.</summary>
    private static int? Whole(Dictionary<string, JsonElement> values, string member, string fault, Dictionary<string, List<string>> faults)
    {
        if (!IsSent(values, member))
            return null;
        if (values[member].ValueKind == JsonValueKind.Number && values[member].TryGetInt32(out var whole))
            return whole;
        Add(faults, "toolParameters." + member, fault);
        return null;
    }

    private static SearchParameters? Search(Dictionary<string, JsonElement> values, Dictionary<string, List<string>> faults)
    {
        string? Text(string member, bool numberToo = false)
        {
            if (!values.TryGetValue(member, out var value) || value.ValueKind == JsonValueKind.Null)
                return null;
            if (value.ValueKind == JsonValueKind.String && TryText(value, out var text))
                return text;
            if (numberToo && value.ValueKind == JsonValueKind.Number)
                return value.GetRawText();
            Add(faults, "toolParameters." + member, MustBeText(member));
            return null;
        }

        return new SearchParameters(
            Q: Text("q"),
            Limit: Whole(values, Limit, LimitMustBeWhole, faults),
            Sort: Text("sort"),
            Cursor: Text("cursor"),
            Intent: Text("intent"),
            Category: Text("category"),
            State: Text("state"),
            City: Text("city"),
            Zip: Text("zip"),
            ValueUnit: Text("valueUnit"),
            ValueMin: Text("valueMin", numberToo: true),
            ValueMax: Text("valueMax", numberToo: true),
            TimeFrom: Text("timeFrom"),
            TimeTo: Text("timeTo"));
    }

    /// <summary>
    /// The text of a JSON string; false when it cannot be read as text: a lone half of a two-unit
    /// character (<c>"\ud800"</c>) parses as JSON, but reading it throws.
    /// </summary>
    private static bool TryText(JsonElement value, out string? text)
    {
        try
        {
            text = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            text = null;
            return false;
        }
    }

    private static void Add(Dictionary<string, List<string>> faults, string key, string text)
    {
        if (!faults.TryGetValue(key, out var list))
            faults[key] = list = [];
        if (!list.Contains(text))
            list.Add(text);
    }
}

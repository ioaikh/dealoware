using System.Globalization;
using System.Text.Json;

namespace Dealoware.ExitRun;

/// <summary>Who a participant is, as the checker knows it, to look for in what others received.</summary>
internal sealed record Identity(string Role, string Sub, string DisplayName, string ContactEmail, string LoginEmail, string Address)
{
    /// <summary>The address's own part, <c>/{run ID}/{role}</c>, which no answer or message may hold either.</summary>
    public string AddressTail(string runId) => $"/{runId}/{Role}";
}

/// <summary>
/// T19 (C06, C11, C12, C13, C16, C17, C20): looking for what must not be there. Text is compared
/// without regard to case.
/// </summary>
internal static class Leaks
{
    /// <summary>The member names a party's opaque sub may sit under (CON-1: party and offer fields).</summary>
    public static readonly IReadOnlySet<string> PartyMembers = new HashSet<string>(StringComparer.Ordinal)
    {
        "partyAParticipantId", "partyBParticipantId", "fromParticipantId", "toParticipantId", "actor",
    };

    /// <summary>C20: the member names no answer may hold.</summary>
    public static readonly string[] AbsentWords = ["payment", "escrow", "checkout", "chat"];

    /// <summary>
    /// The labels of the forbidden values <paramref name="text"/> holds. A value counts only where
    /// no letter, digit, '-' or '_' follows it, so one participant's address is not found inside
    /// another's that extends it (<c>.../buyer</c> in <c>.../buyer2</c>).
    /// </summary>
    public static List<string> Holds(string text, IEnumerable<(string Label, string Value)> forbidden)
        => forbidden
            .Where(f => Contains(text, f.Value))
            .Select(f => f.Label)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Whether <paramref name="text"/> holds <paramref name="value"/>, not followed by a letter,
    /// digit, '-' or '_'. JSON text is looked at as it came and with its escapes decoded
    /// (<c>\u0040</c> for <c>@</c>, <c>\/</c> for <c>/</c>), so an escaped value is found too.
    /// </summary>
    public static bool Contains(string text, string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        if (ContainsAsIs(text, value))
            return true;
        var decoded = Unescaped(text);
        return !ReferenceEquals(decoded, text) && ContainsAsIs(decoded, value);
    }

    /// <summary>
    /// The text with JSON's escapes decoded, read left to right so that an escaped backslash is
    /// taken first: <c>\\u0040</c> is a backslash and <c>u0040</c>, not <c>@</c>. The same string
    /// when it has no backslash.
    /// </summary>
    public static string Unescaped(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
            return text;
        return System.Text.RegularExpressions.Regex.Replace(text, @"\\(?:u([0-9a-fA-F]{4})|([\\/""bfnrt]))", m =>
        {
            if (m.Groups[1].Success)
                return ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
            return m.Groups[2].Value switch
            {
                "b" => "\b",
                "f" => "\f",
                "n" => "\n",
                "r" => "\r",
                "t" => "\t",
                var c => c,
            };
        });
    }

    private static bool ContainsAsIs(string text, string value)
    {
        var from = 0;
        while (from <= text.Length - value.Length)
        {
            var at = text.IndexOf(value, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;
            var next = at + value.Length;
            if (next >= text.Length || !(char.IsAsciiLetterOrDigit(text[next]) || text[next] is '-' or '_'))
                return true;
            from = at + 1;
        }

        return false;
    }

    /// <summary>Another participant's display name, contact and login emails and callback address.</summary>
    public static IEnumerable<(string Label, string Value)> PersonalOf(Identity other, string runId)
    {
        yield return ($"{other.Role}'s display name", other.DisplayName);
        yield return ($"{other.Role}'s contact email", other.ContactEmail);
        yield return ($"{other.Role}'s login email", other.LoginEmail);
        yield return ($"{other.Role}'s callback address", other.Address);
        yield return ($"{other.Role}'s callback address", other.AddressTail(runId));
    }

    /// <summary>The paths of every string that holds <paramref name="sub"/> under a member that is not a party field.</summary>
    public static List<string> SubOutsidePartyFields(JsonElement root, string sub)
    {
        var found = new List<string>();
        Walk(root, "$", null, (path, member, value) =>
        {
            if (value.Contains(sub, StringComparison.OrdinalIgnoreCase) && (member is null || !PartyMembers.Contains(member)))
                found.Add(path);
        });
        return found;
    }

    /// <summary>C20: the member names that hold one of <see cref="AbsentWords"/>.</summary>
    public static List<string> MembersNamedAbsent(JsonElement root)
    {
        var found = new List<string>();
        WalkNames(root, name =>
        {
            if (AbsentWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                found.Add(name);
        });
        return found;
    }

    private static void Walk(JsonElement element, string path, string? member, Action<string, string?, string> onString)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    Walk(property.Value, path + "." + property.Name, property.Name, onString);
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in element.EnumerateArray())
                    Walk(item, path + "[" + (i++).ToString(CultureInfo.InvariantCulture) + "]", member, onString);
                break;
            case JsonValueKind.String:
                onString(path, member, element.GetString()!);
                break;
        }
    }

    private static void WalkNames(JsonElement element, Action<string> onName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    onName(property.Name);
                    WalkNames(property.Value, onName);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    WalkNames(item, onName);
                break;
        }
    }
}

/// <summary>One message an address should receive (task document 2.5's table).</summary>
internal sealed record Expected(string Type, string By, string Group, Guid GroupId, Guid? Offer = null, Guid? Replaces = null, string? Reason = null, decimal? Amount = null)
{
    public override string ToString()
        => $"{Type} by {By}" + (Reason is null ? "" : $" ({Reason})");
}

/// <summary>The IDs the run made, as the checker holds them.</summary>
internal sealed record DealIds(Guid Listing, Guid N0, Guid N0Offer, Guid N1, Guid O1, Guid O2, Guid N2, Guid P1, Guid P2);

/// <summary>
/// T19 (task document 2.5): the messages each address should receive, by negotiation (or the
/// listing), in order, with <c>by</c> as the recipient sees it. T19-01 confirms it against the engine.
/// </summary>
internal static class EventTable
{
    public const string You = "you";
    public const string Other = "other-party";

    /// <summary>
    /// T63f (T63 task document 2.10, 2.17): each start the tool makes names no strategy, on a
    /// listing whose owner has no copy, and no participant of the run has an own default, so each
    /// side gets the platform's default strategy with its prices not set, and its owner alone is
    /// asked for them, right after <c>negotiation-started</c>: by "you", whoever started.
    /// </summary>
    private static Expected ParametersNeeded(string group, Guid groupId)
        => new("parameters-needed", You, group, groupId, Reason: "platform-default");

    /// <summary>The messages of each role; before the accept, or all of them.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Expected>> Build(DealIds ids, bool all)
    {
        IReadOnlyList<Expected> N0(string by) =>
        [
            new("negotiation-started", by, "N0", ids.N0),
            ParametersNeeded("N0", ids.N0),
            new("offer-placed", by, "N0", ids.N0, ids.N0Offer, Amount: 30m),
            new("negotiation-closed", by, "N0", ids.N0, Reason: "party"),
            new("offer-cancelled", by, "N0", ids.N0, ids.N0Offer, Reason: "negotiation-ended", Amount: 30m),
        ];

        // The buyer starts N1 and counters; the seller places O1 and accepts.
        List<Expected> N1(string buyer, string seller)
        {
            var list = new List<Expected>
            {
                new("negotiation-started", buyer, "N1", ids.N1),
                ParametersNeeded("N1", ids.N1),
                new("offer-placed", seller, "N1", ids.N1, ids.O1, Amount: 40m),
                new("offer-countered", buyer, "N1", ids.N1, ids.O2, ids.O1, Amount: 35m),
            };
            if (all)
            {
                list.Add(new("offer-accepted", seller, "N1", ids.N1, ids.O2, Amount: 35m));
                list.Add(new("deal", seller, "N1", ids.N1, ids.O2));
            }

            return list;
        }

        // The second buyer starts N2 and places; the seller declines, accepts N1 (the pause) and completes.
        List<Expected> N2(string buyer2, string seller)
        {
            var list = new List<Expected>
            {
                new("negotiation-started", buyer2, "N2", ids.N2),
                ParametersNeeded("N2", ids.N2),
                new("offer-placed", buyer2, "N2", ids.N2, ids.P1, Amount: 10m),
                new("offer-declined", seller, "N2", ids.N2, ids.P1, Amount: 10m),
                new("offer-placed", buyer2, "N2", ids.N2, ids.P2, Amount: 12m),
            };
            if (all)
            {
                list.Add(new("negotiation-paused", seller, "N2", ids.N2));
                list.Add(new("negotiation-closed", seller, "N2", ids.N2, Reason: "listing-completed"));
                list.Add(new("offer-cancelled", seller, "N2", ids.N2, ids.P2, Reason: "negotiation-ended", Amount: 12m));
            }

            return list;
        }

        var buyer = new List<Expected>();
        buyer.AddRange(N0(You));
        buyer.AddRange(N1(You, Other));

        var seller = new List<Expected>();
        seller.AddRange(N0(Other));
        seller.AddRange(N1(Other, You));
        seller.AddRange(N2(Other, You));
        if (all)
        {
            seller.Add(new("listing-reserved", You, "listing", ids.Listing));
            seller.Add(new("listing-completed", You, "listing", ids.Listing));
        }

        var buyer2 = N2(You, Other);
        return new Dictionary<string, IReadOnlyList<Expected>>(StringComparer.Ordinal)
        {
            ["seller"] = seller,
            ["buyer"] = buyer,
            ["buyer2"] = buyer2,
        };
    }
}

/// <summary>
/// T19 (C13, C19): what one address received, against what it should have. Signatures are checked
/// apart (<see cref="EventKeys.CheckMessageAsync"/>).
/// </summary>
internal static class MessageChecks
{
    public const string EventKind = "dealoware.event";
    public const string ChallengeKind = "dealoware.challenge";

    /// <summary>C13: how many of the run's messages came to an address that is none of its participants'.</summary>
    public static int Strays(IEnumerable<ReceivedMessage> messages, IEnumerable<string> roles)
    {
        var known = roles.ToHashSet(StringComparer.Ordinal);
        return messages.Count(m => !known.Contains(m.Address));
    }

    /// <summary>
    /// What a message is counted by. The receiver keeps each arrival as its own item, so an engine
    /// resend comes back twice with the same <c>Dealoware-Message-Id</c>.
    /// </summary>
    public static string IdOf(ReceivedMessage message)
        => message.Header(ReceivedMessage.MessageIdHeader) ?? message.Id ?? Convert.ToBase64String(message.Body);

    /// <summary>The messages once each by <see cref="IdOf"/> (a repeat with the same <c>Dealoware-Message-Id</c> counts once), in the order they arrived.</summary>
    public static List<ReceivedMessage> Distinct(IEnumerable<ReceivedMessage> messages)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ReceivedMessage>();
        foreach (var message in messages.OrderBy(m => m.ReceivedAt))
        {
            if (seen.Add(IdOf(message)))
                list.Add(message);
        }

        return list;
    }

    /// <summary>
    /// The failures of one address: every message well formed and to its own participant, no other
    /// participant's identity, the search word or any offer's terms in an event message, exactly one
    /// challenge, and for each negotiation (or the listing) exactly the expected messages in order.
    /// </summary>
    /// <param name="forbidden">The search word and every offer's terms: text users wrote, never in an event.</param>
    public static List<string> Check(
        string role,
        IReadOnlyList<ReceivedMessage> received,
        IReadOnlyList<Expected> expected,
        Identity owner,
        IReadOnlyList<Identity> others,
        string runId,
        IReadOnlyList<(string Label, string Value)> forbidden)
    {
        var failures = new List<string>();
        var messages = Distinct(received);

        // A resend is the same message: every copy holds the same bytes.
        foreach (var copies in received.GroupBy(IdOf, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            if (copies.Select(m => Convert.ToBase64String(m.Body)).Distinct(StringComparer.Ordinal).Count() > 1)
                failures.Add($"{role}'s address received copies of one message (by Dealoware-Message-Id) that differ");
        }

        var challenges = messages.Count(m => m.Kind == ChallengeKind);
        if (challenges != 1)
            failures.Add($"{role}'s address received {challenges} challenge messages, not 1");

        var events = new List<ReceivedMessage>();
        foreach (var message in messages)
        {
            if (message.Json is not { ValueKind: JsonValueKind.Object } json)
            {
                failures.Add($"{role}'s address received a message that is not a JSON object");
                continue;
            }

            if (!string.Equals(message.Address, role, StringComparison.Ordinal))
            {
                failures.Add($"a message for {message.Address} was read as {role}'s");
                continue;
            }

            if (json.TryGetProperty("recipient", out var recipient) && recipient.GetString() != owner.Sub)
                failures.Add($"{role}'s address received a message for another recipient");

            if (message.Kind == ChallengeKind)
                continue;
            if (message.Kind != EventKind)
            {
                failures.Add($"{role}'s address received a message of kind {message.Kind ?? "(none)"}");
                continue;
            }

            events.Add(message);
            if (!json.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1)
                failures.Add($"{role}'s address received an event message without formatVersion 1");
            if (!json.TryGetProperty("recipient", out _))
                failures.Add($"{role}'s address received an event message without a recipient");
            if (message.Type is null || message.By is null)
                failures.Add($"{role}'s address received an event message without a type or a by");
            if (message.Type is { } type && type.StartsWith("offer-", StringComparison.Ordinal)
                && (message.Amount is null || message.Member("currency") is null))
            {
                failures.Add($"{role}'s address received an {type} message without the amount and currency");
            }

            // The deal is the one message that carries the parties' contact (E4.4); C17 checks it.
            if (message.Type == "deal")
                continue;
            var leaks = new List<string>();
            foreach (var other in others)
            {
                leaks.AddRange(Leaks.Holds(message.Text, Leaks.PersonalOf(other, runId)));
                if (Leaks.Contains(message.Text, other.Sub))
                    leaks.Add($"{other.Role}'s sub");
            }

            leaks.AddRange(Leaks.Holds(message.Text, forbidden));
            if (leaks.Count > 0)
                failures.Add($"{role}'s {message.Type} message holds {string.Join(", ", leaks.Distinct())}");
        }

        // Per negotiation (or the listing), in the order of the changes.
        var groups = expected.Select(e => (e.Group, e.GroupId)).Distinct().ToList();
        var known = new HashSet<string>(groups.Select(g => g.GroupId.ToString("D")), StringComparer.OrdinalIgnoreCase);
        foreach (var message in events)
        {
            var key = message.NegotiationId ?? message.ListingId;
            if (key is null || !known.Contains(key))
                failures.Add($"{role}'s address received a {message.Type} message of a negotiation or listing it should hear nothing of");
        }

        foreach (var (group, groupId) in groups)
        {
            var want = expected.Where(e => e.GroupId == groupId).ToList();
            var got = events
                .Where(m => string.Equals(m.NegotiationId ?? m.ListingId, groupId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                .ToList();
            for (var i = 0; i < Math.Max(want.Count, got.Count); i++)
            {
                if (i >= got.Count)
                {
                    failures.Add($"{role}, {group}: message {i + 1} ({want[i]}) is missing");
                    break;
                }

                if (i >= want.Count)
                {
                    failures.Add($"{role}, {group}: an unexpected message {i + 1}, {got[i].Type} by {got[i].By}");
                    break;
                }

                if (Mismatch(want[i], got[i]) is { } why)
                {
                    // Name the plain cases plainly: one message left out, or one put in.
                    if (got.Count < want.Count && i + 1 < want.Count && Mismatch(want[i + 1], got[i]) is null)
                        failures.Add($"{role}, {group}: message {i + 1} ({want[i]}) is missing");
                    else if (got.Count > want.Count && i + 1 < got.Count && Mismatch(want[i], got[i + 1]) is null)
                        failures.Add($"{role}, {group}: an unexpected message {i + 1}, {got[i].Type} by {got[i].By}");
                    else
                        failures.Add($"{role}, {group}: message {i + 1} is {got[i].Type} by {got[i].By}, expected {want[i]} ({why})");
                    break;
                }
            }
        }

        return failures;
    }

    private static string? Mismatch(Expected want, ReceivedMessage got)
    {
        if (got.Type != want.Type)
            return "type";
        if (got.By != want.By)
            return "by";
        if (want.Offer is { } offer && !Same(got.Member("offerId"), offer))
            return "offerId";
        if (want.Replaces is { } replaces && !Same(got.Member("replacesOfferId"), replaces))
            return "replacesOfferId";
        if (want.Reason is { } reason && got.Member("reason") != reason)
            return "reason";
        if (want.Amount is { } amount && (got.Amount != amount || got.Member("currency") != "USD"))
            return "amount";
        return null;
    }

    private static bool Same(string? text, Guid id) => Guid.TryParse(text, out var parsed) && parsed == id;

    /// <summary>Whether every expected message is there (the waits of steps 10, 13 and 15).</summary>
    public static bool AllArrived(IReadOnlyList<ReceivedMessage> received, IReadOnlyList<Expected> expected)
    {
        var events = Distinct(received).Where(m => m.Kind == EventKind).ToList();
        foreach (var group in expected.GroupBy(e => e.GroupId))
        {
            var count = events.Count(m => string.Equals(m.NegotiationId ?? m.ListingId, group.Key.ToString("D"), StringComparison.OrdinalIgnoreCase));
            if (count < group.Count())
                return false;
        }

        return true;
    }
}

/// <summary>What step 4 listed, in the form the engine keeps (C04, C17).</summary>
internal sealed record ListingInput(
    string Name,
    string Description,
    string Fact,
    string PropertyName,
    string PropertyType,
    string PropertyValue,
    string Intent,
    string Kind,
    string Category,
    string State,
    string City,
    string Zip,
    string Location,
    decimal Amount,
    string Currency,
    DateTimeOffset Start,
    DateTimeOffset End);

/// <summary>T19 (C17): the signed deal's content.</summary>
internal static class DealChecks
{
    /// <summary>The accepted offer's terms (C10, T23): they hold an email address, which an offer may.</summary>
    public static string AcceptedTerms(string runId) => $"TEST terms B terms-{runId}@example.com";

    /// <summary>The failures of one deal text against what the run agreed and listed.</summary>
    public static List<string> Check(
        string dealText,
        DealIds ids,
        ListingInput listed,
        Identity seller,
        Identity buyer,
        IReadOnlyList<Identity> all,
        string runId)
    {
        var failures = new List<string>();
        JsonElement deal;
        try
        {
            using var document = JsonDocument.Parse(dealText);
            deal = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return ["the deal text is not JSON"];
        }

        string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        decimal? Number(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;
        bool? Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        JsonElement Member(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
        void Want(bool ok, string what)
        {
            if (!ok)
                failures.Add(what);
        }

        Want(Text(deal, "kind") == "dealoware.deal", "the deal's kind is not dealoware.deal");
        Want(Guid.TryParse(Text(deal, "negotiationId"), out var n) && n == ids.N1, "the deal names another negotiation");
        Want(Guid.TryParse(Text(deal, "offerId"), out var o) && o == ids.O2, "the deal names another offer");
        Want(Number(deal, "amount") == 35m && Text(deal, "currency") == "USD", "the deal's amount is not 35 USD");
        Want(Text(deal, "terms") == AcceptedTerms(runId), "the deal's terms are not the accepted offer's");

        var parties = new[] { Member(deal, "partyA"), Member(deal, "partyB") };
        var sellerParty = parties.FirstOrDefault(p => Text(p, "sub") == seller.Sub);
        var buyerParty = parties.FirstOrDefault(p => Text(p, "sub") == buyer.Sub);
        Want(sellerParty.ValueKind == JsonValueKind.Object, "the deal does not name the seller's sub as a party");
        Want(buyerParty.ValueKind == JsonValueKind.Object, "the deal does not name the buyer's sub as a party");
        Want(Text(Member(deal, "partyA"), "sub") == buyer.Sub, "party A of the deal is not the buyer, who started N1");
        if (sellerParty.ValueKind == JsonValueKind.Object)
        {
            Want(Flag(sellerParty, "ownsListing") == true, "the seller is not the deal's owner (ownsListing)");
            Want(Text(sellerParty, "contactEmail") == seller.ContactEmail, "the deal does not hold the seller's contact email");
        }

        if (buyerParty.ValueKind == JsonValueKind.Object)
        {
            Want(Flag(buyerParty, "ownsListing") == false, "the buyer is marked as the owner");
            Want(Text(buyerParty, "contactEmail") == buyer.ContactEmail, "the deal does not hold the buyer's contact email");
        }

        var listing = Member(deal, "listing");
        Want(listing.ValueKind == JsonValueKind.Object, "the deal holds no copy of the listing");
        if (listing.ValueKind == JsonValueKind.Object)
        {
            Want(Guid.TryParse(Text(listing, "id"), out var l) && l == ids.Listing, "the listing copy's ID differs");
            Want(Text(listing, "intent") == listed.Intent, "the listing copy's intent differs");
            Want(Text(listing, "kind") == "Single", "the listing copy's kind is not Single");
            Want(Text(listing, "category") == listed.Category, "the listing copy's category differs");
            Want(Text(listing, "locationState") == listed.State, "the listing copy's state differs");
            Want(Text(listing, "locationCity") == listed.City, "the listing copy's city differs");
            Want(Text(listing, "locationZip") == listed.Zip, "the listing copy's ZIP differs");
            Want(Strings(Member(listing, "locations")).SequenceEqual([listed.Location]), "the listing copy's free-text locations differ");

            var entities = Member(listing, "entities");
            var entity = entities.ValueKind == JsonValueKind.Array && entities.GetArrayLength() == 1 ? entities[0] : default;
            Want(entity.ValueKind == JsonValueKind.Object, "the listing copy does not hold the one entity");
            if (entity.ValueKind == JsonValueKind.Object)
            {
                Want(Text(entity, "name") == listed.Name, "the listing copy's entity name differs");
                Want(Text(entity, "description") == listed.Description, "the listing copy's entity description differs");
                Want(Strings(Member(entity, "facts")).SequenceEqual([listed.Fact]), "the listing copy's facts differ");
                var properties = Member(entity, "properties");
                var property = properties.ValueKind == JsonValueKind.Array && properties.GetArrayLength() == 1 ? properties[0] : default;
                Want(property.ValueKind == JsonValueKind.Object
                     && Text(property, "name") == listed.PropertyName
                     && Text(property, "type") == listed.PropertyType
                     && Text(property, "value") == listed.PropertyValue,
                    "the listing copy's property differs");
            }

            var values = Member(listing, "values");
            var value = values.ValueKind == JsonValueKind.Array && values.GetArrayLength() == 1 ? values[0] : default;
            Want(value.ValueKind == JsonValueKind.Object && Number(value, "amount") == listed.Amount && Text(value, "currency") == listed.Currency,
                "the listing copy's value differs");
        }

        // Never a callback address, a login email or a display name.
        foreach (var who in all)
        {
            var held = Leaks.Holds(dealText, [
                ($"{who.Role}'s callback address", who.Address),
                ($"{who.Role}'s callback address", who.AddressTail(runId)),
                ($"{who.Role}'s login email", who.LoginEmail),
                ($"{who.Role}'s display name", who.DisplayName),
            ]);
            if (held.Count > 0)
                failures.Add("the deal holds " + string.Join(", ", held));
        }

        return failures;
    }

    private static IEnumerable<string?> Strings(JsonElement array)
        => array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).ToList() : [];
}

/// <summary>T19 (C06): which search result is the run's listing.</summary>
internal static class SearchChecks
{
    /// <summary>The results whose entity is named <c>TEST {word}</c>.</summary>
    public static List<JsonElement> Named(IReadOnlyList<JsonElement> results, string word)
        => results.Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("entities", out var es) && es.ValueKind == JsonValueKind.Array
                              && es.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var n)
                                                              && n.ValueKind == JsonValueKind.String && n.GetString() == "TEST " + word))
            .ToList();

    /// <summary>
    /// The listing's ID from a search: exactly one result, named for the run's word, and that one
    /// the listing step 4 made. Anything else fails the step; there is no first-result fallback.
    /// </summary>
    public static Guid TheRunsListing(IReadOnlyList<JsonElement> results, string word, Guid listing, string role)
    {
        var named = Named(results, word);
        if (results.Count != 1 || named.Count != 1)
        {
            throw new StepFailure("C06", 6,
                $"The {role}'s search returns {results.Count} results, {named.Count} named for the run's word, not exactly one.", "SearchArtifacts", 200);
        }

        if (!named[0].TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var found))
            throw new StepFailure("C06", 6, "A search result holds no ID.", "SearchArtifacts", 200);
        if (found != listing)
            throw new StepFailure("C06", 6, $"The {role}'s search found another listing than the run's.", "SearchArtifacts", 200);
        return found;
    }
}

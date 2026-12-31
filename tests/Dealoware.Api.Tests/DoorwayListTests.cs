using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Negotiations;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayStartSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayListHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_list";
}

/// <summary>
/// T67 (E5.11; T67-04): <c>list_negotiations</c> at the doorway, and the small additions to what
/// exists. The list is that of <c>GET /negotiations</c>, both sides' negotiations of the person, in
/// pages, and names no party; <c>ownerRejected</c> is on an open offer of the other side that the
/// person said no to, for that person's assistants alone; <c>yourIntent</c> is the reader's own; an
/// accept that waits, and a refusal of a move that names an offer, say which negotiation it is in.
/// Runs on SQLite, and in CI's PostgreSQL job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayListTests : IClassFixture<DoorwayListHost>
{
    private readonly DoorwayListHost _host;

    public DoorwayListTests(DoorwayListHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    private static Task<JsonElement> ListAsync(DoorwayParty party, object? parameters = null) => ReadOkAsync(party.Assistant, "list_negotiations", parameters);

    /// <summary>The fields of the listed negotiation at <paramref name="at"/>, without their <c>items.N.</c>.</summary>
    private static List<(string Name, string Class, JsonElement Value)> Item(JsonElement answer, int at)
    {
        var prefix = $"items.{at}.";
        return FieldsOf(answer).Where(f => f.Name.StartsWith(prefix, StringComparison.Ordinal)).Select(f => (f.Name[prefix.Length..], f.Class, f.Value)).ToList();
    }

    private static List<Guid> Ids(JsonElement answer)
        => FieldsOf(answer).Where(f => f.Name.EndsWith(".negotiationId", StringComparison.Ordinal)).Select(f => f.Value.GetGuid()).ToList();

    [Fact]
    public async Task T67_04_WithNoNegotiation_TheListIsItsCursorAlone()
    {
        var party = await PartyAsync(_host, "nobody");
        var only = Assert.Single(FieldsOf(await ListAsync(party)));
        Assert.Equal(("nextCursor", "DoorwayFacts", JsonValueKind.Null), (only.Name, only.Class, only.Value.ValueKind));
    }

    [Fact]
    public async Task T67_04_EachSide_ReadsItsNegotiation_ItsListing_BothOpenOffers_AndItsOwnSideAndIntent()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body("Blue bicycle"));
        var id = await StartOkAsync(buyer.Assistant, listing);

        (string, string)[] head =
        [
            ("negotiationId", "OfferNegotiationId"), ("status", "NegotiationStatus"), ("listingId", "NegotiationArtifactId"), ("listingName", "ArtifactName"),
            ("yourSide", "DoorwayFacts"), ("yourIntent", "ArtifactDescription"), ("createdAt", "EntityCreatedAt"), ("startsAt", "EntityCreatedAt"),
            ("endsAt", "NegotiationEndsAt")
        ];
        (string, string)[] Offer(string name) =>
            [(name + ".offerId", "DoorwayFacts"), (name + ".amount", "OfferAmount"), (name + ".currency", "OfferCurrency"), (name + ".createdAt", "EntityCreatedAt")];
        (string, string)[] tail = [("acceptWaits", "DoorwayFacts")];
        Assert.Equal([.. head, .. tail], Item(await ListAsync(buyer), 0).Select(f => (f.Name, f.Class)).ToArray());

        var ownersOffer = await OfferByHandAsync(owner, id, 500m);
        var buyersOffer = await OfferByHandAsync(buyer, id, null, terms: "Collected in person");
        foreach (var (party, side, intent, mine, theirs) in new[] { (buyer, "buyer", "buy", buyersOffer, ownersOffer), (owner, "seller", "sell", ownersOffer, buyersOffer) })
        {
            var item = Item(await ListAsync(party), 0);
            Assert.Equal([.. head, .. Offer("yourOpenOffer"), .. Offer("theirOpenOffer"), .. tail], item.Select(f => (f.Name, f.Class)).ToArray());
            var by = item.ToDictionary(f => f.Name, f => f.Value);
            Assert.Equal((id, "Open", listing, "Blue bicycle", side, intent), (
                by["negotiationId"].GetGuid(), by["status"].GetString(), by["listingId"].GetGuid(), by["listingName"].GetString(), by["yourSide"].GetString(), by["yourIntent"].GetString()));
            Assert.Equal((mine, theirs, false), (by["yourOpenOffer.offerId"].GetGuid(), by["theirOpenOffer.offerId"].GetGuid(), by["acceptWaits"].GetBoolean()));
            // An offer of terms only: no amount and no currency; its terms are read with the negotiation.
            var ofTerms = party == buyer ? "yourOpenOffer" : "theirOpenOffer";
            Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (by[ofTerms + ".amount"].ValueKind, by[ofTerms + ".currency"].ValueKind));

            // The same intent in the read, right after the side.
            var names = FieldsOf(await ReadOkAsync(party.Assistant, "get_negotiation", Target(id)));
            var at = names.FindIndex(f => f.Name == "yourSide");
            Assert.Equal(("yourIntent", "ArtifactDescription", intent), (names[at + 1].Name, names[at + 1].Class, names[at + 1].Value.GetString()));
        }
    }

    [Fact]
    public async Task T67_04_TheListIsTheRoutesList_InItsOrderAndPages_OfBothSides_AndEachMemberIsTaken()
    {
        var one = await PartyAsync(_host, "one");
        var two = await PartyAsync(_host, "two");
        var stranger = await PartyAsync(_host, "stranger");
        var made = new List<Guid>();
        for (var i = 0; i < 3; i++)
            made.Add(await StartOkAsync(one.Assistant, await CreateIdAsync(two.Client)));
        made.Add(await StartOkAsync(two.Assistant, await CreateIdAsync(one.Client)));
        await StartOkAsync(stranger.Assistant, await CreateIdAsync(two.Client));
        await OkAsync(two.Client.PostAsync($"/negotiations/{made[1]}/close", null));

        async Task<List<Guid>> ByRouteAsync(string query)
        {
            using var response = await one.Client.GetAsync("/negotiations" + query);
            return (await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK)).GetProperty("items").EnumerateArray().Select(n => n.GetProperty("id").GetGuid()).ToList();
        }

        var all = await ByRouteAsync("");
        Assert.Equal(4, all.Count);
        Assert.Equal(made.Order(), all.Order());
        Assert.Equal(all, Ids(await ListAsync(one)));
        Assert.Equal(all, Ids(await ListAsync(one, new { limit = 50, status = "", cursor = (string?)null })));
        Assert.Equal(await ByRouteAsync("?status=Open"), Ids(await ListAsync(one, new { status = "open" })));
        Assert.Equal([made[1]], Ids(await ListAsync(one, new { status = "Closed" })));

        // Three pages of two, one and none more: the cursor of each opens the next.
        var first = await ListAsync(one, new { limit = 3 });
        var cursor = ByName(first)["nextCursor"].Value.GetString();
        Assert.NotNull(cursor);
        var second = await ListAsync(one, new { limit = 3, cursor });
        Assert.Equal(all, Ids(first).Concat(Ids(second)));
        Assert.Equal(JsonValueKind.Null, ByName(second)["nextCursor"].Value.ValueKind);
        var place = Uri.EscapeDataString(cursor!);
        Assert.Equal(await ByRouteAsync($"?limit=3&cursor={place}"), Ids(second));
    }

    [Fact]
    public async Task T67_04_AMemberOutOfRange_OrNotTaken_IsRefused()
    {
        var party = await PartyAsync(_host, "party");
        foreach (var (parameters, text) in new (object, string)[]
                 {
                     (new { status = "Gone" }, PartyNegotiationPages.BadStatus),
                     (new { status = "Open,Closed" }, PartyNegotiationPages.BadStatus),
                     (new { limit = 0 }, "limit must be from 1 to 50."),
                     (new { limit = 51 }, "limit must be from 1 to 50."),
                     (new { cursor = "zz" }, PartyList.BadCursor)
                 })
        {
            using var refused = await InvokeAsync(party.Assistant, "list_negotiations", parameters);
            await AssertErrorAsync(refused, HttpStatusCode.BadRequest, text);
        }

        foreach (var (parameters, member, text) in new (object, string, string)[]
                 {
                     (new { limit = "3" }, "limit", "limit must be a whole number."),
                     (new { status = 1 }, "status", "status must be text."),
                     (new { cursor = 1 }, "cursor", "cursor must be text."),
                     (new { negotiationId = Guid.NewGuid() }, "negotiationId", "toolParameters may hold only status, limit, cursor.")
                 })
        {
            using var refused = await InvokeAsync(party.Assistant, "list_negotiations", parameters);
            await AssertFaultsAsync(refused, ($"toolParameters.{member}", text));
        }
    }

    // ---- ownerRejected, and an accept that waits -------------------------------------------------

    [Fact]
    public async Task T67_04_TheOwnersNo_IsShownToThatOwnersAssistantsAlone_OnThatOffer_WhileItIsOpen()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var deal = await DealAsync(_host);
        var offer = await OfferByHandAsync(deal.Owner, deal.Negotiation, 500m);

        async Task<(bool InRead, bool InList, bool Waits)> SeenAsync(DoorwayParty party)
        {
            var read = ByName(await ReadOkAsync(party.Assistant, "get_negotiation", Target(deal.Negotiation)));
            var item = Item(await ListAsync(party), 0).ToDictionary(f => f.Name, f => (f.Class, f.Value));
            var inRead = read.Where(f => f.Key.EndsWith(".ownerRejected", StringComparison.Ordinal)).ToList();
            var inList = item.Where(f => f.Key.EndsWith("ownerRejected", StringComparison.Ordinal)).ToList();
            foreach (var (name, (cls, value)) in inRead.Concat(inList))
                Assert.Equal(("DoorwayFacts", true), (cls, value.GetBoolean()));
            Assert.All(inRead, f => Assert.Equal(offer, read[f.Key.Replace("ownerRejected", "offerId", StringComparison.Ordinal)].Value.GetGuid()));
            Assert.All(inList, f => Assert.Equal("theirOpenOffer.ownerRejected", f.Key));
            return (inRead.Count == 1, inList.Count == 1, item["acceptWaits"].Value.GetBoolean());
        }

        Assert.Equal((false, false, false), await SeenAsync(deal.Buyer));
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal((false, false, true), await SeenAsync(deal.Buyer));
        Assert.Equal((false, false, false), await SeenAsync(deal.Owner));

        await OkAsync(RejectAsync(deal.Buyer.Client, waiting));
        Assert.Equal((true, true, false), await SeenAsync(deal.Buyer));
        // The other side is never told, and another assistant of the same person is.
        Assert.Equal((false, false, false), await SeenAsync(deal.Owner));
        var bot = await PlatformTestSupport.CreateBotAsync(_host, deal.Buyer.Sub, "assistant", name: "Second helper");
        using var second = PlatformTestSupport.KeyClient(_host, bot.ApiKey);
        Assert.Equal((true, true, false), await SeenAsync(deal.Buyer with { Assistant = second }));

        // The person's own place, right after createdAt.
        var names = FieldsOf(await ReadOkAsync(second, "get_negotiation", Target(deal.Negotiation))).Select(f => f.Name).ToList();
        Assert.Equal("offers.0.ownerRejected", names[names.IndexOf("offers.0.createdAt") + 1]);

        // A new offer of the other side carries no old answer, nor does the withdrawn one.
        await OkAsync(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null));
        Assert.Equal((false, false, false), await SeenAsync(deal.Buyer));
        await OfferByHandAsync(deal.Owner, deal.Negotiation, 490m);
        Assert.Equal((false, false, false), await SeenAsync(deal.Buyer));
    }

    [Fact]
    public async Task T67_04_AWaitingAccept_AndARefusalOfEachMoveThatNamesAnOffer_SayWhichNegotiation_ToAPartyOnly()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var deal = await DealAsync(_host);
        var stranger = await PartyAsync(_host, "stranger");
        var offer = await OfferByHandAsync(deal.Owner, deal.Negotiation, 500m);
        using (var waits = await InvokeAsync(deal.Buyer.Assistant, "accept_offer", Offer(offer)))
        {
            await WaitsAsync(waits, offer);
            var last = FieldsOf(await JsonAsync(waits))[^1];
            Assert.Equal(("negotiationId", "OfferNegotiationId", deal.Negotiation), (last.Name, last.Class, last.Value.GetGuid()));
        }

        await OkAsync(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null));
        foreach (var (tool, parameters) in new (string, object)[]
                 {
                     ("counter_offer", Counter(offer, 400m)), ("accept_offer", Offer(offer)), ("decline_offer", Offer(offer)), ("withdraw_offer", Offer(offer))
                 })
        {
            // A withdraw is of one's own offer: for the other side the route itself is 404.
            var party = tool == "withdraw_offer" ? deal.Owner : deal.Buyer;
            using var refused = await InvokeAsync(party.Assistant, tool, parameters);
            var text = await refused.Content.ReadAsStringAsync();
            Assert.True((int)refused.StatusCode is 400 or 403 or 409, $"{tool}: {(int)refused.StatusCode} {text}");
            var last = JsonDocument.Parse(text).RootElement.EnumerateObject().Last();
            Assert.Equal(("negotiationId", deal.Negotiation), (last.Name, last.Value.GetGuid()));

            // Not a party: 404 with no body, as before.
            await DoorwayMoveSupport.AssertNotFoundAsync(InvokeAsync(stranger.Assistant, tool, parameters));
        }

        // A move that names the negotiation itself is refused as it was, with no such member.
        await OkAsync(deal.Owner.Client.PostAsync($"/negotiations/{deal.Negotiation}/close", null));
        using var place = await InvokeAsync(deal.Buyer.Assistant, "create_offer", Place(deal.Negotiation, 400m));
        Assert.False((await JsonAsync(place)).TryGetProperty("negotiationId", out _));
    }

    // ---- What the list and the start never hold, in every state -----------------------------------

    [Fact]
    public async Task T67_04_InEveryState_TheListAndTheStart_HoldNoSubNameEmailOrPhoto_AndNothingOfTheOtherSidesStrategy()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        await OwnDefaultAsync(owner, """{"name":"TEST secret name","strategyBody":"TEST secret words","guardrails":{"lowestValue":417.17,"currency":"USD"}}""");
        await OwnDefaultAsync(buyer, """{"name":"TEST hidden name","strategyBody":"TEST hidden words","guardrails":{"highestValue":538.38,"currency":"USD"}}""");
        var texts = new List<string>();

        async Task<Guid> StartedAsync()
        {
            using var response = await StartAtDoorwayAsync(buyer.Assistant, await CreateIdAsync(owner.Client));
            texts.Add((await DoorwayStartSupport.StartedAsync(response)).GetRawText());
            return ByName(JsonDocument.Parse(texts[^1]).RootElement)["negotiationId"].Value.GetGuid();
        }

        var states = new Dictionary<string, Guid>();
        states["Open"] = await StartedAsync();
        await OfferByHandAsync(owner, states["Open"], 500m);
        states["Agreed"] = await StartedAsync();
        await OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, await OfferByHandAsync(owner, states["Agreed"], 501.01m)));
        states["Closed"] = await StartedAsync();
        await OkAsync(owner.Client.PostAsync($"/negotiations/{states["Closed"]}/close", null));
        states["Paused"] = await StartedAsync();
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, states["Paused"], NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        states["Expired"] = await StartedAsync();
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, states["Expired"], NegotiationStatus.Expired);
        Assert.Equal(Enum.GetNames<NegotiationStatus>().Order(), states.Keys.Order());

        foreach (var party in new[] { owner, buyer })
        {
            var answer = await ListAsync(party);
            texts.Add(answer.GetRawText());
            for (var i = 0; i < states.Count; i++)
            {
                var item = Item(answer, i).ToDictionary(f => f.Name, f => f.Value);
                Assert.Equal(states[item["status"].GetString()!], item["negotiationId"].GetGuid());
                Assert.Equal(item["status"].GetString() == "Agreed", item.ContainsKey("agreed.amount"));
                if (item.TryGetValue("agreed.amount", out var amount))
                    Assert.Equal((501.01m, "USD"), (amount.GetDecimal(), item["agreed.currency"].GetString()));
            }

            Assert.DoesNotContain(FieldsOf(answer), f => f.Name.Contains("photo", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("cover", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("participant", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("strategy", StringComparison.OrdinalIgnoreCase)
                || f.Name.Contains("guardrails", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("mail", StringComparison.OrdinalIgnoreCase));
        }

        foreach (var hidden in new[] { "TEST secret", "TEST hidden", "417.17", "538.38", "participant:", "@example" }
                     .Concat(new[] { owner, buyer }.SelectMany(p => new[] { p.Sub, p.DisplayName, p.ContactEmail, p.BotId.ToString("D"), p.AssistantKey })))
            Assert.All(texts, t => Assert.DoesNotContain(hidden, t, StringComparison.OrdinalIgnoreCase));
        // The start names what its own side has not set, never the other side's.
        Assert.All(texts.Take(5), t => Assert.DoesNotContain("\"highestValue\"", t, StringComparison.Ordinal));
        Assert.All(texts.Take(5), t => Assert.Contains("\"lowestValue\"", t, StringComparison.Ordinal));
    }
}

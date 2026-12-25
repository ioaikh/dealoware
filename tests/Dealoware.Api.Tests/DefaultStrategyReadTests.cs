using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63d's host: the Platform's test host (assistant keys, passes, the Platform alone), with a
/// PostgreSQL database of its own, since the tests write the platform defaults' table as they
/// need it.
/// </summary>
public sealed class DefaultStrategyReadHost : PlatformTestHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_reads";
}

/// <summary>
/// T63d (P4.3, E5.8, E5.9, T63 task document 2.5, 2.7, 2.8, 2.11, 3.1 to 3.5, 4.1): the reads
/// for the website and the person. <c>copiedFrom.default</c> and a platform default copy's
/// <c>state</c>, <c>guardrails.notSet</c>, the side's <c>goal</c> on the negotiation's
/// <c>GET .../strategy</c>, <c>GET /profile/default-strategy</c> with <c>atStart</c>, a person's
/// reads of the platform defaults, and an original's <c>copies</c> filter for default copies.
/// T63-14, T63-15, T63-23 (the list). Nothing makes default copies or goal rows before T63f: the
/// tests write them, and the platform defaults' rows, straight to the store. On both databases
/// (the PostgreSQL CI job runs this class by name).
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyReadTests : IClassFixture<DefaultStrategyReadHost>
{
    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    private static readonly string[] PersonMembers = ["id", "type", "name", "guardrails"];

    private static readonly string[] PersonGuardrailMembers = ["maxRounds", "endsAfterMinutes", "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal"];

    private readonly DefaultStrategyReadHost _host;

    public DefaultStrategyReadTests(DefaultStrategyReadHost host)
    {
        _host = host;
    }

    private Task<DoorwayParty> PartyAsync(string role) => DoorwayTestSupport.PartyAsync(_host, role);

    private static async Task<JsonElement> OkAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<string> RawOkAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    private static string AtStartOf(Guid listing) => $"/profile/default-strategy?artifactId={listing}";

    private static string[] NamesOf(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    private static string[] MembersOf(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToArray();

    /// <summary>A listing of <paramref name="owner"/> with the intent given, and a negotiation on it started by <paramref name="buyer"/>.</summary>
    private static async Task<(Guid Listing, Guid Negotiation)> NegotiationAsync(DoorwayParty owner, DoorwayParty buyer, string intent = "sell")
    {
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body(intent: intent));
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        return (listing, negotiation);
    }

    // ---- T63-14: copiedFrom.default, notSet, the goal --------------------------------------------

    [Fact]
    public async Task T63_14_CopiedFromDefault_OwnAndPlatformWithItsType_NotSetNamed_ABitWithAValueIsSet()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var (_, negotiation) = await NegotiationAsync(seller, buyer);
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST platform sale", "TEST guidance of the sale.", maxRounds: 5, acceptedTermsJson: """["Pick-up only"]""");
        var original = await CreateIdAsync(seller.Client, """{"name":"TEST own default","strategyBody":"Hold firm.","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD","maxRounds":4}}""");

        var now = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var buyers = await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.OfPlatform(PlatformDefaultSource.FromInUse(sale)!), buyer.Sub, negotiation, now);
        var sellers = await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.Own((await StoredAsync(_host, original))!), seller.Sub, negotiation, now);

        // The buyer's platform default copy: its source the row, its type, its prices not set.
        var read = await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation));
        var copy = read.GetProperty("attached");
        Assert.Equal(buyers.Id, copy.GetProperty("copyId").GetGuid());
        var from = copy.GetProperty("copiedFrom");
        Assert.Equal(["strategyId", "version", "state", "listingCopyId", "default"], MembersOf(from));
        Assert.Equal((sale.Id, 0u, "same"), (from.GetProperty("strategyId").GetGuid(), from.GetProperty("version").GetUInt32(), from.GetProperty("state").GetString()));
        Assert.Equal(JsonValueKind.Null, from.GetProperty("listingCopyId").ValueKind);
        Assert.Equal("""{"kind":"platform","type":"sale"}""", from.GetProperty("default").GetRawText());
        Assert.Equal("TEST platform sale", copy.GetProperty("name").GetString());
        Assert.Equal("TEST guidance of the sale.", copy.GetProperty("strategyBody").GetString());
        var guardrails = copy.GetProperty("guardrails");
        Assert.Equal(GuardrailMembers, MembersOf(guardrails));
        Assert.Equal(["lowestValue", "highestValue"], NamesOf(guardrails.GetProperty("notSet")));
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("lowestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("highestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("currency").ValueKind);
        Assert.Equal(5, guardrails.GetProperty("maxRounds").GetInt32());
        Assert.Equal(StrategyRules.EndOf(now, PlatformDefaultBuiltIns.EndsAfterMinutes), guardrails.GetProperty("latestEndAt").GetDateTimeOffset());
        Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.Equal(["Pick-up only"], NamesOf(guardrails.GetProperty("acceptedTerms")));
        Assert.Equal("negotiation", read.GetProperty("applies").GetProperty("from").GetString());

        // The seller's own default copy: kind own, no type; its end time not set.
        var sellersRead = await ReadTargetAsync(seller.Client, OnNegotiation(negotiation));
        var sellersCopy = sellersRead.GetProperty("attached");
        Assert.Equal(sellers.Id, sellersCopy.GetProperty("copyId").GetGuid());
        Assert.Equal("""{"kind":"own"}""", sellersCopy.GetProperty("copiedFrom").GetProperty("default").GetRawText());
        Assert.Equal((original, "same"), (sellersCopy.GetProperty("copiedFrom").GetProperty("strategyId").GetGuid(), sellersCopy.GetProperty("copiedFrom").GetProperty("state").GetString()));
        Assert.Equal(["endTime"], NamesOf(sellersCopy.GetProperty("guardrails").GetProperty("notSet")));
        Assert.Equal(40m, sellersCopy.GetProperty("guardrails").GetProperty("lowestValue").GetDecimal());
        Assert.Equal("USD", sellersCopy.GetProperty("guardrails").GetProperty("currency").GetString());

        // Each side reads its own only: nothing of the other side's copy or its kind.
        Assert.DoesNotContain(sellers.Id.ToString(), read.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("own", from.GetProperty("default").GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(buyers.Id.ToString(), sellersRead.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("platform", sellersRead.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // A bit counts only while its value is null: a value in the store is set, whatever the bit.
        await ReadAsync(_host, db => db.AttachedStrategies.Where(a => a.Id == buyers.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LowestValue, 10m).SetProperty(a => a.Currency, "USD")));
        Assert.Equal(StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit, (await DefaultStrategyStore.CopyAsync(_host, buyers.Id)).NotSet);
        var withValue = (await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("guardrails");
        Assert.Equal(["highestValue"], NamesOf(withValue.GetProperty("notSet")));
        Assert.Equal(10m, withValue.GetProperty("lowestValue").GetDecimal());

        // The same for the end time: a date over the bit is set, and so is a duration alone.
        await ReadAsync(_host, db => db.AttachedStrategies.Where(a => a.Id == sellers.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LatestEndAt, StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow.AddDays(1)))));
        Assert.Equal(StrategyParameters.EndTimeBit, (await DefaultStrategyStore.CopyAsync(_host, sellers.Id)).NotSet);
        Assert.Equal(0, (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("guardrails").GetProperty("notSet").GetArrayLength());
        await ReadAsync(_host, db => db.AttachedStrategies.Where(a => a.Id == sellers.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LatestEndAt, (DateTimeOffset?)null).SetProperty(a => a.EndsAfterMinutes, 60)));
        Assert.Equal(StrategyParameters.EndTimeBit, (await DefaultStrategyStore.CopyAsync(_host, sellers.Id)).NotSet);
        Assert.Equal(0, (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("guardrails").GetProperty("notSet").GetArrayLength());
    }

    [Fact]
    public async Task T63_14_APlatformDefaultCopysState_SameThenChangedThenDeleted_ABuiltInsWithNoRowDeleted_AnOwnDefaultCopysAsT21s()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var (_, negotiation) = await NegotiationAsync(seller, buyer);
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST platform sale", "TEST guidance.");
        await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.OfPlatform(PlatformDefaultSource.FromInUse(sale)!), buyer.Sub, negotiation);
        async Task<string?> StateAsync(DoorwayParty party)
            => (await ReadTargetAsync(party.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("copiedFrom").GetProperty("state").GetString();

        Assert.Equal("same", await StateAsync(buyer));

        // The operator's change (or an in-use choice) moves the row's version: changed.
        await ReadAsync(_host, db => db.PlatformDefaultStrategies.Where(p => p.Id == sale.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, 1u)));
        Assert.Equal("changed", await StateAsync(buyer));

        // Its delete (soft): deleted. The copy stays as it was.
        await ReadAsync(_host, db => db.PlatformDefaultStrategies.Where(p => p.Id == sale.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow).SetProperty(p => p.InUse, false)));
        Assert.Equal("deleted", await StateAsync(buyer));
        Assert.Equal("TEST platform sale", (await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("name").GetString());

        // A copy of the built-in from the code, made while no row could be read: deleted while its
        // fixed ID has no row, same once the seeded row exists unedited (task document 2.5).
        await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.OfPlatform(PlatformDefaultSource.From(PlatformDefaultBuiltIns.For(NegotiationTypes.Rental))), seller.Sub, negotiation);
        var builtIn = (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached").GetProperty("copiedFrom");
        Assert.Equal((PlatformDefaultBuiltIns.RentalId, 0u, "deleted"), (builtIn.GetProperty("strategyId").GetGuid(), builtIn.GetProperty("version").GetUInt32(), builtIn.GetProperty("state").GetString()));
        Assert.Equal("""{"kind":"platform","type":"rental"}""", builtIn.GetProperty("default").GetRawText());
        await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Rental, PlatformDefaultBuiltIns.RentalName, PlatformDefaultBuiltIns.RentalBody, id: PlatformDefaultBuiltIns.RentalId, builtIn: true);
        Assert.Equal("same", await StateAsync(seller));

        // An own default copy's state is T21's: read against the owner's original.
        var other = await PartyAsync("other");
        var (_, second) = await NegotiationAsync(seller, other);
        var original = await CreateIdAsync(other.Client, """{"name":"TEST own","guardrails":{"lowestValue":1,"currency":"USD"}}""");
        await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.Own((await StoredAsync(_host, original))!), other.Sub, second);
        async Task<string?> OwnStateAsync()
            => (await ReadTargetAsync(other.Client, OnNegotiation(second))).GetProperty("attached").GetProperty("copiedFrom").GetProperty("state").GetString();
        Assert.Equal("same", await OwnStateAsync());
        using (var edit = await PatchAsync(other.Client, original, """{"name":"TEST own, edited"}"""))
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal("changed", await OwnStateAsync());
        using (var delete = await SendAsync(other.Client, HttpMethod.Delete, $"/strategies/{original}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal("deleted", await OwnStateAsync());
    }

    [Fact]
    public async Task T63_14_TheGoal_OnTheNegotiationsGetOnly_EachSideItsOwn_FairValueNotPickedWithNoRow()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var (_, negotiation) = await NegotiationAsync(seller, buyer);
        static string GoalOf(JsonElement answer) => answer.GetProperty("goal").GetRawText();

        // No goal row (a negotiation started before T63): fair-value, not picked, for each side.
        // T63f: the start writes the rows, so they are removed in the store first.
        await StrategyTestSupport.ReadAsync(_host, db => db.NegotiationSideGoals.Where(g => g.NegotiationId == negotiation).ExecuteDeleteAsync());
        Assert.Equal("""{"goal":"fair-value","picked":false}""", GoalOf(await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation))));
        Assert.Equal("""{"goal":"fair-value","picked":false}""", GoalOf(await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))));

        // The rows as T63f's start will write them: each side reads its own, never the other's.
        await DefaultStrategyStore.SideGoalAsync(_host, negotiation, NegotiationSideGoal.SideA, NegotiationGoals.MaxValue, picked: true);
        await DefaultStrategyStore.SideGoalAsync(_host, negotiation, NegotiationSideGoal.SideB, NegotiationGoals.FewOffers, picked: true);
        var buyers = await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation));
        var sellers = await ReadTargetAsync(seller.Client, OnNegotiation(negotiation));
        Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits", "goal"], MembersOf(buyers));
        Assert.Equal("""{"goal":"max-value","picked":true}""", GoalOf(buyers));
        Assert.Equal("""{"goal":"few-offers","picked":true}""", GoalOf(sellers));
        Assert.DoesNotContain(NegotiationGoals.FewOffers, buyers.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(NegotiationGoals.MaxValue, sellers.GetRawText(), StringComparison.Ordinal);

        // A listing's GET, and the attach and edit answers, carry no goal.
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        Assert.False((await ReadTargetAsync(seller.Client, OnListing(listing))).TryGetProperty("goal", out _));
        var original = await CreateIdAsync(buyer.Client, """{"name":"TEST attached","guardrails":{"lowestValue":1,"highestValue":9,"currency":"USD"}}""");
        using (var attach = await AttachAsync(buyer.Client, OnNegotiation(negotiation), original))
            Assert.Equal(["negotiationId", "attached", "applies"], MembersOf(await JsonOfAsync(attach, HttpStatusCode.OK)));
        using (var edit = await EditCopyAsync(buyer.Client, OnNegotiation(negotiation), """{"name":"TEST attached, edited"}"""))
            Assert.Equal(["negotiationId", "attached", "applies"], MembersOf(await JsonOfAsync(edit, HttpStatusCode.OK)));

        // The policy denying Read on StrategyDefaults leaves the goal out; the rest is answered.
        await using var denying = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyDefaults));
        using var denied = ListingTestHarness.ClientOf(denying, buyer.Person);
        var withoutGoal = await ReadTargetAsync(denied, OnNegotiation(negotiation));
        Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits"], MembersOf(withoutGoal));
    }

    // ---- T63-14: GET /profile/default-strategy ---------------------------------------------------

    [Fact]
    public async Task T63_14_TheDefaultStrategy_WithoutAListing_TheMarkOrNull()
    {
        var person = await PartyAsync("person");
        Assert.Equal("""{"strategyId":null}""", await RawOkAsync(person.Client, "/profile/default-strategy"));

        var marked = await CreateIdAsync(person.Client, """{"name":"TEST mine","strategyBody":"Hold firm."}""");
        using (var mark = await SendAsync(person.Client, HttpMethod.Put, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        Assert.Equal($$"""{"strategyId":"{{marked}}","name":"TEST mine"}""", await RawOkAsync(person.Client, "/profile/default-strategy"));

        using (var unmark = await SendAsync(person.Client, HttpMethod.Delete, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.NoContent, unmark.StatusCode);
        Assert.Equal("""{"strategyId":null}""", await RawOkAsync(person.Client, "/profile/default-strategy"));

        // The marked original deleted: no mark.
        using (var mark = await SendAsync(person.Client, HttpMethod.Put, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        using (var delete = await SendAsync(person.Client, HttpMethod.Delete, $"/strategies/{marked}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal("""{"strategyId":null}""", await RawOkAsync(person.Client, "/profile/default-strategy"));
    }

    [Fact]
    public async Task T63_14_AtStart_TheOwnDefaultWhenMarked_ItsNotSetFromTheOriginalThenTheProfile()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var owner = await PartyAsync("owner");
        var person = await PartyAsync("person");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var marked = await CreateIdAsync(person.Client, """{"name":"TEST used cars","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD"}}""");
        using (var mark = await SendAsync(person.Client, HttpMethod.Put, $"/strategies/{marked}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);

        var raw = await RawOkAsync(person.Client, AtStartOf(listing));
        Assert.Equal(
            $$$"""{"strategyId":"{{{marked}}}","name":"TEST used cars","atStart":{"from":"own","strategyId":"{{{marked}}}","name":"TEST used cars","notSet":["endTime"]}}""",
            raw);
        Assert.DoesNotContain(owner.Sub, raw, StringComparison.OrdinalIgnoreCase);

        // The end time from the person's profile defaults: nothing not set.
        using (var defaults = await SendAsync(person.Client, HttpMethod.Put, "/profile/strategy-defaults", """{"endsAfterMinutes":60}"""))
            Assert.Equal(HttpStatusCode.OK, defaults.StatusCode);
        var atStart = (await OkAsync(person.Client, AtStartOf(listing))).GetProperty("atStart");
        Assert.Equal(0, atStart.GetProperty("notSet").GetArrayLength());

        // An own default whose prices come from sources of different currencies: both prices not set.
        var lowOnly = await CreateIdAsync(person.Client, """{"name":"TEST low only","guardrails":{"lowestValue":5,"currency":"USD"}}""");
        using (var mark = await SendAsync(person.Client, HttpMethod.Put, $"/strategies/{lowOnly}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        using (var defaults = await SendAsync(person.Client, HttpMethod.Put, "/profile/strategy-defaults", """{"endsAfterMinutes":60,"highestValue":50,"currency":"EUR"}"""))
            Assert.Equal(HttpStatusCode.OK, defaults.StatusCode);
        Assert.Equal(["lowestValue", "highestValue"], NamesOf((await OkAsync(person.Client, AtStartOf(listing))).GetProperty("atStart").GetProperty("notSet")));
    }

    [Fact]
    public async Task T63_14_AtStart_ThePlatformDefaultOfTheListingsType_ElseOthers_ElseTheBuiltIn()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var owner = await PartyAsync("owner");
        var person = await PartyAsync("person");
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST sale in use", "TEST guidance.");
        await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST sale draft", "TEST draft.", inUse: false);
        var rental = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Rental, "TEST rental in use", "TEST guidance.");
        var other = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Other, "TEST general in use", "TEST guidance.");
        async Task<string> AtStartAsync(string intent)
            => await RawOkAsync(person.Client, AtStartOf(await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body(intent: intent))));

        var onSale = await AtStartAsync("sell");
        Assert.Equal(
            $$$"""{"strategyId":null,"atStart":{"from":"platform","type":"sale","platformDefaultId":"{{{sale.Id}}}","name":"TEST sale in use","notSet":["lowestValue","highestValue"]}}""",
            onSale);
        Assert.DoesNotContain(owner.Sub, onSale, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TEST guidance.", onSale, StringComparison.Ordinal);
        Assert.Contains($"\"platformDefaultId\":\"{rental.Id}\"", await AtStartAsync("rent out"), StringComparison.Ordinal);

        // An intent outside the table is other; a type with no row in use falls to other's.
        Assert.Contains($"\"type\":\"other\",\"platformDefaultId\":\"{other.Id}\"", await AtStartAsync("barter"), StringComparison.Ordinal);
        Assert.Contains($"\"type\":\"other\",\"platformDefaultId\":\"{other.Id}\"", await AtStartAsync("provide"), StringComparison.Ordinal);

        // No row in use at all: the built-in of the type, from the code.
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        Assert.Equal(
            $$$"""{"strategyId":null,"atStart":{"from":"platform","type":"service","platformDefaultId":"{{{PlatformDefaultBuiltIns.ServiceId}}}","name":"{{{PlatformDefaultBuiltIns.ServiceName}}}","notSet":["lowestValue","highestValue"]}}""",
            await AtStartAsync("provide"));
    }

    [Fact]
    public async Task T63_14_AtStart_AListingASearchWouldNotShow_404_ABadId_400()
    {
        var owner = await PartyAsync("owner");
        var person = await PartyAsync("person");
        async Task Assert404Async(HttpClient client, Guid listing)
        {
            using var response = await client.GetAsync(AtStartOf(listing));
            await DoorwayTestSupport.AssertErrorAsync(response, HttpStatusCode.NotFound, DefaultStrategyReadEndpoints.ArtifactNotFound);
        }

        await Assert404Async(person.Client, Guid.NewGuid());
        var removed = await ListingTestHarness.CreateIdAsync(owner.Client);
        await ListingTestHarness.SetRemovedAsync(_host, removed);
        await Assert404Async(person.Client, removed);
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Completed, ListingStatus.Held, ListingStatus.Reserved })
        {
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
            await ListingTestHarness.SetStatusAsync(_host, listing, status);
            await Assert404Async(person.Client, listing);
        }

        // The caller's own listing: a search never shows it to its owner.
        await Assert404Async(owner.Client, await ListingTestHarness.CreateIdAsync(owner.Client));

        foreach (var query in new[] { "?artifactId=nope", "?artifactId=", $"?artifactId={Guid.NewGuid()}&artifactId={Guid.NewGuid()}" })
        {
            using var response = await person.Client.GetAsync("/profile/default-strategy" + query);
            Assert.Equal([DefaultStrategyReadEndpoints.ArtifactIdFault], await FaultsOfAsync(response));
        }
    }

    [Fact]
    public async Task T63_14_APolicyThatDeniesReadingStrategyDefaults_MakesTheDefaultStrategy404()
    {
        var person = await PartyAsync("person");
        await using var denying = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyDefaults));
        using var client = ListingTestHarness.ClientOf(denying, person.Person);
        using var response = await client.GetAsync("/profile/default-strategy");
        await AssertBare404Async(response);
    }

    // ---- T63-15: a person's reads of the platform defaults ---------------------------------------

    [Fact]
    public async Task T63_15_APersonReadsTheOneInUseForEachType_ItsNameTypeAndGuardrails_NeverTheGuidance()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var person = await PartyAsync("person");
        var inUse = new List<PlatformDefaultStrategy>();
        foreach (var type in NegotiationTypes.All.Reverse())
            inUse.Add(await DefaultStrategyStore.AddPlatformAsync(_host, type, $"TEST {type}", $"TEST guidance of {type}, for the operator.", maxRounds: 6, acceptedTermsJson: """["Delivered","Cash"]""", endsAfterMinutes: 600));
        var draft = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST draft", "TEST guidance of a draft.", inUse: false);
        var deleted = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Rental, "TEST deleted", "TEST guidance deleted.", inUse: false, deletedAt: DateTimeOffset.UtcNow);
        // In use and deleted: only the deletion keeps it out (the filtered index allows it).
        var deletedInUse = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Rental, "TEST deleted in use", "TEST guidance deleted in use.", inUse: true, deletedAt: DateTimeOffset.UtcNow);

        var raw = await RawOkAsync(person.Client, "/platform-default-strategies");
        var list = JsonDocument.Parse(raw).RootElement.EnumerateArray().ToList();
        Assert.Equal(NegotiationTypes.All, list.Select(i => i.GetProperty("type").GetString()));
        Assert.DoesNotContain("guidance", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("strategyBody", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(draft.Id.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(deleted.Id.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(deletedInUse.Id.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            var row = inUse.Single(r => r.NegotiationType == item.GetProperty("type").GetString());
            Assert.Equal(PersonMembers, MembersOf(item));
            Assert.Equal((row.Id, $"TEST {row.NegotiationType}"), (item.GetProperty("id").GetGuid(), item.GetProperty("name").GetString()));
            Assert.Equal(PersonGuardrailMembers, MembersOf(item.GetProperty("guardrails")));
            Assert.Equal(
                """{"maxRounds":6,"endsAfterMinutes":600,"acceptNeedsOwner":true,"acceptedTerms":["Delivered","Cash"],"stricterAfterDeal":false}""",
                item.GetProperty("guardrails").GetRawText());

            // Its own read answers it as the list does.
            Assert.Equal(item.GetRawText(), await RawOkAsync(person.Client, $"/platform-default-strategies/{row.Id}"));
        }

        // A row not in use (the operator's draft), a deleted one (in use or not) and an unknown ID: 404, no body.
        foreach (var id in new[] { draft.Id, deleted.Id, deletedInUse.Id, Guid.NewGuid() })
        {
            using var response = await person.Client.GetAsync($"/platform-default-strategies/{id}");
            await AssertBare404Async(response);
        }

        // With no row in use, the list is empty.
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        Assert.Equal("[]", await RawOkAsync(person.Client, "/platform-default-strategies"));
    }

    [Fact]
    public async Task T63_15_AnAssistantKeyAndItsToken_403_ThePlatformAlone_401_APassReads()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST sale", "TEST guidance.");
        var owner = await PartyAsync("owner");
        var person = await PartyAsync("person");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var paths = new[] { "/profile/default-strategy", AtStartOf(listing), "/platform-default-strategies", $"/platform-default-strategies/{sale.Id}" };
        var token = await SpeedTestSupport.TokenAsync(_host, person.AssistantKey);

        foreach (var client in new[] { person.Assistant, SpeedTestSupport.Bearer(_host, token) })
        {
            foreach (var path in paths)
            {
                using var response = await client.GetAsync(path);
                Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (response.StatusCode, await response.Content.ReadAsStringAsync()));
            }
        }

        foreach (var path in paths)
        {
            using var response = await PlatformTestSupport.SignedAsync(_host, HttpMethod.Get, path, null);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // A signed pass acts as its owner, as its full bot's key does.
        var pass = await PlatformTestSupport.IssuePassAsync(_host, person.Sub, PlatformTestSupport.NewSession());
        foreach (var path in paths)
        {
            using var byPass = await PlatformTestSupport.WithPassAsync(_host, pass, HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.OK, byPass.StatusCode);
            using var byKey = await person.Client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, byKey.StatusCode);
        }
    }

    [Fact]
    public async Task T63_15_APolicyThatDeniesThePlatformDefaultsClass_MakesTheirReads404()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST sale", "TEST guidance.");
        var owner = await PartyAsync("owner");
        var person = await PartyAsync("person");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);

        await using (var noRead = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.PlatformDefaultStrategy)))
        {
            using var client = ListingTestHarness.ClientOf(noRead, person.Person);
            foreach (var path in new[] { "/platform-default-strategies", $"/platform-default-strategies/{sale.Id}", AtStartOf(listing) })
            {
                using var response = await client.GetAsync(path);
                await AssertBare404Async(response);
            }

            // The mark alone does not need the class.
            Assert.Equal("""{"strategyId":null}""", await RawOkAsync(client, "/profile/default-strategy"));
        }

        await using var noList = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.List, FieldClass.PlatformDefaultStrategy));
        using var listing404 = ListingTestHarness.ClientOf(noList, person.Person);
        using (var list = await listing404.GetAsync("/platform-default-strategies"))
            await AssertBare404Async(list);
        using (var one = await listing404.GetAsync($"/platform-default-strategies/{sale.Id}"))
            Assert.Equal(HttpStatusCode.OK, one.StatusCode);
    }

    // ---- T63-23: an original's copies ------------------------------------------------------------

    [Fact]
    public async Task T63_23_AnOriginalsCopies_ListItsDefaultCopies_OnlyWhileTheNegotiationIsOpenOrPaused()
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var (_, negotiation) = await NegotiationAsync(seller, buyer);
        var (_, ended) = await NegotiationAsync(seller, buyer);
        var original = await CreateIdAsync(buyer.Client, """{"name":"TEST own default","guardrails":{"lowestValue":1,"highestValue":9,"currency":"USD"}}""");
        var stored = (await StoredAsync(_host, original))!;
        var live = await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.Own(stored), buyer.Sub, negotiation);
        var onEnded = await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.Own(stored), buyer.Sub, ended);
        // The seller's platform default copy is no original's copy.
        await DefaultStrategyStore.DefaultCopyAsync(_host, DefaultStrategySource.OfPlatform(PlatformDefaultSource.From(PlatformDefaultBuiltIns.For(NegotiationTypes.Sale))), seller.Sub, negotiation);

        async Task<Guid[]> ListedAsync()
        {
            var read = (await GetAsync(buyer.Client, original)).GetProperty("copies").EnumerateArray().Select(c => c.GetProperty("copyId").GetGuid()).ToArray();
            using var list = await buyer.Client.GetAsync("/strategies");
            var inList = (await JsonOfAsync(list, HttpStatusCode.OK)).EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == original)
                .GetProperty("copies").EnumerateArray().Select(c => c.GetProperty("copyId").GetGuid()).ToArray();
            Assert.Equal(read, inList);
            return read;
        }

        Assert.Equal([live.Id, onEnded.Id], await ListedAsync());
        var link = (await GetAsync(buyer.Client, original)).GetProperty("copies")[0];
        Assert.Equal(negotiation, link.GetProperty("negotiationId").GetGuid());
        Assert.Equal(JsonValueKind.Null, link.GetProperty("listingCopyId").ValueKind);

        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, ended, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        Assert.Equal([live.Id, onEnded.Id], await ListedAsync());
        foreach (var status in new[] { NegotiationStatus.Closed, NegotiationStatus.Agreed, NegotiationStatus.Expired })
        {
            await NegotiationDealHelper.SetNegotiationStatusAsync(_host, ended, status);
            Assert.Equal([live.Id], await ListedAsync());
        }

        // A soft-deleted negotiation: not listed either.
        await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == negotiation).ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        Assert.Empty(await ListedAsync());

        // A copy made by attaching is listed whatever its negotiation's status, as T21 lists it.
        var attachedOn = (await NegotiationAsync(seller, buyer)).Negotiation;
        var attached = (await AttachOkAsync(buyer.Client, OnNegotiation(attachedOn), original)).GetProperty("copyId").GetGuid();
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, attachedOn, NegotiationStatus.Closed);
        Assert.Equal([attached], await ListedAsync());
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
}

/// <summary>
/// T63d: rows written straight to the store, as T63c's console and seed and T63f's start will
/// write them: platform defaults, default copies and the sides' goals. The entities' factories
/// come with those pieces, so the rows are made here by their private constructors.
/// </summary>
internal static class DefaultStrategyStore
{
    /// <summary>Removes every platform default row, so a test sets the ones it needs (a host of its own).</summary>
    public static Task ResetPlatformAsync(WebApplicationFactory<Program> host)
        => StrategyTestSupport.ReadAsync(host, db => db.PlatformDefaultStrategies.ExecuteDeleteAsync());

    /// <summary>
    /// A platform default row. In use by default: any other row in use of its type is set not in
    /// use first, as the console's in-use choice does, so the filtered unique index holds.
    /// </summary>
    public static async Task<PlatformDefaultStrategy> AddPlatformAsync(
        WebApplicationFactory<Program> host,
        string type,
        string name,
        string body,
        bool inUse = true,
        int maxRounds = PlatformDefaultBuiltIns.MaxRounds,
        string? acceptedTermsJson = null,
        int endsAfterMinutes = PlatformDefaultBuiltIns.EndsAfterMinutes,
        Guid? id = null,
        bool builtIn = false,
        DateTimeOffset? deletedAt = null)
    {
        var now = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var row = New<PlatformDefaultStrategy>(new Dictionary<string, object?>
        {
            [nameof(PlatformDefaultStrategy.Id)] = id ?? Guid.NewGuid(),
            [nameof(PlatformDefaultStrategy.NegotiationType)] = type,
            [nameof(PlatformDefaultStrategy.Name)] = name,
            [nameof(PlatformDefaultStrategy.StrategyBody)] = body,
            [nameof(PlatformDefaultStrategy.MaxRounds)] = maxRounds,
            [nameof(PlatformDefaultStrategy.AcceptedTermsJson)] = acceptedTermsJson,
            [nameof(PlatformDefaultStrategy.StricterAfterDeal)] = false,
            [nameof(PlatformDefaultStrategy.EndsAfterMinutes)] = endsAfterMinutes,
            [nameof(PlatformDefaultStrategy.InUse)] = inUse,
            [nameof(PlatformDefaultStrategy.IsBuiltIn)] = builtIn,
            [nameof(PlatformDefaultStrategy.CreatedAt)] = now,
            [nameof(PlatformDefaultStrategy.UpdatedAt)] = now,
            [nameof(PlatformDefaultStrategy.DeletedAt)] = deletedAt is { } at ? StrategyRules.ToStoredInstant(at) : null,
        });
        await StrategyTestSupport.ReadAsync(host, async db =>
        {
            if (inUse && deletedAt is null)
            {
                await db.PlatformDefaultStrategies.Where(p => p.NegotiationType == type && p.InUse && p.DeletedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.InUse, false));
            }

            db.PlatformDefaultStrategies.Add(row);
            return await db.SaveChangesAsync();
        });
        return row;
    }

    /// <summary>
    /// A default copy of <paramref name="source"/> for the side of <paramref name="sub"/> on the
    /// negotiation, as T63f's start will make it: version 0, its parameters found by T63b's rule
    /// (no profile defaults), made at <paramref name="at"/> (now when left out). T63f: the start
    /// now gives the side its own default copy, so that one is removed first and this one written
    /// in its place, so the test chooses the source.
    /// </summary>
    public static async Task<AttachedStrategy> DefaultCopyAsync(
        WebApplicationFactory<Program> host,
        DefaultStrategySource source,
        string sub,
        Guid negotiation,
        DateTimeOffset? at = null)
    {
        var now = at ?? StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow);
        var copy = AttachedStrategy.DefaultCopy(source, sub, negotiation, 0, now, DefaultCopyParameters.Of(source, ParameterDefaults.None, now));
        await StrategyTestSupport.ReadAsync(host, async db =>
        {
            await db.AttachedStrategies
                .Where(a => a.OwnerParticipantId == sub
                            && a.TargetKind == StrategyTargetKind.Negotiation
                            && a.TargetId == negotiation
                            && a.DefaultKind != StrategyDefaultKind.None)
                .ExecuteDeleteAsync();
            db.AttachedStrategies.Add(copy);
            return await db.SaveChangesAsync();
        });
        return copy;
    }

    public static Task<AttachedStrategy> CopyAsync(WebApplicationFactory<Program> host, Guid id)
        => StrategyTestSupport.ReadAsync(host, db => db.AttachedStrategies.AsNoTracking().SingleAsync(a => a.Id == id));

    /// <summary>A side's goal row, as T63f's start writes it, in place of the one the start wrote.</summary>
    public static Task SideGoalAsync(WebApplicationFactory<Program> host, Guid negotiation, string side, string goal, bool picked)
    {
        var row = New<NegotiationSideGoal>(new Dictionary<string, object?>
        {
            [nameof(NegotiationSideGoal.NegotiationId)] = negotiation,
            [nameof(NegotiationSideGoal.Side)] = side,
            [nameof(NegotiationSideGoal.Goal)] = goal,
            [nameof(NegotiationSideGoal.Picked)] = picked,
            [nameof(NegotiationSideGoal.CreatedAt)] = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow),
        });
        return StrategyTestSupport.ReadAsync(host, async db =>
        {
            await db.NegotiationSideGoals.Where(g => g.NegotiationId == negotiation && g.Side == side).ExecuteDeleteAsync();
            db.NegotiationSideGoals.Add(row);
            return await db.SaveChangesAsync();
        });
    }

    /// <summary>An entity made by its private constructor, its members set by their private setters.</summary>
    private static T New<T>(IReadOnlyDictionary<string, object?> values)
        where T : class
    {
        var entity = (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
        foreach (var (name, value) in values)
            typeof(T).GetProperty(name)!.SetValue(entity, value);
        return entity;
    }
}

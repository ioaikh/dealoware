using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f's host for the start: the Platform's test host, with a PostgreSQL database of its own,
/// since the tests write the platform defaults' table as they need it.
/// </summary>
public sealed class DefaultStrategyStartHost : PlatformTestHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_starts";
}

/// <summary>
/// T63f (E5.8, E5.2, PRD decisions 116 to 120, 127; T63 task document 2.2, 2.3, 2.8, 2.17): the
/// start gives each side with no copy its default copy, in the start's transaction: the side's own
/// default (the original its participant marked), else the platform default in use for the
/// negotiation's type, else the one in use for <c>other</c>, else the built-in from the code. A
/// seller with a listing copy gets T62's start copy and a buyer naming <c>strategyId</c> T62's
/// copy, and no default. The start never depends on a default. T63-04, T63-05, T63-07, T63-23
/// (the template). On both databases (the PostgreSQL CI job runs this class by name). Each test
/// writes the platform defaults it needs first; the class's tests run one at a time.
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyStartTests : IClassFixture<DefaultStrategyStartHost>
{
    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static readonly Regex AnyTime = new("\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(\\.\\d+)?(Z|[+-]\\d{2}:\\d{2})", RegexOptions.Compiled);

    private readonly DefaultStrategyStartHost _host;

    public DefaultStrategyStartTests(DefaultStrategyStartHost host)
    {
        _host = host;
    }

    /// <summary>A person of the Platform (its test host takes no self-registration); <paramref name="role"/> names it in the test only.</summary>
    private Task<ListingParty> PartyAsync(string role) => PlatformTestSupport.PlatformPartyAsync(_host);

    /// <summary>The platform defaults a test starts from: one in use for <c>sale</c> and one for <c>other</c>, nothing else.</summary>
    private async Task<(PlatformDefaultStrategy Sale, PlatformDefaultStrategy Other)> PlatformAsync()
    {
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var sale = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Sale, "TEST platform sale", "TEST guidance of a sale.", maxRounds: 6, acceptedTermsJson: """["Pick-up only"]""");
        var other = await DefaultStrategyStore.AddPlatformAsync(_host, NegotiationTypes.Other, "TEST platform other", "TEST guidance of the rest.", endsAfterMinutes: 600);
        return (sale, other);
    }

    private static async Task OkAsync(HttpClient client, HttpMethod method, string path, string? json = null)
    {
        using var response = await SendAsync(client, method, path, json);
        await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>Makes <paramref name="original"/> the party's own default; its ID.</summary>
    private static async Task<Guid> MarkedAsync(ListingParty party, string original)
    {
        var id = await CreateIdAsync(party.Client, original);
        await OkAsync(party.Client, HttpMethod.Put, $"/strategies/{id}/default");
        return id;
    }

    private Task<Negotiation> NegotiationRowAsync(Guid negotiation)
        => ReadAsync(_host, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));

    /// <summary>The party's one copy on the negotiation, live; the test fails when it has another.</summary>
    private async Task<AttachedStrategy> OnlyCopyAsync(ListingParty party, Guid negotiation)
    {
        var row = Assert.Single(await SideRowsAsync(_host, party.Sub, negotiation));
        Assert.Null(row.DetachedAt);
        return row;
    }

    /// <summary>The party's copy as its <c>GET /negotiations/{id}/strategy</c> answers it; it applies.</summary>
    private static async Task<JsonElement> AttachedAsync(ListingParty party, Guid negotiation)
    {
        var read = await ReadTargetAsync(party.Client, OnNegotiation(negotiation));
        var attached = read.GetProperty("attached");
        Assert.Equal(attached.GetProperty("copyId").GetGuid(), read.GetProperty("applies").GetProperty("copyId").GetGuid());
        Assert.Equal("negotiation", read.GetProperty("applies").GetProperty("from").GetString());
        return attached;
    }

    private static string[] NamesOf(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    /// <summary>Asserts a platform default copy as answered: <paramref name="row"/>'s name, body and fixed guardrails, the prices not set, the end time from its duration.</summary>
    private static void AssertPlatformCopy(JsonElement copy, PlatformDefaultStrategy row, string type, DateTimeOffset startedAt)
    {
        Assert.Equal(0u, copy.GetProperty("version").GetUInt32());
        Assert.Equal(row.Name, copy.GetProperty("name").GetString());
        Assert.Equal(row.StrategyBody, copy.GetProperty("strategyBody").GetString());
        var from = copy.GetProperty("copiedFrom");
        Assert.Equal(row.Id, from.GetProperty("strategyId").GetGuid());
        Assert.Equal(JsonValueKind.Null, from.GetProperty("listingCopyId").ValueKind);
        Assert.Equal($$"""{"kind":"platform","type":"{{type}}"}""", from.GetProperty("default").GetRawText());
        var guardrails = copy.GetProperty("guardrails");
        Assert.Equal(GuardrailMembers, guardrails.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(["lowestValue", "highestValue"], NamesOf(guardrails.GetProperty("notSet")));
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("lowestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("highestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("currency").ValueKind);
        Assert.Equal(row.MaxRounds, guardrails.GetProperty("maxRounds").GetInt32());
        Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.False(guardrails.GetProperty("stricterAfterDeal").GetBoolean());
        Assert.Equal(StrategyRules.EndOf(startedAt, row.EndsAfterMinutes), guardrails.GetProperty("latestEndAt").GetDateTimeOffset());
    }

    // ---- T63-04: the start gives the defaults --------------------------------------------------

    [Fact]
    public async Task T63_04_APlainStart_EachSideThePlatformDefaultOfTheListingsType_TheMarkerSet()
    {
        var (sale, other) = await PlatformAsync();
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");

        // A sell listing: the type sale, for both sides.
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var row = await NegotiationRowAsync(negotiation);
        var startedAt = StrategyRules.ToStoredInstant(row.CreatedAt);
        Assert.True(row.StrategyDefaultsGiven);
        Assert.True(row.StrategyCopiedAtStart);
        foreach (var party in new[] { buyer, seller })
        {
            var stored = await OnlyCopyAsync(party, negotiation);
            Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Sale, 6, startedAt), (stored.DefaultKind, stored.DefaultType, stored.NotSet, stored.AttachedAt));
            AssertPlatformCopy(await AttachedAsync(party, negotiation), sale, NegotiationTypes.Sale, startedAt);
            Assert.Equal(["Pick-up only"], NamesOf((await AttachedAsync(party, negotiation)).GetProperty("guardrails").GetProperty("acceptedTerms")));
        }

        // An intent not in the table (barter): the type other.
        var barter = await ListingTestHarness.CreateIdAsync(seller.Client, ListingTestHarness.Body(intent: "barter"));
        var second = await NegotiationStartHelper.StartIdAsync(buyer.Client, barter);
        var secondAt = StrategyRules.ToStoredInstant((await NegotiationRowAsync(second)).CreatedAt);
        foreach (var party in new[] { buyer, seller })
        {
            Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Other), ((await OnlyCopyAsync(party, second)).DefaultKind, (await OnlyCopyAsync(party, second)).DefaultType));
            AssertPlatformCopy(await AttachedAsync(party, second), other, NegotiationTypes.Other, secondAt);
        }
    }

    [Fact]
    public async Task T63_04_OwnDefaults_EachSideItsOwn_ItsParametersFromTheOriginal_ElseTheProfile_ElseNotSet()
    {
        await PlatformAsync();
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var sellers = await MarkedAsync(seller, """{"name":"TEST seller's own","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD","maxRounds":4,"endsAfterMinutes":60}}""");
        var buyers = await MarkedAsync(buyer, """{"name":"TEST buyer's own","strategyBody":"Start low.","guardrails":{"maxRounds":3}}""");
        await OkAsync(buyer.Client, HttpMethod.Put, "/profile/strategy-defaults", """{"endsAfterMinutes":120,"noLimit":["highestValue"]}""");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);

        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var startedAt = StrategyRules.ToStoredInstant((await NegotiationRowAsync(negotiation)).CreatedAt);

        // The seller's: all from the original.
        var sellersRow = await OnlyCopyAsync(seller, negotiation);
        Assert.Equal((StrategyDefaultKind.Own, (string?)null, sellers, 0), (sellersRow.DefaultKind, sellersRow.DefaultType, sellersRow.SourceStrategyId, sellersRow.NotSet));
        var sellersCopy = await AttachedAsync(seller, negotiation);
        Assert.Equal("""{"kind":"own"}""", sellersCopy.GetProperty("copiedFrom").GetProperty("default").GetRawText());
        Assert.Equal(("TEST seller's own", "Hold at the asking price."), (sellersCopy.GetProperty("name").GetString(), sellersCopy.GetProperty("strategyBody").GetString()));
        var g = sellersCopy.GetProperty("guardrails");
        Assert.Equal((40m, 90m, "USD", 4), (g.GetProperty("lowestValue").GetDecimal(), g.GetProperty("highestValue").GetDecimal(), g.GetProperty("currency").GetString(), g.GetProperty("maxRounds").GetInt32()));
        Assert.Equal(StrategyRules.EndOf(startedAt, 60), g.GetProperty("latestEndAt").GetDateTimeOffset());
        Assert.Empty(NamesOf(g.GetProperty("notSet")));

        // The buyer's: the end time and "no highest" from the profile; the lowest not set.
        var buyersRow = await OnlyCopyAsync(buyer, negotiation);
        Assert.Equal((StrategyDefaultKind.Own, buyers, StrategyParameters.LowestValueBit), (buyersRow.DefaultKind, buyersRow.SourceStrategyId, buyersRow.NotSet));
        var buyersCopy = await AttachedAsync(buyer, negotiation);
        Assert.Equal("""{"kind":"own"}""", buyersCopy.GetProperty("copiedFrom").GetProperty("default").GetRawText());
        var b = buyersCopy.GetProperty("guardrails");
        Assert.Equal(["lowestValue"], NamesOf(b.GetProperty("notSet")));
        Assert.Equal(StrategyRules.EndOf(startedAt, 120), b.GetProperty("latestEndAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, b.GetProperty("highestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, b.GetProperty("currency").ValueKind);
        Assert.Equal(3, b.GetProperty("maxRounds").GetInt32());

        // The originals and the profile are not changed by the start.
        Assert.Equal(0u, (await StoredAsync(_host, sellers))!.Version);
        Assert.Equal(0u, (await StoredAsync(_host, buyers))!.Version);
    }

    [Fact]
    public async Task T63_04_ASellerWithAListingCopy_T62sStartCopy_ABuyerNamingAStrategy_T62sCopy_NoDefault_TheMarkerSet()
    {
        await PlatformAsync();
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        await MarkedAsync(seller, """{"name":"TEST seller's own"}""");
        await MarkedAsync(buyer, """{"name":"TEST buyer's own"}""");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var listingCopy = await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST on the listing"}"""));
        var named = await CreateIdAsync(buyer.Client, """{"name":"TEST named at the start"}""");

        var negotiation = (await NegotiationStartHelper.StartWithStrategyOkAsync(buyer.Client, listing, named)).GetProperty("id").GetGuid();

        var sellersRow = await OnlyCopyAsync(seller, negotiation);
        Assert.Equal((StrategyDefaultKind.None, listingCopy.GetProperty("copyId").GetGuid()), (sellersRow.DefaultKind, sellersRow.SourceCopyId));
        var buyersRow = await OnlyCopyAsync(buyer, negotiation);
        Assert.Equal((StrategyDefaultKind.None, named), (buyersRow.DefaultKind, buyersRow.SourceStrategyId));
        Assert.True((await NegotiationRowAsync(negotiation)).StrategyDefaultsGiven);
        Assert.Equal(2, await ReadAsync(_host, db => db.NegotiationSideGoals.CountAsync(g => g.NegotiationId == negotiation)));
    }

    // ---- T63-05: the start never depends on a default -------------------------------------------

    /// <summary>The start's answer with its IDs, times and the parties' subs taken out: what must be the same in every case.</summary>
    private static string Shape(string text, params string[] subs)
    {
        foreach (var sub in subs)
            text = text.Replace(sub, "SUB", StringComparison.Ordinal);
        return AnyTime.Replace(AnyId.Replace(text, "ID"), "TIME");
    }

    [Fact]
    public async Task T63_05_TheStartsStatusBodyLocationAndRefusal_TheSame_WithAnOwnDefault_APlatformDefault_OrAListingCopy()
    {
        await PlatformAsync();
        var answers = new List<(HttpStatusCode Status, string Body, string Location)>();
        var refusals = new List<(HttpStatusCode Status, string Body)>();
        foreach (var setup in new[] { "own", "platform", "listing" })
        {
            var seller = await PartyAsync("seller");
            var buyer = await PartyAsync("buyer");
            var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
            if (setup == "own")
                await MarkedAsync(seller, """{"name":"TEST seller's own","guardrails":{"lowestValue":40,"currency":"USD"}}""");
            if (setup == "listing")
                await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST on the listing"}"""));

            using (var refused = await NegotiationStartHelper.StartAsync(buyer.Client, listing, callerIntent: "sell"))
                refusals.Add((refused.StatusCode, Shape(await refused.Content.ReadAsStringAsync(), seller.Sub, buyer.Sub)));
            using var started = await NegotiationStartHelper.StartAsync(buyer.Client, listing);
            var body = await started.Content.ReadAsStringAsync();
            var id = JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
            Assert.Equal($"/negotiations/{id}", started.Headers.Location?.OriginalString);
            answers.Add((started.StatusCode, Shape(body, seller.Sub, buyer.Sub), Shape(started.Headers.Location!.OriginalString)));
            Assert.Equal(setup == "listing" ? StrategyDefaultKind.None : setup == "own" ? StrategyDefaultKind.Own : StrategyDefaultKind.Platform,
                (await OnlyCopyAsync(seller, id)).DefaultKind);
        }

        Assert.Equal(HttpStatusCode.Created, answers[0].Status);
        Assert.Equal(HttpStatusCode.BadRequest, refusals[0].Status);
        Assert.All(answers, a => Assert.Equal(answers[0], a));
        Assert.All(refusals, r => Assert.Equal(refusals[0], r));
        foreach (var (_, body, _) in answers)
        {
            foreach (var word in new[] { "default", "notSet", "goal", "TEST", "platform" })
                Assert.DoesNotContain(word, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task T63_05_TheMarkedOriginalDeleted_ThePlatforms_NoRowOfTheType_Others_NoRowAtAll_TheBuiltIn()
    {
        var (_, other) = await PlatformAsync();
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");

        // The seller's marked original deleted before the start: the platform default of the type.
        var own = await MarkedAsync(seller, """{"name":"TEST seller's own"}""");
        using (var delete = await seller.Client.DeleteAsync($"/strategies/{own}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var first = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Sale), ((await OnlyCopyAsync(seller, first)).DefaultKind, (await OnlyCopyAsync(seller, first)).DefaultType));

        // No row of the type in use (the sale row set not in use in the store): other's.
        await ReadAsync(_host, db => db.PlatformDefaultStrategies.Where(p => p.NegotiationType == NegotiationTypes.Sale)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.InUse, false)));
        var second = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        foreach (var party in new[] { seller, buyer })
        {
            var row = await OnlyCopyAsync(party, second);
            Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Other, other.Id, other.Name), (row.DefaultKind, row.DefaultType, row.SourceStrategyId, row.Name));
        }

        // No row at all: the built-in of the type from the code, with its fixed ID; the start never fails.
        await DefaultStrategyStore.ResetPlatformAsync(_host);
        var third = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        var startedAt = StrategyRules.ToStoredInstant((await NegotiationRowAsync(third)).CreatedAt);
        foreach (var party in new[] { seller, buyer })
        {
            var row = await OnlyCopyAsync(party, third);
            Assert.Equal(
                (StrategyDefaultKind.Platform, NegotiationTypes.Sale, PlatformDefaultBuiltIns.SaleId, PlatformDefaultBuiltIns.SaleName, PlatformDefaultBuiltIns.MaxRounds),
                (row.DefaultKind, row.DefaultType, row.SourceStrategyId, row.Name, row.MaxRounds));
            Assert.Equal(StrategyRules.EndOf(startedAt, PlatformDefaultBuiltIns.EndsAfterMinutes), row.LatestEndAt);
        }
    }

    // ---- T63-07: a default copy's parameters ------------------------------------------------------

    /// <summary>
    /// One case of 2.8 through the start: the buyer's original (marked, or none when null), its
    /// profile defaults (none when null), and the buyer's copy that the start made.
    /// </summary>
    private async Task<(AttachedStrategy Row, DateTimeOffset StartedAt)> BuyersCopyAsync(string? original, string? profile)
    {
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        if (original is not null)
            await MarkedAsync(buyer, original);
        if (profile is not null)
            await OkAsync(buyer.Client, HttpMethod.Put, "/profile/strategy-defaults", profile);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        return (await OnlyCopyAsync(buyer, negotiation), StrategyRules.ToStoredInstant((await NegotiationRowAsync(negotiation)).CreatedAt));
    }

    [Fact]
    public async Task T63_07_TheOriginalsDefaultWins_TheProfilesTakenWhenNone_NoLimitFromEither_NoneNotSet()
    {
        await PlatformAsync();
        const string Profile = """{"lowestValue":10,"highestValue":20,"currency":"EUR","endsAfterMinutes":999}""";

        // The original's defaults win over the profile's.
        var (wins, at) = await BuyersCopyAsync("""{"name":"TEST full","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD","endsAfterMinutes":60}}""", Profile);
        Assert.Equal((40m, 90m, "USD", StrategyRules.EndOf(at, 60), 0), (wins.LowestValue, wins.HighestValue, wins.Currency, wins.LatestEndAt, wins.NotSet));

        // The original with none: the profile's, values and "no limit".
        var (fromProfile, _) = await BuyersCopyAsync("""{"name":"TEST bare"}""", """{"lowestValue":10,"highestValue":20,"currency":"EUR","noLimit":["endTime"]}""");
        Assert.Equal((10m, 20m, "EUR", (DateTimeOffset?)null, 0), (fromProfile.LowestValue, fromProfile.HighestValue, fromProfile.Currency, fromProfile.LatestEndAt, fromProfile.NotSet));

        // "No limit" from the original, the end time from the profile.
        var (noLimit, at2) = await BuyersCopyAsync("""{"name":"TEST no limits","guardrails":{"noLimit":["lowestValue","highestValue"]}}""", """{"endsAfterMinutes":30}""");
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null, StrategyRules.EndOf(at2, 30), 0), (noLimit.LowestValue, noLimit.HighestValue, noLimit.Currency, noLimit.LatestEndAt, noLimit.NotSet));

        // None anywhere: each of the three not set.
        var (none, _) = await BuyersCopyAsync("""{"name":"TEST none"}""", null);
        Assert.Equal(7, none.NotSet);
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null, (DateTimeOffset?)null), (none.LowestValue, none.HighestValue, none.Currency, none.LatestEndAt));
        var (onlyEnd, _) = await BuyersCopyAsync("""{"name":"TEST end only","guardrails":{"noLimit":["endTime"]}}""", null);
        Assert.Equal(StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit, onlyEnd.NotSet);
    }

    [Fact]
    public async Task T63_07_AFailingSet_OrPricesInTwoCurrencies_LeaveBothPricesAndTheCurrencyNotSet_APlatformCopyNeverTakesTheProfile()
    {
        var (sale, _) = await PlatformAsync();
        const int Prices = StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit;

        // The lowest from the original above the highest from the profile: T21's checks fail.
        var (failing, _) = await BuyersCopyAsync("""{"name":"TEST low","guardrails":{"lowestValue":90,"currency":"USD","noLimit":["endTime"]}}""", """{"highestValue":40,"currency":"USD"}""");
        Assert.Equal((Prices, (decimal?)null, (decimal?)null, (string?)null), (failing.NotSet, failing.LowestValue, failing.HighestValue, failing.Currency));

        // A lowest from the original and a highest from the profile in another currency.
        var (twoCurrencies, _) = await BuyersCopyAsync("""{"name":"TEST USD","guardrails":{"lowestValue":40,"currency":"USD","noLimit":["endTime"]}}""", """{"highestValue":90,"currency":"EUR"}""");
        Assert.Equal((Prices, (decimal?)null, (decimal?)null, (string?)null), (twoCurrencies.NotSet, twoCurrencies.LowestValue, twoCurrencies.HighestValue, twoCurrencies.Currency));

        // A "no limit" lowest from an original in USD and a highest from the profile in EUR: the
        // sources' currencies differ, a "no limit" price's source counted too (T63b's decision 2,
        // end to end), so both prices and the currency are not set.
        var (noLimitTwoCurrencies, _) = await BuyersCopyAsync("""{"name":"TEST no limit in USD","guardrails":{"currency":"USD","noLimit":["endTime","lowestValue"]}}""", """{"highestValue":70,"currency":"EUR"}""");
        Assert.Equal((Prices, (decimal?)null, (decimal?)null, (string?)null), (noLimitTwoCurrencies.NotSet, noLimitTwoCurrencies.LowestValue, noLimitTwoCurrencies.HighestValue, noLimitTwoCurrencies.Currency));

        // No own default: the platform's, its prices not set even with the profile's prices, its end time from its duration.
        var (platform, at) = await BuyersCopyAsync(null, """{"lowestValue":10,"highestValue":20,"currency":"EUR","endsAfterMinutes":5}""");
        Assert.Equal((StrategyDefaultKind.Platform, Prices, (decimal?)null, (decimal?)null, (string?)null), (platform.DefaultKind, platform.NotSet, platform.LowestValue, platform.HighestValue, platform.Currency));
        Assert.Equal(StrategyRules.EndOf(at, sale.EndsAfterMinutes), platform.LatestEndAt);
    }

    // ---- T63-23: a default copy saved as a template -----------------------------------------------

    // A not-set parameter gives the new original no default (neither a value nor "no limit"), so
    // it is asked at the next assignment; a parameter with a value keeps it.
    [Fact]
    public async Task T63_23_ADefaultCopySavedAsATemplate_ANotSetParameterGivesNoDefault()
    {
        await PlatformAsync();
        var seller = await PartyAsync("seller");
        var buyer = await PartyAsync("buyer");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, await ListingTestHarness.CreateIdAsync(seller.Client));
        Assert.Equal(StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit, (await OnlyCopyAsync(buyer, negotiation)).NotSet);

        Guid saved;
        using (var template = await SendAsync(buyer.Client, HttpMethod.Post, OnNegotiation(negotiation) + "/template", """{"name":"TEST from the platform's"}"""))
            saved = (await JsonOfAsync(template, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        var original = (await StoredAsync(_host, saved))!;
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null), (original.Guardrails.LowestValue, original.Guardrails.HighestValue, original.Guardrails.Currency));
        Assert.Equal(0, original.Defaults.NoLimit & (StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit));
        Assert.NotNull(original.EndsAfterMinutes);
    }
}

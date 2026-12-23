using System.Globalization;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62e (E5.2, PRD decisions 116 to 118 and 120, task document 2.14): the parameters asked at
/// every assignment by <c>PUT .../strategy</c>: found from the request, else the strategy's
/// default, else the caller's profile default; refused with one fault per parameter not found;
/// the end time on the copy; the save to the profile. On both databases (the PostgreSQL CI job
/// runs this class by name). T62-25, T62-26 and T62-27, but for the start's
/// <c>strategyParameters</c>, which T62b adds.
/// </summary>
[Collection("WebAppTests")]
public class StrategyParameterTests
{
    private const string ProfileRoute = "/profile/strategy-defaults";

    private const string FarDate = "2031-01-31T10:00:00Z";

    private static readonly string[] NoPrices = ["lowestValue", "highestValue"];

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyParameterTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    /// <summary>An owner's listing and a buyer's negotiation on it: the owner is party B, with no copy on either.</summary>
    private async Task<(ListingParty Owner, Guid Listing, Guid Negotiation)> TargetsAsync()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        return (owner, listing, negotiation);
    }

    /// <summary>An assignment with exactly the members given: no parameters are added for the caller.</summary>
    private static Task<HttpResponseMessage> AssignAsync(HttpClient client, string target, Guid strategyId, object? parameters = null, bool? save = null)
        => SendAsync(client, HttpMethod.Put, target, JsonSerializer.Serialize(new { strategyId, parameters, saveAsMyDefaults = save }));

    private static async Task<JsonElement> AssignOkAsync(HttpClient client, string target, Guid strategyId, object? parameters = null, bool? save = null)
    {
        using var response = await AssignAsync(client, target, strategyId, parameters, save);
        return CopyIn(await JsonOfAsync(response, HttpStatusCode.OK));
    }

    /// <summary>An assignment; 200 or the test fails. The whole answer (the copy and <c>defaultsNotSaved</c>).</summary>
    private static async Task<JsonElement> AssignAnswerAsync(HttpClient client, string target, Guid strategyId, object? parameters = null, bool? save = null)
    {
        using var response = await AssignAsync(client, target, strategyId, parameters, save);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>The answer's <c>defaultsNotSaved</c>; null when it is left out.</summary>
    private static string? NotSavedOf(JsonElement answer)
        => answer.TryGetProperty("defaultsNotSaved", out var text) ? text.GetString() : null;

    private static async Task<JsonElement> SetProfileAsync(HttpClient client, object body)
    {
        using var response = await SendAsync(client, HttpMethod.Put, ProfileRoute, JsonSerializer.Serialize(body));
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> ProfileAsync(HttpClient client)
    {
        using var response = await client.GetAsync(ProfileRoute);
        return await JsonOfAsync(response, HttpStatusCode.OK);
    }

    /// <summary>The caller's profile defaults row as stored, or none.</summary>
    private Task<ParticipantStrategyDefaults?> ProfileRowAsync(string sub)
        => ReadAsync(_factory, db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == sub
                select d)
            .SingleOrDefaultAsync());

    private static DateTimeOffset TimeOf(JsonElement value)
        => DateTimeOffset.Parse(value.GetString()!, CultureInfo.InvariantCulture);

    private static decimal? Price(JsonElement guardrails, string member)
        => guardrails.GetProperty(member).ValueKind == JsonValueKind.Null ? null : guardrails.GetProperty(member).GetDecimal();

    /// <summary>The four parameters on a copy's answer: the end time as given there, the prices, the currency.</summary>
    private static (DateTimeOffset? LatestEndAt, int? EndsAfterMinutes, decimal? Lowest, decimal? Highest, string? Currency) Parameters(JsonElement copy)
    {
        var g = copy.GetProperty("guardrails");
        var end = g.GetProperty("latestEndAt");
        return (
            end.ValueKind == JsonValueKind.Null ? null : TimeOf(end),
            g.TryGetProperty("endsAfterMinutes", out var m) && m.ValueKind != JsonValueKind.Null ? m.GetInt32() : null,
            Price(g, "lowestValue"),
            Price(g, "highestValue"),
            g.GetProperty("currency").GetString());
    }

    private static (DateTimeOffset? LatestEndAt, int? EndsAfterMinutes, decimal? Lowest, decimal? Highest, string? Currency) P(
        DateTimeOffset? latestEndAt, int? endsAfterMinutes, decimal? lowest, decimal? highest, string? currency)
        => (latestEndAt, endsAfterMinutes, lowest, highest, currency);

    // ---- T62-25: how each parameter is found -------------------------------------------------

    [Fact]
    public async Task T62_25_TheValueGiven_WinsOverTheStrategysDefault_WhichWinsOverTheProfiles_OnAListingAndANegotiation()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var profile = await SetProfileAsync(owner.Client, new { endsAfterMinutes = 300, lowestValue = 10, highestValue = 1000, currency = "EUR" });
        var withDefaults = await CreateIdAsync(owner.Client, """{"name":"TEST defaults","guardrails":{"endsAfterMinutes":600,"lowestValue":20,"currency":"USD"}}""");
        var without = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        // The strategy's defaults over the profile's; the highest value given over the profile's.
        var copy = await AssignOkAsync(owner.Client, OnListing(listing), withDefaults, new { highestValue = 500 });
        Assert.Equal(P(null, 600, 20m, 500m, "USD"), Parameters(copy));
        copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), withDefaults, new { highestValue = 500 });
        var attachedAt = TimeOf(copy.GetProperty("attachedAt"));
        Assert.Equal(P(attachedAt.AddMinutes(600), null, 20m, 500m, "USD"), Parameters(copy));
        Assert.False(copy.GetProperty("guardrails").TryGetProperty("endsAfterMinutes", out _));

        // No strategy default: the profile's.
        copy = await AssignOkAsync(owner.Client, OnListing(listing), without);
        Assert.Equal(P(null, 300, 10m, 1000m, "EUR"), Parameters(copy));
        copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), without);
        Assert.Equal(P(TimeOf(copy.GetProperty("attachedAt")).AddMinutes(300), null, 10m, 1000m, "EUR"), Parameters(copy));

        // Every value given: over both.
        var given = new { endsAfterMinutes = 60, lowestValue = 30, highestValue = 40, currency = "gbp" };
        copy = await AssignOkAsync(owner.Client, OnListing(listing), withDefaults, given);
        Assert.Equal(P(null, 60, 30m, 40m, "GBP"), Parameters(copy));
        copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), without, given);
        Assert.Equal(P(TimeOf(copy.GetProperty("attachedAt")).AddMinutes(60), null, 30m, 40m, "GBP"), Parameters(copy));

        // Without saveAsMyDefaults the profile is unchanged.
        Assert.Equal(profile.GetRawText(), (await ProfileAsync(owner.Client)).GetRawText());
    }

    [Fact]
    public async Task T62_25_NoneFound_400_OneFaultPerMissingParameter_NothingStored_AnEmptyParameterIsNotTaken()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        foreach (var target in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            foreach (var save in new bool?[] { null, true })
            {
                using (var none = await AssignAsync(owner.Client, target, bare, save: save))
                    Assert.Equal([StrategyParameters.EndTimeMissing, StrategyParameters.LowestValueMissing, StrategyParameters.HighestValueMissing], await FaultsOfAsync(none));

                // A price given: the currency is asked too.
                using (var priced = await AssignAsync(owner.Client, target, bare, new { lowestValue = 5 }, save))
                    Assert.Equal([StrategyParameters.EndTimeMissing, StrategyParameters.HighestValueMissing, StrategyParameters.CurrencyMissing], await FaultsOfAsync(priced));

                // A parameter sent empty is not given, and an empty noLimit names none.
                using (var empty = await AssignAsync(owner.Client, target, bare, new { endsAfterMinutes = (int?)null, lowestValue = (decimal?)null, highestValue = (decimal?)null, currency = (string?)null, noLimit = Array.Empty<string>() }, save))
                    Assert.Equal([StrategyParameters.EndTimeMissing, StrategyParameters.LowestValueMissing, StrategyParameters.HighestValueMissing], await FaultsOfAsync(empty));
            }
        }

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
        Assert.Null(await ProfileRowAsync(owner.Sub));
        Assert.Equal(JsonValueKind.Null, (await ReadTargetAsync(owner.Client, OnListing(listing))).GetProperty("copy").ValueKind);
    }

    [Fact]
    public async Task T62_25_NoLimit_GivenOrAsADefault_IsTaken_TheCurrencyNotAskedWhenBothPricesHaveNoLimit()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var unlimited = await CreateIdAsync(owner.Client, """{"name":"TEST no limits","guardrails":{"noLimit":["highestValue","endTime","lowestValue"]}}""");
        var none = ((DateTimeOffset?)null, (int?)null, (decimal?)null, (decimal?)null, (string?)null);

        foreach (var target in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            // Given.
            Assert.Equal(none, Parameters(await AssignOkAsync(owner.Client, target, bare, new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } })));
            // The strategy's default.
            Assert.Equal(none, Parameters(await AssignOkAsync(owner.Client, target, unlimited)));
        }

        // The profile's default.
        var other = await TargetsAsync();
        await SetProfileAsync(other.Owner.Client, new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } });
        var theirs = await CreateIdAsync(other.Owner.Client, """{"name":"TEST none"}""");
        foreach (var target in new[] { OnListing(other.Listing), OnNegotiation(other.Negotiation) })
            Assert.Equal(none, Parameters(await AssignOkAsync(other.Owner.Client, target, theirs)));
    }

    /// <summary>Faults of form, each alone: refused before anything is read (the strategy here is unknown).</summary>
    [Theory]
    [InlineData("""{"lowestValue":5,"currency":"USD","noLimit":["lowestValue"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"endsAfterMinutes":60,"noLimit":["endTime"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"noLimit":["currency"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"endsAfterMinutes":60,"latestEndAt":"2031-01-31T10:00:00Z"}""", StrategyRules.EndTimeBothForms)]
    [InlineData("""{"endsAfterMinutes":0}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"endsAfterMinutes":525601}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"endsAfterMinutes":-1}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"latestEndAt":"2001-01-01T00:00:00Z"}""", StrategyRules.LatestEndAtNotAfterNow)]
    [InlineData("""{"lowestValue":50,"highestValue":40,"currency":"USD"}""", StrategyRules.LowestAboveHighest)]
    [InlineData("""{"currency":"US"}""", StrategyRules.CurrencyNotThreeLetters)]
    public async Task T62_25_AFaultOfForm_400_BeforeAnythingIsRead(string parameters, string fault)
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        foreach (var target in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            using var response = await SendAsync(owner.Client, HttpMethod.Put, target, $$"""{"strategyId":"{{Guid.NewGuid()}}","parameters":{{parameters}}}""");
            Assert.Equal([fault], await FaultsOfAsync(response));
        }

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
    }

    [Fact]
    public async Task T62_25_TheBoundsOfADuration_1And525600_AreTaken()
    {
        var (owner, listing, _) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        foreach (var minutes in new[] { 1, 525600 })
            Assert.Equal(minutes, Parameters(await AssignOkAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = minutes, noLimit = NoPrices })).EndsAfterMinutes);
    }

    [Fact]
    public async Task T62_25_T21sFaults_OnValuesTakenFromDefaults_AProfileLowestAboveTheStrategysHighest_400()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        await SetProfileAsync(owner.Client, new { endsAfterMinutes = 60, lowestValue = 500, currency = "USD" });
        var capped = await CreateIdAsync(owner.Client, """{"name":"TEST capped","guardrails":{"highestValue":100,"currency":"USD"}}""");

        foreach (var target in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            using var response = await AssignAsync(owner.Client, target, capped, save: true);
            Assert.Equal([StrategyRules.LowestAboveHighest], await FaultsOfAsync(response));
        }

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
        Assert.Equal(1u, (await ProfileRowAsync(owner.Sub))!.Version);
    }

    [Fact]
    public async Task T62_25_WhereTwoRefusalsMeet_TheOriginalAndTheTargetComeBeforeAMissingParameter()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        // An unknown original: 404 before the parameters are found.
        using (var unknown = await AssignAsync(owner.Client, OnListing(listing), Guid.NewGuid()))
            await AssertErrorAsync(unknown, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);

        // An ended negotiation: 409 (the target comes first).
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, NegotiationStatus.Closed);
        using (var ended = await AssignAsync(owner.Client, OnNegotiation(negotiation), bare))
            await AssertErrorAsync(ended, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
    }

    // ---- T62-26: the end time on the copy -----------------------------------------------------

    [Fact]
    public async Task T62_26_OnANegotiation_ADateIsKept_ADurationIsTheAssignmentsTimePlusIt()
    {
        var (owner, _, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        var copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), bare, new { latestEndAt = "2031-01-31T12:00:00+02:00", noLimit = NoPrices });
        Assert.Equal(DateTimeOffset.Parse(FarDate, CultureInfo.InvariantCulture), Parameters(copy).LatestEndAt);

        copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), bare, new { endsAfterMinutes = 1440, noLimit = NoPrices });
        var row = (await SideRowsAsync(_factory, owner.Sub, negotiation)).Single(r => r.DetachedAt is null);
        Assert.Equal(row.AttachedAt.AddMinutes(1440), row.LatestEndAt);
        Assert.Null(row.EndsAfterMinutes);
        Assert.Equal(TimeOf(copy.GetProperty("attachedAt")).AddMinutes(1440), Parameters(copy).LatestEndAt);
    }

    [Fact]
    public async Task T62_26_OnAListing_ADurationIsKept_AndEachStartCopyGetsItsOwnStartTimePlusIt()
    {
        var (owner, listing, _) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var copy = await AssignOkAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = 1440, noLimit = NoPrices });
        Assert.Equal(P(null, 1440, null, null, null), Parameters(copy));
        var listingCopy = (await SideRowsAsync(_factory, owner.Sub, listing)).Single();
        Assert.Equal((1440, (DateTimeOffset?)null), (listingCopy.EndsAfterMinutes, listingCopy.LatestEndAt));

        // Two starts: each start copy ends a day after its own negotiation's start.
        foreach (var buyer in new[] { await PartyAsync("strategy-buyer"), await PartyAsync("strategy-buyer") })
        {
            var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
            var startedAt = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.CreatedAt).SingleAsync());
            var startCopy = (await SideRowsAsync(_factory, owner.Sub, negotiation)).Single();
            Assert.Equal(StrategyRules.ToStoredInstant(startedAt).AddMinutes(1440), startCopy.LatestEndAt);
            Assert.Null(startCopy.EndsAfterMinutes);
        }

        // Two starts a day apart get dates a day apart (the start's time is the negotiation's own).
        var first = new DateTimeOffset(2030, 3, 1, 9, 30, 15, TimeSpan.Zero);
        var a = AttachedStrategy.CopyAtStart(listingCopy, Guid.NewGuid(), 0u, first, first);
        var b = AttachedStrategy.CopyAtStart(listingCopy, Guid.NewGuid(), 0u, first.AddDays(1), first.AddDays(1));
        Assert.Equal(first.AddDays(1), a.LatestEndAt);
        Assert.Equal(TimeSpan.FromDays(1), b.LatestEndAt - a.LatestEndAt);
    }

    [Fact]
    public async Task T62_26_OnAListing_ADateIsCopiedToTheStartCopyAsItIs()
    {
        var (owner, listing, _) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        await AssignOkAsync(owner.Client, OnListing(listing), bare, new { latestEndAt = FarDate, noLimit = NoPrices });
        var listingCopy = (await SideRowsAsync(_factory, owner.Sub, listing)).Single();
        Assert.Equal(((int?)null, (DateTimeOffset?)DateTimeOffset.Parse(FarDate, CultureInfo.InvariantCulture)), (listingCopy.EndsAfterMinutes, listingCopy.LatestEndAt));

        var negotiation = await NegotiationStartHelper.StartIdAsync((await PartyAsync("strategy-buyer")).Client, listing);
        Assert.Equal(listingCopy.LatestEndAt, (await SideRowsAsync(_factory, owner.Sub, negotiation)).Single().LatestEndAt);
    }

    [Fact]
    public async Task T62_26_APatch_ADurationClearsAListingCopysDate_ADateClearsItsDuration_OnANegotiationTheEditsTimePlusIt()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        await AssignOkAsync(owner.Client, OnListing(listing), bare, new { latestEndAt = FarDate, noLimit = NoPrices });

        var copy = await EditCopyOkAsync(owner.Client, OnListing(listing), """{"guardrails":{"endsAfterMinutes":120}}""");
        Assert.Equal(P(null, 120, null, null, null), Parameters(copy));
        var row = (await SideRowsAsync(_factory, owner.Sub, listing)).Single();
        Assert.Equal((120, (DateTimeOffset?)null), (row.EndsAfterMinutes, row.LatestEndAt));

        copy = await EditCopyOkAsync(owner.Client, OnListing(listing), """{"guardrails":{"latestEndAt":"2031-01-31T10:00:00Z"}}""");
        Assert.Equal(P(DateTimeOffset.Parse(FarDate, CultureInfo.InvariantCulture), null, null, null, null), Parameters(copy));
        row = (await SideRowsAsync(_factory, owner.Sub, listing)).Single();
        Assert.Equal(((int?)null, (DateTimeOffset?)DateTimeOffset.Parse(FarDate, CultureInfo.InvariantCulture)), (row.EndsAfterMinutes, row.LatestEndAt));

        using (var both = await EditCopyAsync(owner.Client, OnListing(listing), """{"guardrails":{"endsAfterMinutes":120,"latestEndAt":"2031-01-31T10:00:00Z"}}"""))
            Assert.Equal([StrategyRules.EndTimeBothForms], await FaultsOfAsync(both));
        using (var outOfRange = await EditCopyAsync(owner.Client, OnListing(listing), """{"guardrails":{"endsAfterMinutes":525601}}"""))
            Assert.Equal([StrategyRules.EndsAfterMinutesOutOfRange], await FaultsOfAsync(outOfRange));

        await AssignOkAsync(owner.Client, OnNegotiation(negotiation), bare, new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } });
        copy = await EditCopyOkAsync(owner.Client, OnNegotiation(negotiation), """{"guardrails":{"endsAfterMinutes":120}}""");
        Assert.Equal(TimeOf(copy.GetProperty("updatedAt")).AddMinutes(120), Parameters(copy).LatestEndAt);
        Assert.False(copy.GetProperty("guardrails").TryGetProperty("endsAfterMinutes", out _));
    }

    // ---- T62-27: saving to the profile --------------------------------------------------------

    [Fact]
    public async Task T62_27_OnlyWithTheFlag_OnlyWhatHadNoDefault_NotAnOverride_NotANoLimitDefault_TheNextAssignmentTakesThem()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        // The lowest value defaults to "no limit"; the end time, the highest value and the currency have no default.
        var original = await CreateIdAsync(owner.Client, """{"name":"TEST some","guardrails":{"maxRounds":3,"noLimit":["lowestValue"]}}""");
        var given = new { endsAfterMinutes = 90, lowestValue = 25, highestValue = 300, currency = "eur" };

        // Without the flag, or with it false: nothing saved.
        foreach (var save in new bool?[] { null, false })
            await AssignOkAsync(owner.Client, OnListing(listing), original, given, save);
        Assert.Null(await ProfileRowAsync(owner.Sub));

        // With it: the end time, the highest value and the currency; not the lowest, which
        // overrode the strategy's "no limit" default.
        var answer = await AssignAnswerAsync(owner.Client, OnListing(listing), original, given, true);
        Assert.Null(NotSavedOf(answer));
        var copy = CopyIn(answer);
        Assert.Equal(P(null, 90, 25m, 300m, "EUR"), Parameters(copy));
        var row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((90, (decimal?)null, (decimal?)300m, "EUR", 0, 1u), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version));

        // The next assignment of a strategy without defaults takes them; the lowest is still asked.
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        using (var missing = await AssignAsync(owner.Client, OnNegotiation(negotiation), bare))
            Assert.Equal([StrategyParameters.LowestValueMissing], await FaultsOfAsync(missing));
        copy = await AssignOkAsync(owner.Client, OnNegotiation(negotiation), bare, new { noLimit = new[] { "lowestValue" } });
        Assert.Equal(P(TimeOf(copy.GetProperty("attachedAt")).AddMinutes(90), null, null, 300m, "EUR"), Parameters(copy));

        // A price that had no default, given in another currency than the profile's (the owner's
        // answer of 23 December 2026): the assignment is made, nothing is saved, the answer says why.
        answer = await AssignAnswerAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = 30, lowestValue = 1, highestValue = 2, currency = "GBP" }, true);
        Assert.Equal(P(null, 30, 1m, 2m, "GBP"), Parameters(CopyIn(answer)));
        Assert.Equal(StrategyParameters.DefaultsCurrencyDiffers, NotSavedOf(answer));
        row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((90, (decimal?)null, (decimal?)300m, "EUR", 0, 1u), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version));

        // In the profile's currency: values that override the profile's defaults are not saved;
        // the lowest, which had none, is.
        answer = await AssignAnswerAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = 30, lowestValue = 1, highestValue = 2, currency = "EUR" }, true);
        Assert.Null(NotSavedOf(answer));
        row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((90, (decimal?)1m, (decimal?)300m, "EUR", 0, 2u), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version));
    }

    // A price saved while the profile holds no currency takes the copy's currency with it, here
    // the strategy's, so the profile reads back as a set its own PUT takes. A later price whose
    // copy's currency (again the strategy's) is another one is not saved.
    [Fact]
    public async Task T62_27_APriceSavedWithNoProfileCurrency_TakesTheCopysCurrency_TheSetReadsBackAndSavesAsItIs()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var euros = await CreateIdAsync(owner.Client, """{"name":"TEST euros","guardrails":{"currency":"EUR","noLimit":["highestValue"]}}""");
        var answer = await AssignAnswerAsync(owner.Client, OnListing(listing), euros, new { lowestValue = 100, noLimit = new[] { "endTime" } }, true);
        Assert.Null(NotSavedOf(answer));
        var row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal(((int?)null, (decimal?)100m, (decimal?)null, "EUR", StrategyParameters.EndTimeBit),
            (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit));

        // The set read back is taken by the profile's own PUT, unchanged.
        var read = await ProfileAsync(owner.Client);
        var sentBack = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(read.GetRawText())!;
        sentBack.Remove("updatedAt");
        Assert.Equal(row.Version + 1, (await SetProfileAsync(owner.Client, sentBack)).GetProperty("version").GetUInt32());

        // A strategy in dollars with no highest default (nor has the profile one): the highest
        // given is a price in dollars, which the profile (in euros) does not take; the assignment
        // is made.
        var dollars = await CreateIdAsync(owner.Client, """{"name":"TEST dollars","guardrails":{"currency":"USD","noLimit":["endTime","lowestValue"]}}""");
        var before = (await ProfileRowAsync(owner.Sub))!;
        answer = await AssignAnswerAsync(owner.Client, OnNegotiation(negotiation), dollars, new { highestValue = 500 }, true);
        Assert.Equal(StrategyParameters.DefaultsCurrencyDiffers, NotSavedOf(answer));
        Assert.Equal("USD", Parameters(CopyIn(answer)).Currency);
        var after = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((before.HighestValue, before.NoLimit, before.Version), (after.HighestValue, after.NoLimit, after.Version));
    }

    // The profile as it would be after the save would fail its own PUT's checks (its lowest
    // above the highest saved): nothing is saved, not even the end time, the assignment is made
    // and the answer says why; the same when the same unchanged original is attached again.
    [Fact]
    public async Task T62_27_ASaveThatWouldPutTheProfilesLowestAboveItsHighest_SavesNothing_TheAssignmentIsMade_AlsoWhenUnchanged()
    {
        var (owner, listing, _) = await TargetsAsync();
        await SetProfileAsync(owner.Client, new { lowestValue = 200, currency = "USD" });
        var before = (await ProfileRowAsync(owner.Sub))!;
        var lowestNoLimit = await CreateIdAsync(owner.Client, """{"name":"TEST no lowest","guardrails":{"noLimit":["lowestValue"]}}""");
        var parameters = new { highestValue = 50, noLimit = new[] { "endTime" } };

        var answer = await AssignAnswerAsync(owner.Client, OnListing(listing), lowestNoLimit, parameters, true);
        Assert.Equal(StrategyParameters.DefaultsLowestAboveHighest, NotSavedOf(answer));
        Assert.Equal(P(null, null, null, 50m, "USD"), Parameters(CopyIn(answer)));
        var copy = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));

        answer = await AssignAnswerAsync(owner.Client, OnListing(listing), lowestNoLimit, parameters, true);
        Assert.Equal(StrategyParameters.DefaultsLowestAboveHighest, NotSavedOf(answer));
        Assert.Equal(copy.Id, Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).Id);

        var row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((before.EndsAfterMinutes, before.LowestValue, before.HighestValue, before.Currency, before.NoLimit, before.Version, before.UpdatedAt),
            (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version, row.UpdatedAt));
    }

    [Fact]
    public async Task T62_27_ADateIsNotSaved_NoLimitGivenIsSaved_ARefusedAssignmentSavesNothing()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        using (var refused = await AssignAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = 60 }, true))
            Assert.Equal([StrategyParameters.LowestValueMissing, StrategyParameters.HighestValueMissing], await FaultsOfAsync(refused));
        Assert.Null(await ProfileRowAsync(owner.Sub));

        await AssignOkAsync(owner.Client, OnNegotiation(negotiation), bare, new { latestEndAt = FarDate, noLimit = NoPrices }, true);
        var row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Null(row.EndsAfterMinutes);
        Assert.Equal(StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit, row.NoLimit);
        Assert.Equal(["highestValue", "lowestValue"], (await ProfileAsync(owner.Client)).GetProperty("noLimit").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task T62_27_AProfileWithALowestDefault_ThenASaveOfTheEndTime_BothDefaultsThere()
    {
        var (owner, listing, _) = await TargetsAsync();
        await SetProfileAsync(owner.Client, new { lowestValue = 10, currency = "USD", noLimit = new[] { "highestValue" } });
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var before = (await ProfileRowAsync(owner.Sub))!;

        await AssignOkAsync(owner.Client, OnListing(listing), bare, new { endsAfterMinutes = 45 }, true);
        var row = (await ProfileRowAsync(owner.Sub))!;
        Assert.Equal((45, (decimal?)10m, (decimal?)null, "USD", StrategyParameters.HighestValueBit), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit));
        Assert.Equal(before.Version + 1, row.Version);
        Assert.Equal(before.CreatedAt, row.CreatedAt);

        // An end time of "no limit" saved the same way, the other defaults kept.
        var other = await TargetsAsync();
        await SetProfileAsync(other.Owner.Client, new { lowestValue = 10, currency = "USD", noLimit = new[] { "highestValue" } });
        await AssignOkAsync(other.Owner.Client, OnListing(other.Listing), await CreateIdAsync(other.Owner.Client, """{"name":"TEST none"}"""), new { noLimit = new[] { "endTime" } }, true);
        row = (await ProfileRowAsync(other.Owner.Sub))!;
        Assert.Equal(((int?)null, (decimal?)10m, "USD", StrategyParameters.HighestValueBit | StrategyParameters.EndTimeBit), (row.EndsAfterMinutes, row.LowestValue, row.Currency, row.NoLimit));
    }
}

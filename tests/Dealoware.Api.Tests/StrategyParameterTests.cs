using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62e (E5.2, PRD decisions 116 to 118 and 120, task document 2.14): the parameters asked at
/// every assignment by <c>PUT .../strategy</c>: found from the request, else the strategy's
/// default, else the caller's profile default; refused with one fault per parameter not found;
/// the end time on the copy; the save to the profile. On both databases (the PostgreSQL CI job
/// runs this class by name). T62-25, T62-26 and T62-27. T62b: the same for the start's
/// <c>strategyId</c> with <c>strategyParameters</c> and <c>saveAsMyDefaults</c> (task document
/// 2.4), whose 201 carries <c>defaultsNotSaved</c> when a save asked for was skipped.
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

    /// <summary>An owner's listing and a buyer's negotiation on it: the owner is party B, with no copy on the listing and, on the negotiation, only the start's platform default (T63f).</summary>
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

        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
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

        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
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

        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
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

        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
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

    /// <summary>
    /// A date a few seconds ahead, as a request sends it, set in <paramref name="date"/> for
    /// <see cref="HeldPast"/>. It is made only once <paramref name="client"/>'s host has started and
    /// answered a request of the same caller: on a slow machine the start alone can take longer than
    /// these seconds, and the date would have passed before the body's check saw it.
    /// </summary>
    private static async Task<string> SoonDateAsync(HttpClient client, StrongBox<DateTimeOffset> date)
    {
        using (var first = await client.GetAsync("/strategies"))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        date.Value = DateTimeOffset.UtcNow.AddSeconds(3);
        return date.Value.ToString("O", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The same host, with the requests <paramref name="which"/> selects held before their
    /// transaction until <paramref name="date"/> has passed: the body's check sees the date ahead,
    /// the copy's attach time is after it. <paramref name="held"/> counts the requests held: the
    /// hook runs only once the body's check has passed, so a count of 1 proves the refusal came
    /// from the check after the holds, not from the body's.
    /// </summary>
    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> HeldPast(StrongBox<DateTimeOffset> date, Func<HttpContext, bool> which, StrongBox<int> held)
        => NegotiationDealHelper.WithEngineWriteHooks(_factory, which, beforeWrite: async () =>
        {
            Interlocked.Increment(ref held.Value);
            var wait = date.Value - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(500);
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait);
        });

    // A date given is checked again after the holds, against the copy's attach time: one that
    // passed while the request waited is refused as the body's check refuses it, nothing stored.
    [Fact]
    public async Task T62_26_ADateThatPassedWhileTheAttachWaited_400_NothingStored()
    {
        var (owner, listing, negotiation) = await TargetsAsync();
        var bare = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");

        foreach (var target in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            var date = new StrongBox<DateTimeOffset>();
            var held = new StrongBox<int>();
            await using var host = HeldPast(date, c => HttpMethods.IsPut(c.Request.Method), held);
            using var client = ListingTestHarness.ClientOf(host, owner);
            var text = await SoonDateAsync(client, date);
            using var response = await AssignAsync(client, target, bare, new { latestEndAt = text, noLimit = NoPrices });
            var body = await JsonOfAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal([StrategyRules.LatestEndAtNotAfterNow], body.GetProperty("errors").GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(1, held.Value);
        }

        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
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

    // ---- T62b: the start's strategyId, an assignment too ----------------------------------------

    /// <summary>A fresh seller's listing, with no copy on it.</summary>
    private async Task<Guid> ListingAsync() => await ListingTestHarness.CreateIdAsync((await PartyAsync("strategy-seller")).Client);

    /// <summary>A start naming <paramref name="strategyId"/> with exactly the members given (none added for the caller).</summary>
    private static Task<HttpResponseMessage> StartWithAsync(HttpClient buyer, Guid listing, Guid strategyId, object? parameters = null, bool? save = null)
        => NegotiationStartHelper.StartWithStrategyAsync(buyer, listing, strategyId, parameters, save);

    /// <summary>The faults a 400 of the start lists under <c>strategyParameters</c>, the only key.</summary>
    private static async Task<string[]> StartFaultsOfAsync(HttpResponseMessage response)
    {
        var body = await JsonOfAsync(response, HttpStatusCode.BadRequest);
        var errors = body.GetProperty("errors");
        Assert.Equal([NegotiationEndpoints.StrategyParametersField], errors.EnumerateObject().Select(p => p.Name).ToArray());
        return errors.GetProperty(NegotiationEndpoints.StrategyParametersField).EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    /// <summary>
    /// A start on a fresh listing naming <paramref name="strategyId"/>; 201 or the test fails. The
    /// start's answer, the buyer's copy as answered and the negotiation's start time as stored.
    /// </summary>
    private async Task<(JsonElement Answer, JsonElement Copy, DateTimeOffset StartedAt)> StartOkAsync(HttpClient buyer, Guid strategyId, object? parameters = null, bool? save = null)
    {
        using var response = await StartWithAsync(buyer, await ListingAsync(), strategyId, parameters, save);
        var answer = await JsonOfAsync(response, HttpStatusCode.Created);
        var negotiation = answer.GetProperty("id").GetGuid();
        var copy = (await ReadTargetAsync(buyer, OnNegotiation(negotiation))).GetProperty("attached");
        var startedAt = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.CreatedAt).SingleAsync());
        return (answer, copy, StrategyRules.ToStoredInstant(startedAt));
    }

    [Fact]
    public async Task T62_25_AtTheStart_TheValueGiven_WinsOverTheStrategysDefault_WhichWinsOverTheProfiles()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var profile = await SetProfileAsync(buyer.Client, new { endsAfterMinutes = 300, lowestValue = 10, highestValue = 1000, currency = "EUR" });
        var withDefaults = await CreateIdAsync(buyer.Client, """{"name":"TEST defaults","guardrails":{"endsAfterMinutes":600,"lowestValue":20,"currency":"USD"}}""");
        var without = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");

        var (_, copy, startedAt) = await StartOkAsync(buyer.Client, withDefaults, new { highestValue = 500 });
        Assert.Equal(P(startedAt.AddMinutes(600), null, 20m, 500m, "USD"), Parameters(copy));
        Assert.False(copy.GetProperty("guardrails").TryGetProperty("endsAfterMinutes", out _));

        (_, copy, startedAt) = await StartOkAsync(buyer.Client, without);
        Assert.Equal(P(startedAt.AddMinutes(300), null, 10m, 1000m, "EUR"), Parameters(copy));

        (_, copy, startedAt) = await StartOkAsync(buyer.Client, withDefaults, new { endsAfterMinutes = 60, lowestValue = 30, highestValue = 40, currency = "gbp" });
        Assert.Equal(P(startedAt.AddMinutes(60), null, 30m, 40m, "GBP"), Parameters(copy));

        // "No limit" given for the three: the currency is not asked.
        (_, copy, _) = await StartOkAsync(buyer.Client, without, new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } });
        Assert.Equal(P(null, null, null, null, "EUR"), Parameters(copy));

        // Without saveAsMyDefaults the profile is unchanged.
        Assert.Equal(profile.GetRawText(), (await ProfileAsync(buyer.Client)).GetRawText());
    }

    // None found: 400 under strategyParameters, one fault per missing parameter, before the
    // listing's claim (so also on a listing not taking negotiations); nothing stored, nothing
    // saved, no negotiation. "No limit" for both prices: the currency is not asked.
    [Fact]
    public async Task T62_25_AtTheStart_NoneFound_400_OneFaultPerMissingParameter_BeforeTheListingsOwnRefusal_NothingStored()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var listing = await ListingAsync();
        var paused = await ListingAsync();
        await ListingTestHarness.SetStatusAsync(_factory, paused, Dealoware.Domain.Artifacts.ListingStatus.Paused);

        foreach (var target in new[] { listing, paused })
        {
            foreach (var save in new bool?[] { null, true })
            {
                using (var none = await StartWithAsync(buyer.Client, target, bare, save: save))
                    Assert.Equal([StrategyParameters.EndTimeMissing, StrategyParameters.LowestValueMissing, StrategyParameters.HighestValueMissing], await StartFaultsOfAsync(none));
                using (var priced = await StartWithAsync(buyer.Client, target, bare, new { lowestValue = 5 }, save))
                    Assert.Equal([StrategyParameters.EndTimeMissing, StrategyParameters.HighestValueMissing, StrategyParameters.CurrencyMissing], await StartFaultsOfAsync(priced));
                using (var noPrices = await StartWithAsync(buyer.Client, target, bare, new { noLimit = NoPrices }, save))
                    Assert.Equal([StrategyParameters.EndTimeMissing], await StartFaultsOfAsync(noPrices));
            }
        }

        Assert.Empty(await CopyRowsAsync(_factory, buyer.Sub));
        Assert.Null(await ProfileRowAsync(buyer.Sub));
        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing) + await ListingTestHarness.NegotiationCountAsync(_factory, paused));

        // With the end time too, the paused listing answers for itself.
        using (var refused = await StartWithAsync(buyer.Client, paused, bare, new { endsAfterMinutes = 60, noLimit = NoPrices }))
            await AssertErrorAsync(refused, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
    }

    /// <summary>Faults of form at the start: under strategyParameters, before anything is read (the strategy here is unknown).</summary>
    [Theory]
    [InlineData("""{"endsAfterMinutes":60,"noLimit":["endTime"]}""", StrategyRules.NoLimitFault)]
    [InlineData("""{"endsAfterMinutes":60,"latestEndAt":"2031-01-31T10:00:00Z"}""", StrategyRules.EndTimeBothForms)]
    [InlineData("""{"endsAfterMinutes":0}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"endsAfterMinutes":525601}""", StrategyRules.EndsAfterMinutesOutOfRange)]
    [InlineData("""{"latestEndAt":"2001-01-01T00:00:00Z"}""", StrategyRules.LatestEndAtNotAfterNow)]
    [InlineData("""{"lowestValue":50,"highestValue":40,"currency":"USD"}""", StrategyRules.LowestAboveHighest)]
    public async Task T62_25_AtTheStart_AFaultOfForm_400_BeforeAnythingIsRead(string parameters, string fault)
    {
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingAsync();
        using var response = await ListingTestHarness.PostJsonAsync(buyer.Client, "/negotiations",
            $$"""{"artifactId":"{{listing}}","callerIntent":"buy","strategyId":"{{Guid.NewGuid()}}","strategyParameters":{{parameters}}}""");
        Assert.Equal([fault], await StartFaultsOfAsync(response));
        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T62_25_AtTheStart_T21sFaults_OnValuesTakenFromDefaults_400_NothingStored()
    {
        var buyer = await PartyAsync("strategy-buyer");
        await SetProfileAsync(buyer.Client, new { endsAfterMinutes = 60, lowestValue = 500, currency = "USD" });
        var capped = await CreateIdAsync(buyer.Client, """{"name":"TEST capped","guardrails":{"highestValue":100,"currency":"USD"}}""");
        var listing = await ListingAsync();

        using (var response = await StartWithAsync(buyer.Client, listing, capped, save: true))
            Assert.Equal([StrategyRules.LowestAboveHighest], await StartFaultsOfAsync(response));

        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Empty(await CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal(1u, (await ProfileRowAsync(buyer.Sub))!.Version);
    }

    // A start refused for a parameter is not stored for T16's replay: the same key, sent again
    // with the parameter, is 201.
    [Fact]
    public async Task T62_25_AtTheStart_RefusedForAParameter_SentAgainWithTheSameKeyAndTheParameter_201()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var listing = await ListingAsync();
        var key = "key-" + TestIds.Letters();

        async Task<HttpResponseMessage> KeyedAsync(object parameters)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { artifactId = listing, callerIntent = "buy", strategyId = bare, strategyParameters = parameters }),
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            request.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
            return await buyer.Client.SendAsync(request);
        }

        using (var refused = await KeyedAsync(new { noLimit = NoPrices }))
            Assert.Equal([StrategyParameters.EndTimeMissing], await StartFaultsOfAsync(refused));
        using (var started = await KeyedAsync(new { endsAfterMinutes = 60, noLimit = NoPrices }))
            await JsonOfAsync(started, HttpStatusCode.Created);
        Assert.Equal(1, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Single(await CopyRowsAsync(_factory, buyer.Sub));
    }

    // The end time on the buyer's copy: the negotiation's start time plus a duration; a date as it is.
    [Fact]
    public async Task T62_26_AtTheStart_ADurationIsTheStartsTimePlusIt_ADateIsKept()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");

        var (answer, _, startedAt) = await StartOkAsync(buyer.Client, bare, new { endsAfterMinutes = 1440, noLimit = NoPrices });
        var row = Assert.Single(await SideRowsAsync(_factory, buyer.Sub, answer.GetProperty("id").GetGuid()));
        Assert.Equal((startedAt.AddMinutes(1440), (int?)null, startedAt), (row.LatestEndAt, row.EndsAfterMinutes, row.AttachedAt));

        var (_, copy, _) = await StartOkAsync(buyer.Client, bare, new { latestEndAt = "2031-01-31T12:00:00+02:00", noLimit = NoPrices });
        Assert.Equal(DateTimeOffset.Parse(FarDate, CultureInfo.InvariantCulture), Parameters(copy).LatestEndAt);
    }

    // A date given is checked again once the negotiation's start time is known: one that passed
    // while the start waited is refused under strategyParameters; nothing stored, no negotiation.
    [Fact]
    public async Task T62_26_AtTheStart_ADateThatPassedWhileTheStartWaited_400_NothingStored()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var listing = await ListingAsync();
        var date = new StrongBox<DateTimeOffset>();
        var held = new StrongBox<int>();
        await using var host = HeldPast(date, c => HttpMethods.IsPost(c.Request.Method) && c.Request.Path == "/negotiations", held);
        using var client = ListingTestHarness.ClientOf(host, buyer);
        var text = await SoonDateAsync(client, date);

        using (var response = await StartWithAsync(client, listing, bare, new { latestEndAt = text, noLimit = NoPrices }))
            Assert.Equal([StrategyRules.LatestEndAtNotAfterNow], await StartFaultsOfAsync(response));
        Assert.Equal(1, held.Value);

        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Empty(await CopyRowsAsync(_factory, buyer.Sub));
    }

    [Fact]
    public async Task T62_27_AtTheStart_OnlyWithTheFlag_OnlyWhatHadNoDefault_AClashSavesNothing_The201SaysWhy()
    {
        var buyer = await PartyAsync("strategy-buyer");
        var original = await CreateIdAsync(buyer.Client, """{"name":"TEST some","guardrails":{"noLimit":["lowestValue"]}}""");
        var given = new { endsAfterMinutes = 90, lowestValue = 25, highestValue = 300, currency = "eur" };

        foreach (var save in new bool?[] { null, false })
        {
            var (plain, _, _) = await StartOkAsync(buyer.Client, original, given, save);
            Assert.Null(NotSavedOf(plain));
        }

        Assert.Null(await ProfileRowAsync(buyer.Sub));

        // With it: the end time, the highest value and the currency; not the lowest, which
        // overrode the strategy's "no limit" default. The 201 has no defaultsNotSaved.
        var (answer, copy, startedAt) = await StartOkAsync(buyer.Client, original, given, true);
        Assert.Null(NotSavedOf(answer));
        Assert.Equal(P(startedAt.AddMinutes(90), null, 25m, 300m, "EUR"), Parameters(copy));
        var row = (await ProfileRowAsync(buyer.Sub))!;
        Assert.Equal((90, (decimal?)null, (decimal?)300m, "EUR", 0, 1u), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version));

        // A price in another currency than the profile's: the start is made, nothing is saved,
        // the 201 says why.
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        (answer, copy, _) = await StartOkAsync(buyer.Client, bare, new { lowestValue = 1, highestValue = 2, currency = "GBP" }, true);
        Assert.Equal(StrategyParameters.DefaultsCurrencyDiffers, NotSavedOf(answer));
        Assert.Equal("GBP", Parameters(copy).Currency);
        row = (await ProfileRowAsync(buyer.Sub))!;
        Assert.Equal((90, (decimal?)null, (decimal?)300m, "EUR", 0, 1u), (row.EndsAfterMinutes, row.LowestValue, row.HighestValue, row.Currency, row.NoLimit, row.Version));

        // In the profile's currency: the lowest, which had no default, is saved.
        (answer, _, _) = await StartOkAsync(buyer.Client, bare, new { lowestValue = 1, highestValue = 2, currency = "EUR" }, true);
        Assert.Null(NotSavedOf(answer));
        Assert.Equal((decimal?)1m, (await ProfileRowAsync(buyer.Sub))!.LowestValue);

        // A refused start saves nothing.
        var other = await PartyAsync("strategy-buyer");
        var theirs = await CreateIdAsync(other.Client, """{"name":"TEST none"}""");
        using (var refused = await StartWithAsync(other.Client, await ListingAsync(), theirs, new { endsAfterMinutes = 60 }, true))
            Assert.Equal([StrategyParameters.LowestValueMissing, StrategyParameters.HighestValueMissing], await StartFaultsOfAsync(refused));
        Assert.Null(await ProfileRowAsync(other.Sub));
    }

    // T16 stores the start's answer with its defaultsNotSaved, and a repeat gets it again.
    [Fact]
    public async Task T62_27_AtTheStart_AKeyedStartWhoseSaveWasSkipped_ItsRepeatGetsTheSameAnswer()
    {
        var buyer = await PartyAsync("strategy-buyer");
        await SetProfileAsync(buyer.Client, new { lowestValue = 200, currency = "USD" });
        var lowestNoLimit = await CreateIdAsync(buyer.Client, """{"name":"TEST no lowest","guardrails":{"noLimit":["lowestValue"]}}""");
        var listing = await ListingAsync();
        var key = "key-" + TestIds.Letters();
        var body = JsonSerializer.Serialize(new { artifactId = listing, callerIntent = "buy", strategyId = lowestNoLimit, strategyParameters = new { highestValue = 50, noLimit = new[] { "endTime" } }, saveAsMyDefaults = true });

        var answers = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
            using var response = await buyer.Client.SendAsync(request);
            var answer = await JsonOfAsync(response, HttpStatusCode.Created);
            Assert.Equal(StrategyParameters.DefaultsLowestAboveHighest, NotSavedOf(answer));
            answers.Add(answer.GetRawText());
        }

        Assert.Equal(answers[0], answers[1]);
        Assert.Equal(1, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Equal(1u, (await ProfileRowAsync(buyer.Sub))!.Version);
    }

    // D8: the save is conditional on the profile as the start read it: one made after the read
    // (none read) or changed after it is not written; the start is made, the 201 says why.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T62_27_AtTheStart_TheProfileChangedAfterTheStartReadIt_NothingSaved_TheStartMade(bool madeAfterTheRead)
    {
        var buyer = await PartyAsync("strategy-buyer");
        await SetProfileAsync(buyer.Client, new { lowestValue = 10, currency = "USD" });
        ParticipantStrategyDefaults? read = null;
        if (!madeAfterTheRead)
        {
            read = await ProfileRowAsync(buyer.Sub);
            await SetProfileAsync(buyer.Client, new { lowestValue = 20, currency = "USD" });
        }

        var stored = (await ProfileRowAsync(buyer.Sub))!;
        var bare = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var listing = await ListingAsync();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStrategyDefaultsRepository>();
            services.AddScoped<IStrategyDefaultsRepository>(sp => new EarlierRead(
                new Dealoware.Infrastructure.Persistence.StrategyDefaultsRepository(sp.GetRequiredService<Dealoware.Infrastructure.Persistence.DealowareDbContext>()), read));
        }));
        using var client = ListingTestHarness.ClientOf(host, buyer);

        using var response = await StartWithAsync(client, listing, bare, new { endsAfterMinutes = 30, noLimit = NoPrices }, true);
        var answer = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal(StrategyParameters.DefaultsChanged, NotSavedOf(answer));
        Assert.Single(await SideRowsAsync(_factory, buyer.Sub, answer.GetProperty("id").GetGuid()));
        var row = (await ProfileRowAsync(buyer.Sub))!;
        Assert.Equal((stored.EndsAfterMinutes, stored.LowestValue, stored.Currency, stored.NoLimit, stored.Version, stored.UpdatedAt),
            (row.EndsAfterMinutes, row.LowestValue, row.Currency, row.NoLimit, row.Version, row.UpdatedAt));
    }

    /// <summary>The caller's profile as an earlier read saw it (<paramref name="read"/>); the writes go to the store.</summary>
    private sealed class EarlierRead(IStrategyDefaultsRepository inner, ParticipantStrategyDefaults? read) : IStrategyDefaultsRepository
    {
        public Task<ParticipantStrategyDefaults?> GetAsync(string sub, CancellationToken cancellationToken = default)
            => Task.FromResult(read);

        public Task<int> SaveAsync(string sub, ParameterDefaults values, ParameterColumns columns, uint readVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
            => inner.SaveAsync(sub, values, columns, readVersion, now, cancellationToken);

        public Task<int> ReplaceAsync(string sub, ParameterDefaults values, uint? expectedVersion, DateTimeOffset now, CancellationToken cancellationToken = default)
            => inner.ReplaceAsync(sub, values, expectedVersion, now, cancellationToken);

        public Task<bool> IsActiveAsync(string sub, CancellationToken cancellationToken = default)
            => inner.IsActiveAsync(sub, cancellationToken);
    }
}

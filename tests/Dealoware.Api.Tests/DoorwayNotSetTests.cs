using System.Net;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayNotSetHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_not_set";
}

/// <summary>
/// T63e (T63 task document 2.8, 2.9, 2.14, 3.3, 3.4; points T, U and V): prices first at the
/// doorway. While the copy that applies to a side has a parameter not set, its assistant's place
/// and counter are refused (403 <c>notSet</c>), its decline, withdraw and close act, and its
/// accept waits (<c>notSet</c>); every accept on a copy made from a platform default waits
/// (<c>platformDefault</c>); the person's <c>PATCH</c> fills the parameters in, keeps a not-set
/// one it leaves out, and cannot set <c>acceptNeedsOwner</c> false on a platform default copy.
/// Nothing makes a default copy before T63f, so each is written to the store over a copy the
/// party attached (T63-08, T63-09). On the Platform's test host; runs on SQLite, and in the
/// PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayNotSetTests : IClassFixture<DoorwayNotSetHost>
{
    private const int EndBit = StrategyParameters.EndTimeBit;
    private const int LowestBit = StrategyParameters.LowestValueBit;
    private const int HighestBit = StrategyParameters.HighestValueBit;
    private const int PricesBits = LowestBit | HighestBit;

    private readonly DoorwayNotSetHost _host;

    public DoorwayNotSetTests(DoorwayNotSetHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    /// <summary>The values a copy written to the store holds; a null is a value not set or "no limit".</summary>
    private sealed record Values(decimal? Lowest, decimal? Highest, string? Currency, DateTimeOffset? End, bool AcceptNeedsOwner);

    /// <summary>A week from the host's clock, as stored.</summary>
    private DateTimeOffset AWeekOn => StrategyRules.ToStoredInstant(_host.Clock.GetUtcNow().AddDays(7));

    /// <summary>Every value set: 10 to 1,000 USD, a week to go, accepts that ask no one.</summary>
    private Values AllSet => new(10m, 1000m, "USD", AWeekOn, AcceptNeedsOwner: false);

    /// <summary>
    /// The party's live copy on the negotiation rewritten in the store as a default copy of
    /// <paramref name="kind"/> with the bits <paramref name="notSet"/> and exactly
    /// <paramref name="values"/>; a platform default copy as the sale built-in's.
    /// </summary>
    private Task WriteDefaultCopyAsync(Guid negotiation, string sub, StrategyDefaultKind kind, int notSet, Values values)
        => ListingTestHarness.ReadAsync(_host, async db =>
        {
            var platform = kind == StrategyDefaultKind.Platform;
            var live = await db.AttachedStrategies.AsNoTracking()
                .SingleAsync(a => a.OwnerParticipantId == sub && a.TargetKind == StrategyTargetKind.Negotiation
                                  && a.TargetId == negotiation && a.DetachedAt == null);
            string? type = platform ? NegotiationTypes.Sale : null;
            var source = platform ? PlatformDefaultBuiltIns.SaleId : live.SourceStrategyId;
            var name = platform ? PlatformDefaultBuiltIns.SaleName : live.Name;
            var body = platform ? PlatformDefaultBuiltIns.SaleBody : live.StrategyBody;
            var (lowest, highest, currency, end, asks) = (values.Lowest, values.Highest, values.Currency, values.End, values.AcceptNeedsOwner);
            Assert.Equal(1, await db.AttachedStrategies
                .Where(a => a.Id == live.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.DefaultKind, kind)
                    .SetProperty(a => a.DefaultType, type)
                    .SetProperty(a => a.SourceStrategyId, source)
                    .SetProperty(a => a.Name, name)
                    .SetProperty(a => a.StrategyBody, body)
                    .SetProperty(a => a.NotSet, notSet)
                    .SetProperty(a => a.LowestValue, lowest)
                    .SetProperty(a => a.HighestValue, highest)
                    .SetProperty(a => a.Currency, currency)
                    .SetProperty(a => a.LatestEndAt, end)
                    .SetProperty(a => a.AcceptNeedsOwner, asks)));
            return 0;
        });

    /// <summary>The party's live copy on the negotiation, as stored.</summary>
    private Task<AttachedStrategy> LiveCopyAsync(Guid negotiation, string sub)
        => ListingTestHarness.ReadAsync(_host, db => db.AttachedStrategies.AsNoTracking()
            .SingleAsync(a => a.OwnerParticipantId == sub && a.TargetKind == StrategyTargetKind.Negotiation
                              && a.TargetId == negotiation && a.DetachedAt == null));

    /// <summary>A copy row as one text, with the columns of T63 (2.8, 2.11).</summary>
    private static string RowWithDefaultsOf(AttachedStrategy a) => $"{RowOf(a)}|{a.DefaultKind}|{a.DefaultType}|{a.NotSet}";

    /// <summary>The values that leave only <paramref name="bit"/>'s parameter not set (its value null).</summary>
    private Values AllSetBut(int bit) => bit switch
    {
        EndBit => AllSet with { End = null },
        LowestBit => AllSet with { Lowest = null },
        HighestBit => AllSet with { Highest = null },
        _ => throw new ArgumentOutOfRangeException(nameof(bit))
    };

    private Task<HttpResponseMessage> PlaceAsync(DoorwayParty party, Guid negotiation, decimal amount, string currency = "USD")
        => InvokeAsync(party.Assistant, "create_offer", Place(negotiation, amount, currency));

    /// <summary>The words of a waiting accept: as stored, and as its owner reads it.</summary>
    private async Task<string[]> ReasonsReadAsync(DoorwayParty owner, Guid waiting)
    {
        var stored = WaitingAccept.WordsOf((await RowAsync(_host, waiting)).Reasons).ToArray();
        var read = (await ReadWaitingAsync(owner.Client, waiting)).GetProperty("reasons")
            .EnumerateArray().Select(r => r.GetString()!).ToArray();
        Assert.Equal(stored, read);
        return read;
    }

    // ---- T63-08: prices first ------------------------------------------------------------------

    [Theory]
    [InlineData(EndBit)]
    [InlineData(LowestBit)]
    [InlineData(HighestBit)]
    public async Task T63_08_EachBitInTurn_RefusesThePlaceAndTheCounter_TheDeclineWithdrawAndCloseAct_TheAcceptWaits_AMoveByHandActs(int bit)
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var deal = await DealAsync(_host);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, bit, AllSetBut(bit));
        var owners = await OfferByHandAsync(deal.Owner, deal.Negotiation, 500m);

        // The place and the counter: 403 notSet with its text, nothing written.
        var before = await RowsAsync(_host, deal.Negotiation);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);
        await AssertRefusedAsync(InvokeAsync(deal.Buyer.Assistant, "counter_offer", Counter(owners, 400m)),
            DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);
        Assert.Equal(before, await RowsAsync(_host, deal.Negotiation));

        // A decline acts (point V).
        await MoveOkAsync(deal.Buyer.Assistant, "decline_offer", Offer(owners));
        Assert.Equal(OfferStatus.Declined, await OfferStatusAsync(_host, owners));

        // A place by hand is never refused for it; the assistant's withdraw of it acts.
        var buyers = await OfferByHandAsync(deal.Buyer, deal.Negotiation, 400m);
        await MoveOkAsync(deal.Buyer.Assistant, "withdraw_offer", Offer(buyers));
        Assert.Equal(OfferStatus.Withdrawn, await OfferStatusAsync(_host, buyers));

        // An accept waits for notSet alone: the setting off, the copy asks no one, no terms.
        var second = await OfferByHandAsync(deal.Owner, deal.Negotiation, 500m);
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, second);
        Assert.Equal(["notSet"], await ReasonsReadAsync(deal.Buyer, waiting));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, second));

        // A close acts.
        await MoveOkAsync(deal.Buyer.Assistant, "close_negotiation", Target(deal.Negotiation));
        Assert.Equal(NegotiationStatus.Closed, await NegotiationStatusAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T63_08_ThePersonsPatchOfThePricesAndCurrency_ClearsTheBits_ThenAnOfferInsideActs_AndOneOutsideIsRefused()
    {
        var deal = await DealAsync(_host);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, PricesBits,
            AllSet with { Lowest = null, Highest = null, Currency = null });
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        await EditCopyOkAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation),
            """{"guardrails":{"lowestValue":70,"highestValue":1000,"currency":"USD"}}""");
        var copy = await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.Equal(0, copy.NotSet);
        Assert.Equal((70m, 1000m, "USD"), (copy.LowestValue, copy.HighestValue, copy.Currency));

        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 2000m), DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m);
    }

    [Fact]
    public async Task T63_08_APatchLeavingANotSetParameterOut_KeepsItNotSet_ANoLimitNamingItSetsIt_TheBitsSavedWithTheEdit()
    {
        var deal = await DealAsync(_host);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, EndBit | PricesBits,
            new Values(null, null, null, null, AcceptNeedsOwner: true));
        var path = OnNegotiation(deal.Negotiation);

        // An edit with no guardrails changes no parameter: the bits as stored.
        await EditCopyOkAsync(deal.Buyer.Client, path, """{"name":"TEST renamed"}""");
        Assert.Equal(EndBit | PricesBits, (await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)).NotSet);

        // The highest given: its bit cleared; the end time and the lowest left out stay not set
        // (point T), not "no limit" as T21's default would make them.
        await EditCopyOkAsync(deal.Buyer.Client, path, """{"guardrails":{"highestValue":1000,"currency":"USD"}}""");
        var copy = await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.Equal(EndBit | LowestBit, copy.NotSet);
        Assert.Equal(1000m, copy.HighestValue);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        // The end time given as a duration: set. The lowest, left out again: still not set.
        await EditCopyOkAsync(deal.Buyer.Client, path, """{"guardrails":{"highestValue":1000,"currency":"USD","endsAfterMinutes":600}}""");
        copy = await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.Equal(LowestBit, copy.NotSet);
        Assert.NotNull(copy.LatestEndAt);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        // "No limit" named for the lowest: the person's choice, so set (point J); the end time,
        // now set, left out takes T21's default as on any copy.
        await EditCopyOkAsync(deal.Buyer.Client, path, """{"guardrails":{"highestValue":1000,"currency":"USD","noLimit":["lowestValue"]}}""");
        copy = await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.Equal(0, copy.NotSet);
        Assert.Null(copy.LowestValue);
        Assert.Null(copy.LatestEndAt);

        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 2000m), DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        await PlaceOkAsync(deal.Buyer, deal.Negotiation, 5m);
    }

    [Fact]
    public async Task T63_08_ABitWithAValueInTheStore_ReadsAsSet_TheValueJudged_ABitWithANullValue_AsNotSet()
    {
        var deal = await DealAsync(_host);

        // Every bit, every value present: set, so the guard judges the values.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, EndBit | PricesBits, AllSet);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 5m), DoorwayRefusals.GuardrailsReason, DoorwayRefusals.OutsideText);
        var placed = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m);
        await ListingTestHarness.OkAsync(deal.Buyer.Client.PostAsync($"/offers/{placed}/withdraw", null));

        // The same bits, the lowest's value missing: not set.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, EndBit | PricesBits, AllSet with { Lowest = null });
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        // No bit, the same missing value: "no limit", as T21's null.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, 0, AllSet with { Lowest = null });
        await PlaceOkAsync(deal.Buyer, deal.Negotiation, 5m);
    }

    [Fact]
    public async Task T63_08_TheOrder_EndTimeBeforeNotSet_NotSetBeforeUnit()
    {
        var deal = await DealAsync(_host);
        var end = StrategyRules.ToStoredInstant(_host.Clock.GetUtcNow().AddMinutes(5));
        var inEuros = new Values(null, null, "EUR", end, AcceptNeedsOwner: true);

        // Prices not set and another currency: notSet, before the unit.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, PricesBits, inEuros);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.NotSetReason, DoorwayRefusals.NotSetText);

        // The same copy with no bit: the unit.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, 0, inEuros);
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.UnitReason, DoorwayRefusals.UnitText);

        // The bits again, the end time passed: endTime, before notSet.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, PricesBits, inEuros);
        _host.Clock.Move(TimeSpan.FromMinutes(6));
        await AssertRefusedAsync(PlaceAsync(deal.Buyer, deal.Negotiation, 400m), DoorwayRefusals.EndTimeReason, DoorwayRefusals.EndTimeText);
    }

    // ---- T63-09: accepts on a platform default copy always wait --------------------------------

    [Fact]
    public async Task T63_09_OnAPlatformDefaultCopy_AnAcceptWaits_WithTheSettingOff_AndTheFlagForcedFalseInTheStore()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal: NeutralOriginal);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Platform, 0, AllSet with { AcceptNeedsOwner = false });

        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal(["platformDefault"], await ReasonsReadAsync(deal.Buyer, waiting));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, offer));
        Assert.Equal(NegotiationStatus.Open, await NegotiationStatusAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T63_09_ThePrices_NotSet_OnAPlatformDefaultCopy_TheWaitingAcceptsReasons_ListTheNewWords_InOrder()
    {
        await SetEveryAcceptWaitsAsync(_host, on: true);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal: NeutralOriginal);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Platform, PricesBits,
            new Values(null, null, null, AWeekOn, AcceptNeedsOwner: true));

        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal(["everyAcceptWaits", "strategyAsksOwner", "notSet", "platformDefault"], await ReasonsReadAsync(deal.Buyer, waiting));
        await SetEveryAcceptWaitsAsync(_host, on: false);
    }

    [Fact]
    public async Task T63_09_ThePersonsPatch_SettingTheFlagFalse_OnAPlatformDefaultCopy_IsRefused_NothingChanged_LeftOutItStaysTrue()
    {
        var deal = await DealAsync(_host);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Platform, PricesBits,
            new Values(null, null, null, AWeekOn, AcceptNeedsOwner: true));
        var path = OnNegotiation(deal.Negotiation);
        var before = RowWithDefaultsOf(await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub));

        // Alone: 400 under its own key, with the text of 2.9.
        using (var refused = await EditCopyAsync(deal.Buyer.Client, path,
                   """{"guardrails":{"lowestValue":70,"highestValue":1000,"currency":"USD","acceptNeedsOwner":false}}"""))
        {
            var errors = (await JsonOfAsync(refused, HttpStatusCode.BadRequest)).GetProperty("errors");
            Assert.Equal([StrategyCopyEndpoints.AcceptNeedsOwnerKey], errors.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal([StrategyCopyEndpoints.PlatformDefaultAcceptsWait],
                errors.GetProperty("acceptNeedsOwner").EnumerateArray().Select(e => e.GetString()).ToArray());
        }

        // With another fault of the body: both listed, each under its key.
        using (var refused = await EditCopyAsync(deal.Buyer.Client, path, """{"guardrails":{"maxRounds":0,"acceptNeedsOwner":false}}"""))
        {
            var errors = (await JsonOfAsync(refused, HttpStatusCode.BadRequest)).GetProperty("errors");
            Assert.Equal(["errors", StrategyCopyEndpoints.AcceptNeedsOwnerKey], errors.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.NotEmpty(errors.GetProperty("errors").EnumerateArray());
        }

        Assert.Equal(before, RowWithDefaultsOf(await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)));

        // Sent as true: accepted, the flag true.
        Assert.True((await EditCopyOkAsync(deal.Buyer.Client, path,
                """{"guardrails":{"lowestValue":70,"highestValue":1000,"currency":"USD","acceptNeedsOwner":true}}"""))
            .GetProperty("guardrails").GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.True((await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)).AcceptNeedsOwner);

        // Left out, from a false in the store (the previous release's case, 2.18): T21's default, true; the prices set.
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Platform, PricesBits,
            new Values(null, null, null, AWeekOn, AcceptNeedsOwner: false));
        Assert.False((await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)).AcceptNeedsOwner);
        var edited = await EditCopyOkAsync(deal.Buyer.Client, path, """{"guardrails":{"lowestValue":70,"highestValue":1000,"currency":"USD"}}""");
        Assert.True(edited.GetProperty("guardrails").GetProperty("acceptNeedsOwner").GetBoolean());
        var copy = await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.True(copy.AcceptNeedsOwner);
        Assert.Equal(0, copy.NotSet);
        Assert.Equal(StrategyDefaultKind.Platform, copy.DefaultKind);
    }

    [Fact]
    public async Task T63_09_OnAnOwnDefaultCopy_ThePersonsPatchMaySetTheFlagFalse_AndWithEveryParameterSet_TheAcceptTakesEffect()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal: NeutralOriginal);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Own, 0, AllSet with { AcceptNeedsOwner = true });

        // Only a platform default copy refuses it (2.9).
        await EditCopyOkAsync(deal.Buyer.Client, OnNegotiation(deal.Negotiation),
            """{"guardrails":{"lowestValue":10,"highestValue":1000,"currency":"USD","acceptNeedsOwner":false}}""");
        Assert.False((await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)).AcceptNeedsOwner);

        // As T22-18: the accept takes effect.
        using var accepted = await AcceptAsync(deal.Buyer, offer);
        await AcceptedAsync(accepted);
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, deal.Negotiation));
    }

    [Fact]
    public async Task T63_09_AfterThePersonAttachesAnOriginal_OverThePlatformDefaultCopy_AcceptsNoLongerWaitForIt()
    {
        await SetEveryAcceptWaitsAsync(_host, on: false);
        var (deal, offer) = await OfferToBuyerAsync(_host, buyersOriginal: NeutralOriginal);
        await WriteDefaultCopyAsync(deal.Negotiation, deal.Buyer.Sub, StrategyDefaultKind.Platform, 0, AllSet with { AcceptNeedsOwner = false });
        var waiting = await WaitsOkAsync(deal.Buyer.Assistant, offer);
        Assert.Equal(["platformDefault"], await ReasonsReadAsync(deal.Buyer, waiting));

        // The person attaches their own: a copy that is no default; the next offer's accept takes effect.
        await CopyAsync(deal.Buyer, deal.Negotiation, FreeOriginal);
        Assert.Equal(StrategyDefaultKind.None, (await LiveCopyAsync(deal.Negotiation, deal.Buyer.Sub)).DefaultKind);
        await ListingTestHarness.OkAsync(deal.Owner.Client.PostAsync($"/offers/{offer}/withdraw", null));
        var next = await OfferByHandAsync(deal.Owner, deal.Negotiation, 100m);
        using var accepted = await AcceptAsync(deal.Buyer, next);
        await AcceptedAsync(accepted);
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Negotiations;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17 (E7.1), the events written with their change (task document 2.1 and 2.2): each path
/// writes its events once, in its own transaction, in the order of its moves, with the actor
/// and the reason the document gives; a refused or rolled-back move writes none (T17-01); the
/// owner's pause and resume of a listing write none (T17-02); a keyed repeat writes no second
/// event (T17-03); a counter names the new offer and the one it replaces (T17-04). The
/// operator's paths are in <see cref="AdminEventTests"/>.
/// </summary>
[Collection("WebAppTests")]
public class EventWriteTests
{
    private const string Engine = EngineEvent.ActorEngine;

    private readonly IsolatedWebApplicationFactory _factory;

    public EventWriteTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> Paths => new()
    {
        "start", "place", "counter", "accept", "decline", "withdraw", "close",
        "material-edit", "removal", "complete", "reopen",
        "expiry-pass", "pause-limit-pass-close", "pause-limit-pass-expire", "expiry-on-read", "expiry-on-a-move",
        "hold-at-create", "hold-at-edit", "hold-at-resume", "release"
    };

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task T17_01_EachPath_WritesItsEvents_Once_InTheOrderOfItsMoves(string path)
    {
        switch (path)
        {
            case "start":
            {
                var owner = await RegisterAsync(_factory, "owner");
                var buyer = await RegisterAsync(_factory, "buyer");
                var listing = await CreateIdAsync(owner.Client, Body());
                var negotiation = await StartIdAsync(buyer.Client, listing);
                // T63f (T63 2.10): each side's platform default copy, its prices not set, asks its
                // owner after negotiation-started: the buyer's first, then the seller's.
                AssertEvents(
                    await EventsOfListingAsync(_factory, listing),
                    new Ev(EngineEvent.NegotiationStarted, negotiation, null, null, null, buyer.Sub),
                    new Ev(EngineEvent.ParametersNeeded, negotiation, null, null, EngineEvent.ReasonPlatformDefault, buyer.Sub),
                    new Ev(EngineEvent.ParametersNeeded, negotiation, null, null, EngineEvent.ReasonPlatformDefault, owner.Sub));
                break;
            }
            case "place":
            {
                var deal = await DealAsync(_factory);
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing),
                    new Ev(EngineEvent.NegotiationStarted, deal.Negotiation, null, null, null, deal.Buyer.Sub),
                    new Ev(EngineEvent.ParametersNeeded, deal.Negotiation, null, null, EngineEvent.ReasonPlatformDefault, deal.Buyer.Sub),
                    new Ev(EngineEvent.ParametersNeeded, deal.Negotiation, null, null, EngineEvent.ReasonPlatformDefault, deal.Owner.Sub),
                    new Ev(EngineEvent.OfferPlaced, deal.Negotiation, deal.Offer, null, null, deal.Owner.Sub, 500m, "USD"));
                break;
            }
            case "counter":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.OfferCountered, deal.Negotiation, counter, null, null, deal.Buyer.Sub, 450m, "USD", deal.Offer));
                break;
            }
            case "accept":
            {
                var deal = await DealAsync(_factory);
                var paused = await AnotherSideAsync(_factory, deal);
                var lapsed = await AnotherSideAsync(_factory, deal);
                await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var spare = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
                var mark = await MarkAsync(_factory);

                await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

                var buyer = deal.Buyer.Sub;
                AssertEvents(
                    WithoutDeal(await EventsOfListingAsync(_factory, deal.Listing, mark)),
                    new Ev(EngineEvent.ListingReserved, null, null, deal.Listing, null, buyer),
                    new Ev(EngineEvent.NegotiationPaused, paused.Negotiation, null, null, null, buyer),
                    new Ev(EngineEvent.NegotiationExpired, lapsed.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.OfferCancelled, lapsed.Negotiation, lapsed.Offer, null, EngineEvent.ReasonNegotiationEnded, Engine, 480m, "USD"),
                    new Ev(EngineEvent.OfferAccepted, deal.Negotiation, deal.Offer, null, null, buyer, 500m, "USD"),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, spare, null, EngineEvent.ReasonOtherOfferAccepted, Engine, 450m, "USD"));
                break;
            }
            case "decline":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                await OkAsync(DeclineAsync(deal.Buyer.Client, deal.Offer));
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.OfferDeclined, deal.Negotiation, deal.Offer, null, null, deal.Buyer.Sub, 500m, "USD"));
                break;
            }
            case "withdraw":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                await OkAsync(deal.Owner.Client.PostAsync($"/offers/{deal.Offer}/withdraw", null));
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.OfferWithdrawn, deal.Negotiation, deal.Offer, null, null, deal.Owner.Sub, 500m, "USD"));
                break;
            }
            case "close":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                await OkAsync(CloseAsync(deal.Owner.Client, deal.Negotiation));
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationClosed, deal.Negotiation, null, null, EngineEvent.ReasonParty, deal.Owner.Sub),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonNegotiationEnded, deal.Owner.Sub, 500m, "USD"));
                break;
            }
            case "material-edit":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                var version = (await ListingAsync(_factory, deal.Listing)).Version;
                await EditOkAsync(deal.Owner.Client, deal.Listing, Body(name: "Another item"), version);
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonListingChanged, deal.Owner.Sub, 500m, "USD"));
                break;
            }
            case "removal":
            {
                var deal = await DealAsync(_factory);
                var lapsed = await AnotherSideAsync(_factory, deal);
                await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                await RemoveOkAsync(deal.Owner.Client, deal.Listing);

                var owner = deal.Owner.Sub;
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, lapsed.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.NegotiationClosed, deal.Negotiation, null, null, EngineEvent.ReasonListingRemoved, owner),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonListingRemoved, owner, 500m, "USD"),
                    new Ev(EngineEvent.OfferCancelled, lapsed.Negotiation, lapsed.Offer, null, EngineEvent.ReasonListingRemoved, owner, 480m, "USD"),
                    new Ev(EngineEvent.ListingRemoved, null, null, deal.Listing, null, owner));
                break;
            }
            case "complete":
            {
                var deal = await DealAsync(_factory);
                var paused = await AnotherSideAsync(_factory, deal);
                var lapsed = await AnotherSideAsync(_factory, deal);
                await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
                await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                await OkAsync(CompleteAsync(deal.Owner.Client, deal.Listing));

                var owner = deal.Owner.Sub;
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, lapsed.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.NegotiationClosed, paused.Negotiation, null, null, EngineEvent.ReasonListingCompleted, owner),
                    new Ev(EngineEvent.OfferCancelled, paused.Negotiation, paused.Offer, null, EngineEvent.ReasonNegotiationEnded, owner, 480m, "USD"),
                    new Ev(EngineEvent.OfferCancelled, lapsed.Negotiation, lapsed.Offer, null, EngineEvent.ReasonNegotiationEnded, owner, 480m, "USD"),
                    new Ev(EngineEvent.ListingCompleted, null, null, deal.Listing, null, owner));
                break;
            }
            case "reopen":
            {
                var deal = await DealAsync(_factory);
                var resumed = await AnotherSideAsync(_factory, deal);
                var pausedLong = await AnotherSideAsync(_factory, deal);
                var lapsed = await AnotherSideAsync(_factory, deal);
                await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
                await SetPausedAtAsync(_factory, pausedLong.Negotiation, DateTimeOffset.UtcNow.AddDays(-30));
                await SetEndsAtAsync(_factory, lapsed.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                await OkAsync(ReopenAsync(deal.Owner.Client, deal.Listing));

                var owner = deal.Owner.Sub;
                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, lapsed.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.NegotiationClosed, pausedLong.Negotiation, null, null, EngineEvent.ReasonPauseLimit, Engine),
                    new Ev(EngineEvent.NegotiationResumed, resumed.Negotiation, null, null, null, owner),
                    new Ev(EngineEvent.OfferCancelled, pausedLong.Negotiation, pausedLong.Offer, null, EngineEvent.ReasonNegotiationEnded, owner, 480m, "USD"),
                    new Ev(EngineEvent.OfferCancelled, lapsed.Negotiation, lapsed.Offer, null, EngineEvent.ReasonNegotiationEnded, owner, 480m, "USD"),
                    new Ev(EngineEvent.ListingReopened, null, null, deal.Listing, null, owner));
                break;
            }
            case "expiry-pass":
            {
                var deal = await DealAsync(_factory);
                await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
                await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));

                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, deal.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonNegotiationEnded, Engine, 500m, "USD"));
                break;
            }
            case "pause-limit-pass-close":
            case "pause-limit-pass-expire":
            {
                var deal = await DealAsync(_factory);
                var paused = await AnotherSideAsync(_factory, deal);
                await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
                var expire = path == "pause-limit-pass-expire";
                if (expire)
                    await SetEndsAtAsync(_factory, paused.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                else
                    await SetPausedAtAsync(_factory, paused.Negotiation, DateTimeOffset.UtcNow.AddDays(-30));
                var mark = await MarkAsync(_factory);

                await ReadAsync(_factory, db => NegotiationPauseLimitPass.RunAsync(db, DateTimeOffset.UtcNow));

                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    expire
                        ? new Ev(EngineEvent.NegotiationExpired, paused.Negotiation, null, null, null, Engine)
                        : new Ev(EngineEvent.NegotiationClosed, paused.Negotiation, null, null, EngineEvent.ReasonPauseLimit, Engine),
                    new Ev(EngineEvent.OfferCancelled, paused.Negotiation, paused.Offer, null, EngineEvent.ReasonNegotiationEnded, Engine, 480m, "USD"));
                break;
            }
            case "expiry-on-read":
            {
                var deal = await DealAsync(_factory);
                await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                Assert.Equal("Expired", await StatusReadAsync(deal.Buyer.Client, deal.Negotiation));
                Assert.Equal("Expired", await StatusReadAsync(deal.Owner.Client, deal.Negotiation));

                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, deal.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonNegotiationEnded, Engine, 500m, "USD"));
                break;
            }
            case "expiry-on-a-move":
            {
                // A move that finds the end time passed is refused, but the expiry it applied stays,
                // with its events.
                var deal = await DealAsync(_factory);
                await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
                var mark = await MarkAsync(_factory);

                using (var accept = await AcceptAsync(deal.Buyer.Client, deal.Offer))
                    Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);

                AssertEvents(
                    await EventsOfListingAsync(_factory, deal.Listing, mark),
                    new Ev(EngineEvent.NegotiationExpired, deal.Negotiation, null, null, null, Engine),
                    new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonNegotiationEnded, Engine, 500m, "USD"));
                break;
            }
            // T61-15 (task document 2.6, 3.2): the hold is the engine's, with its source as the
            // reason; the release the operator's. T23 (task document 3.9): a listing that stays Paused
            // writes both, the first at the hold's opening and not again at the resume.
            case "hold-at-create":
            {
                var owner = await RegisterAsync(_factory, "owner");
                await FieldCheckTestSupport.SetChainAsync(_factory, FieldKinds.Subject, FieldCheckEndRules.Hold);
                try
                {
                    var listing = await CreateIdAsync(owner.Client, Body());
                    AssertEvents(await EventsOfListingAsync(_factory, listing), Held(listing));
                }
                finally
                {
                    await FieldCheckTestSupport.ResetAsync(_factory);
                }

                break;
            }
            case "hold-at-edit":
            {
                var deal = await DealAsync(_factory);
                var mark = await MarkAsync(_factory);
                await FieldCheckTestSupport.HoldByEditAsync(_factory, deal.Owner.Client, deal.Listing);
                // A second doubt on a listing already on hold tells nothing new.
                await FieldCheckTestSupport.HoldByEditAsync(_factory, deal.Owner.Client, deal.Listing);
                AssertEvents(await EventsOfListingAsync(_factory, deal.Listing, mark), Held(deal.Listing));
                break;
            }
            case "hold-at-resume":
            {
                var owner = await RegisterAsync(_factory, "owner");
                var listing = await CreateIdAsync(owner.Client, Body());
                await OkAsync(owner.Client.PostAsync($"/artifacts/{listing}/pause", null));
                await FieldCheckTestSupport.HoldByEditAsync(_factory, owner.Client, listing);
                AssertEvents(await EventsOfListingAsync(_factory, listing), Held(listing));
                await OkAsync(owner.Client.PostAsync($"/artifacts/{listing}/resume", null));
                AssertEvents(await EventsOfListingAsync(_factory, listing), Held(listing));
                break;
            }
            case "release":
            {
                var owner = await RegisterAsync(_factory, "owner");
                var listing = await CreateIdAsync(owner.Client, Body());
                await FieldCheckTestSupport.HoldByEditAsync(_factory, owner.Client, listing);
                var mark = await MarkAsync(_factory);
                await FieldCheckTestSupport.ReleaseOkAsync(_factory, listing);
                AssertEvents(
                    await EventsOfListingAsync(_factory, listing, mark),
                    new Ev(EngineEvent.ListingReleased, null, null, listing, null, EngineEvent.ActorOperator));

                // A Paused listing's hold ended: its status stays, and its owner, who was told of the
                // hold, is told of its end (T23, task document 3.9).
                await OkAsync(owner.Client.PostAsync($"/artifacts/{listing}/pause", null));
                await FieldCheckTestSupport.HoldByEditAsync(_factory, owner.Client, listing);
                mark = await MarkAsync(_factory);
                await FieldCheckTestSupport.ReleaseOkAsync(_factory, listing);
                AssertEvents(
                    await EventsOfListingAsync(_factory, listing, mark),
                    new Ev(EngineEvent.ListingReleased, null, null, listing, null, EngineEvent.ActorOperator));
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(path));
        }
    }

    private static Ev Held(Guid listing) => new(EngineEvent.ListingHeld, null, null, listing, ListingHold.SourceFieldCheck, Engine);

    [Fact]
    public async Task T17_01_ARefusedOrRolledBackMove_WritesNoEvent()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var mark = await MarkAsync(_factory);

        // An accept on a reserved single item: its transaction rolls back.
        using (var accept = await AcceptAsync(other.Buyer.Client, other.Offer))
            Assert.Equal(HttpStatusCode.Conflict, accept.StatusCode);
        // A decline of an offer no longer Open, and a close of an Agreed negotiation.
        using (var decline = await DeclineAsync(deal.Buyer.Client, deal.Offer))
            Assert.Equal(HttpStatusCode.Conflict, decline.StatusCode);
        using (var close = await CloseAsync(deal.Buyer.Client, deal.Negotiation))
            Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        // A material edit of a Reserved listing is refused.
        var version = (await ListingAsync(_factory, deal.Listing)).Version;
        using (var edit = await EditAsync(deal.Owner.Client, deal.Listing, Body(name: "Another item"), Tag(version)))
            Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);

        Assert.Empty(await EventsOfListingAsync(_factory, deal.Listing, mark));
    }

    [Fact]
    public async Task T17_02_TheOwnersPauseAndResumeOfAListing_AndAPlainEdit_WriteNoEvent()
    {
        var deal = await DealAsync(_factory);
        var mark = await MarkAsync(_factory);

        await PauseOkAsync(deal.Owner.Client, deal.Listing);
        await ResumeOkAsync(deal.Owner.Client, deal.Listing);
        var version = (await ListingAsync(_factory, deal.Listing)).Version;
        await EditOkAsync(deal.Owner.Client, deal.Listing, Body(extra: "\"locations\": [\"Elsewhere\"]"), version);

        Assert.Equal(OfferStatus.Open, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Empty(await EventsOfListingAsync(_factory, deal.Listing, mark));
    }

    [Fact]
    public async Task T17_03_AKeyedRepeat_WritesNoSecondEvent()
    {
        var deal = await DealAsync(_factory);
        var key = "key-" + TestIds.Letters();
        var mark = await MarkAsync(_factory);
        var body = JsonSerializer.Serialize(new { amount = 450m, currency = "USD", terms = TermsAsSent });

        var first = await SendKeyedAsync(deal.Buyer.Client, $"/negotiations/{deal.Negotiation}/offers", body, key);
        var again = await SendKeyedAsync(deal.Buyer.Client, $"/negotiations/{deal.Negotiation}/offers", body, key);
        Assert.Equal(HttpStatusCode.Created, first);
        Assert.Equal(HttpStatusCode.Created, again);

        var accept = "key-" + TestIds.Letters();
        Assert.Equal(HttpStatusCode.OK, await SendKeyedAsync(deal.Buyer.Client, $"/offers/{deal.Offer}/accept", null, accept));
        Assert.Equal(HttpStatusCode.OK, await SendKeyedAsync(deal.Buyer.Client, $"/offers/{deal.Offer}/accept", null, accept));

        var events = await EventsOfListingAsync(_factory, deal.Listing, mark);
        Assert.Single(events, e => e.Type == EngineEvent.OfferPlaced);
        Assert.Single(events, e => e.Type == EngineEvent.OfferAccepted);
        Assert.Single(events, e => e.Type == EngineEvent.ListingReserved);
    }

    [Fact]
    public async Task T17_04_Counter_NamesTheNewOffer_AndTheOneItReplaces()
    {
        var deal = await DealAsync(_factory);
        var counter = await CreatedIdAsync(CounterAsync(deal.Buyer.Client, deal.Offer, 450m));

        var countered = Assert.Single(
            await EventsOfListingAsync(_factory, deal.Listing),
            e => e.Type == EngineEvent.OfferCountered);
        Assert.Equal(counter, countered.OfferId);
        Assert.Equal(deal.Offer, countered.ReplacesOfferId);
        Assert.NotEqual(countered.OfferId, countered.ReplacesOfferId);
    }

    [Fact]
    public async Task T17_06_TheWarning_OncePerEndTime_OnlyWithin24Hours()
    {
        var deal = await DealAsync(_factory);
        var far = await AnotherSideAsync(_factory, deal);
        var ends = DateTimeOffset.UtcNow.AddHours(2);
        await SetEndsAtAsync(_factory, deal.Negotiation, ends);
        await SetEndsAtAsync(_factory, far.Negotiation, DateTimeOffset.UtcNow.AddHours(30));
        var mark = await MarkAsync(_factory);

        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));

        var warning = Assert.Single(await EventsOfListingAsync(_factory, deal.Listing, mark));
        Assert.Equal(EngineEvent.NegotiationExpiring, warning.Type);
        Assert.Equal(deal.Negotiation, warning.NegotiationId);
        Assert.Equal(EngineEvent.ActorEngine, warning.ActorKind);
        Assert.Equal((await NegotiationAsync(_factory, deal.Negotiation)).EndsAt, warning.EndsAt);

        // A new end time is warned again, once.
        await SetEndsAtAsync(_factory, deal.Negotiation, ends.AddHours(1));
        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        Assert.Equal(2, (await EventsOfListingAsync(_factory, deal.Listing, mark)).Count(e => e.Type == EngineEvent.NegotiationExpiring));

        // A closed negotiation is not warned.
        var closed = await AnotherSideAsync(_factory, deal);
        await OkAsync(CloseAsync(closed.Buyer.Client, closed.Negotiation));
        await SetEndsAtAsync(_factory, closed.Negotiation, DateTimeOffset.UtcNow.AddHours(3));
        await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        Assert.DoesNotContain(
            await EventsOfNegotiationAsync(_factory, closed.Negotiation),
            e => e.Type == EngineEvent.NegotiationExpiring);
    }

    [Fact]
    public async Task ExpiryOnRead_TwoOverlappingReaders_WriteTheEventsOnce()
    {
        var deal = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));

        using var first = _factory.Services.CreateScope();
        using var second = _factory.Services.CreateScope();
        var (dbA, a) = await LoadAsync(first, deal);
        var (dbB, b) = await LoadAsync(second, deal);

        Assert.True(await ExpiryOnRead.ApplyAsync(a, dbA, CancellationToken.None));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ExpiryOnRead.ApplyAsync(b, dbB, CancellationToken.None));

        var events = await EventsOfNegotiationAsync(_factory, deal.Negotiation);
        Assert.Single(events, e => e.Type == EngineEvent.NegotiationExpired);
        Assert.Single(events, e => e.Type == EngineEvent.OfferCancelled);
    }

    // ---- support --------------------------------------------------------------------------------

    /// <summary>The accept's events without the signed deal (task document 2.8), which T17-26 covers.</summary>
    private static List<EngineEvent> WithoutDeal(IEnumerable<EngineEvent> events)
        => events.Where(e => e.Type != EngineEvent.Deal).ToList();

    private static async Task<(DealowareDbContext Db, Negotiation Negotiation)> LoadAsync(IServiceScope scope, Deal deal)
    {
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var negotiation = await scope.ServiceProvider.GetRequiredService<INegotiationRepository>()
            .GetByIdForPartyAsync(deal.Negotiation, deal.Buyer.Sub);
        Assert.NotNull(negotiation);
        return (db, negotiation!);
    }

    private static async Task<HttpStatusCode> SendKeyedAsync(HttpClient client, string path, string? json, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }
}

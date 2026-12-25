using System.Net;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63f's host for <c>parameters-needed</c>: the Platform's test host with the Platform's event
/// address set and an outbound sender that keeps each call and answers it delivered (as T22f's
/// host for the waiting accepts), so a delivery pass shows who each event goes to; a PostgreSQL
/// database of its own, since the fill runs over every open negotiation of the store.
/// </summary>
public sealed class DefaultStrategyEventHost : PlatformTestHost
{
    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_default_strategy_events";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.ConfigureTestServices(services => services.AddSingleton<IOutboundSender>(Sent));
    }
}

/// <summary>
/// T63f (E7.1, D6; T63 task document 2.10, 4.3): the event that asks a person for what a default
/// copy left not set. <c>parameters-needed</c> is recorded once for each default copy made with a
/// parameter not set, at the start (each side, after <c>negotiation-started</c>), at a detach and
/// by the fill, and never for a copy with everything set; its reason is the copy's source
/// (<c>platform-default</c> or <c>own-default</c>); its dedupe key names the copy; it is delivered
/// to the side's owner and to the Platform for that owner only, by "you", naming the negotiation
/// and no value; to no one when its actor is not a party; a second run of the fill adds none.
/// T63-10 (with <see cref="EventEndToEndTests"/>, <see cref="EventPrivacyTests"/> and
/// <see cref="PlatformContractTests"/>, whose scenarios record it). On both databases (the
/// PostgreSQL CI job runs this class by name).
/// </summary>
[Collection("WebAppTests")]
public class DefaultStrategyEventTests : IClassFixture<DefaultStrategyEventHost>
{
    private static readonly string[] MessageMembers =
        ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "negotiationId", "reason"];

    private readonly DefaultStrategyEventHost _host;

    public DefaultStrategyEventTests(DefaultStrategyEventHost host)
    {
        _host = host;
    }

    private Task<ListingParty> PartyAsync() => PlatformTestSupport.PlatformPartyAsync(_host);

    /// <summary>A plain start: the buyer names no strategy, on a listing whose owner has no copy.</summary>
    private async Task<(ListingParty Seller, ListingParty Buyer, Guid Listing, Guid Negotiation)> StartAsync(ListingParty? seller = null, ListingParty? buyer = null)
    {
        seller ??= await PartyAsync();
        buyer ??= await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        return (seller, buyer, listing, await NegotiationStartHelper.StartIdAsync(buyer.Client, listing));
    }

    private Task<List<EngineEvent>> EventsAsync(Guid negotiation) => EventTestSupport.EventsOfNegotiationAsync(_host, negotiation);

    private async Task<List<EngineEvent>> NeededAsync(Guid negotiation)
        => (await EventsAsync(negotiation)).Where(e => e.Type == EngineEvent.ParametersNeeded).ToList();

    /// <summary>Makes <paramref name="original"/> the party's own default.</summary>
    private static async Task MarkAsync(ListingParty party, string original)
    {
        var id = await CreateIdAsync(party.Client, original);
        using var marked = await SendAsync(party.Client, HttpMethod.Put, $"/strategies/{id}/default");
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
    }

    private async Task<AttachedStrategy> LiveCopyAsync(string sub, Guid negotiation)
        => Assert.Single(await SideRowsAsync(_host, sub, negotiation), r => r.DetachedAt is null);

    /// <summary>The event as T63 2.10 records it for <paramref name="copy"/>: its side's owner, its source, its key, its time; nothing else.</summary>
    private static void AssertFor(EngineEvent e, AttachedStrategy copy, string reason)
    {
        Assert.Equal(EngineEvent.ParametersNeeded, e.Type);
        Assert.Equal((EngineEvent.ActorParticipant, copy.OwnerParticipantId), (e.ActorKind, e.ActorSub));
        Assert.Equal(copy.TargetId, e.NegotiationId);
        Assert.Equal(reason, e.Reason);
        Assert.Equal(EngineEvent.ParametersNeededKey(copy.Id), e.DedupeKey);
        Assert.Equal($"parameters-needed:{copy.Id:N}", e.DedupeKey);
        Assert.Equal(copy.AttachedAt, e.CreatedAt);
        Assert.Equal($"n:{copy.TargetId:D}", e.OrderGroup);
        Assert.Equal((Guid?)null, e.OfferId);
        Assert.Equal((Guid?)null, e.ReplacesOfferId);
        Assert.Equal((Guid?)null, e.ArtifactId);
        Assert.Equal((decimal?)null, e.Amount);
        Assert.Equal((string?)null, e.Currency);
        Assert.Equal((DateTimeOffset?)null, e.EndsAt);
    }

    // ---- The type --------------------------------------------------------------------------

    [Fact]
    public void T63_10_TheType_IsListed_ToItsActorOnly_ByBothReasons_KeyedByItsCopy()
    {
        Assert.Contains(EngineEvent.ParametersNeeded, EngineEvent.Types);
        Assert.Equal("parameters-needed", EngineEvent.ParametersNeeded);
        var negotiation = Guid.NewGuid();
        foreach (var reason in new[] { EngineEvent.ReasonPlatformDefault, EngineEvent.ReasonOwnDefault })
        {
            var e = EngineEvent.Record(EngineEvent.ParametersNeeded, DateTimeOffset.UtcNow, "sub-a", negotiationId: negotiation, reason: reason);
            Assert.True(e.IsToItsActorOnly);
            Assert.False(e.IsListingEvent);
        }

        var copy = Guid.NewGuid();
        Assert.Equal("parameters-needed:" + copy.ToString("N"), EngineEvent.ParametersNeededKey(copy));
        Assert.Equal(("platform-default", "own-default"), (EngineEvent.ReasonPlatformDefault, EngineEvent.ReasonOwnDefault));
    }

    // ---- The start -------------------------------------------------------------------------

    [Fact]
    public async Task T63_10_TheStart_OneForEachSidesPlatformDefaultCopy_AfterNegotiationStarted_KeyedByItsCopy_NoValue()
    {
        var (seller, buyer, _, negotiation) = await StartAsync();

        var events = await EventsAsync(negotiation);
        Assert.Equal(
            [EngineEvent.NegotiationStarted, EngineEvent.ParametersNeeded, EngineEvent.ParametersNeeded],
            events.Select(e => e.Type).ToArray());
        Assert.True(events[0].Sequence < events[1].Sequence && events[1].Sequence < events[2].Sequence);

        // The buyer's side first, then the seller's: the order the start gives the copies.
        AssertFor(events[1], await LiveCopyAsync(buyer.Sub, negotiation), EngineEvent.ReasonPlatformDefault);
        AssertFor(events[2], await LiveCopyAsync(seller.Sub, negotiation), EngineEvent.ReasonPlatformDefault);
    }

    [Fact]
    public async Task T63_10_NoneForACopyWithEverythingSet_OwnDefaultWhenAnOwnDefaultLeavesOneNotSet_NoneForANamedStrategyOrAListingCopy()
    {
        // The seller's own default sets every parameter (each "no limit"); the buyer's gives a
        // lowest price and its currency, an end time of "no limit" and no highest price, and the
        // buyer has no profile defaults: the highest stays not set.
        var seller = await PartyAsync();
        var buyer = await PartyAsync();
        await MarkAsync(seller, """{"name":"TEST seller's own","guardrails":{"noLimit":["lowestValue","highestValue","endTime"]}}""");
        await MarkAsync(buyer, """{"name":"TEST buyer's own","guardrails":{"lowestValue":10,"currency":"USD","noLimit":["endTime"]}}""");

        var (_, _, _, negotiation) = await StartAsync(seller, buyer);

        var sellers = await LiveCopyAsync(seller.Sub, negotiation);
        Assert.Equal((StrategyDefaultKind.Own, 0), (sellers.DefaultKind, sellers.NotSet));
        var buyers = await LiveCopyAsync(buyer.Sub, negotiation);
        Assert.Equal((StrategyDefaultKind.Own, StrategyParameters.HighestValueBit), (buyers.DefaultKind, buyers.NotSet));
        var needed = Assert.Single(await NeededAsync(negotiation));
        AssertFor(needed, buyers, EngineEvent.ReasonOwnDefault);

        // A start where the buyer names an original and the seller's listing has a copy: no
        // default copy, so none.
        var other = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST on the listing"}"""));
        var named = (await NegotiationStartHelper.StartWithStrategyOkAsync(other.Client, listing, await CreateIdAsync(other.Client, """{"name":"TEST named"}"""))).GetProperty("id").GetGuid();
        Assert.Equal([EngineEvent.NegotiationStarted], (await EventsAsync(named)).Select(e => e.Type).ToArray());
        Assert.Equal(StrategyDefaultKind.None, (await LiveCopyAsync(other.Sub, named)).DefaultKind);
        Assert.Equal(StrategyDefaultKind.None, (await LiveCopyAsync(seller.Sub, named)).DefaultKind);
    }

    // ---- The detach ------------------------------------------------------------------------

    [Fact]
    public async Task T63_10_TheDetach_OneForTheDefaultCopyItMakes_NoneWhereItMakesNone()
    {
        var (seller, buyer, _, negotiation) = await StartAsync();
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST attached"}"""));
        var before = await NeededAsync(negotiation);
        Assert.Equal(2, before.Count);

        using (var detach = await DetachAsync(buyer.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        var given = await LiveCopyAsync(buyer.Sub, negotiation);
        Assert.Equal((2u, StrategyDefaultKind.Platform), (given.Version, given.DefaultKind));
        var after = await NeededAsync(negotiation);
        Assert.Equal(3, after.Count);
        Assert.Equal(before.Select(e => e.Id), after.Take(2).Select(e => e.Id));
        AssertFor(after[2], given, EngineEvent.ReasonPlatformDefault);
        Assert.Equal(EngineEvent.ParametersNeeded, (await EventsAsync(negotiation)).Last().Type);

        // A detach on a closed negotiation makes no copy, so records none.
        var (_, closer, _, closed) = await StartAsync(seller);
        await AttachOkAsync(closer.Client, OnNegotiation(closed), await CreateIdAsync(closer.Client, """{"name":"TEST attached"}"""));
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, closed, NegotiationStatus.Closed);
        var count = (await EventsAsync(closed)).Count;
        using (var detach = await DetachAsync(closer.Client, OnNegotiation(closed)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(count, (await EventsAsync(closed)).Count);
    }

    // ---- The fill --------------------------------------------------------------------------

    private async Task<T> WithDbAsync<T>(Func<DealowareDbContext, Task<T>> run)
    {
        using var scope = _host.Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    /// <summary>
    /// The negotiation as the previous release left it: no default copy, so no
    /// <c>parameters-needed</c>, and, with <paramref name="given"/> false, the new marker false.
    /// </summary>
    private async Task PreviousReleaseAsync(Guid negotiation, bool given = false)
    {
        await WithoutDefaultCopiesAsync(_host, negotiation);
        await ReadAsync(_host, async db =>
        {
            await db.EngineEvents.Where(e => e.NegotiationId == negotiation && e.Type == EngineEvent.ParametersNeeded).ExecuteDeleteAsync();
            return await db.Negotiations.Where(n => n.Id == negotiation)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.StrategyDefaultsGiven, given));
        });
        Assert.Empty(await NeededAsync(negotiation));
    }

    [Fact]
    public async Task T63_10_TheFill_OneForEachCopyItMakes_TheEnginesRunAndTheFullPass_ASecondRunNone()
    {
        // The engine's run: an unmarked negotiation, both sides with no copy.
        var (seller, buyer, _, unmarked) = await StartAsync();
        await PreviousReleaseAsync(unmarked);

        var run = await WithDbAsync(db => DefaultStrategyFill.RunAsync(db, full: false));
        Assert.True(run.Copies >= 2);

        var needed = await NeededAsync(unmarked);
        Assert.Equal(2, needed.Count);
        AssertFor(Assert.Single(needed, e => e.ActorSub == buyer.Sub), await LiveCopyAsync(buyer.Sub, unmarked), EngineEvent.ReasonPlatformDefault);
        AssertFor(Assert.Single(needed, e => e.ActorSub == seller.Sub), await LiveCopyAsync(seller.Sub, unmarked), EngineEvent.ReasonPlatformDefault);

        // The full pass: a marked negotiation whose buyer's side the previous release's detach
        // left with no copy; the seller's copy, and its event, untouched.
        var (_, other, _, marked) = await StartAsync(seller);
        var sellersEvent = Assert.Single(await NeededAsync(marked), e => e.ActorSub == seller.Sub);
        await ReadAsync(_host, async db =>
        {
            await db.AttachedStrategies.Where(a => a.TargetId == marked && a.OwnerParticipantId == other.Sub).ExecuteDeleteAsync();
            return await db.EngineEvents.Where(e => e.NegotiationId == marked && e.ActorSub == other.Sub && e.Type == EngineEvent.ParametersNeeded).ExecuteDeleteAsync();
        });

        await WithDbAsync(db => DefaultStrategyFill.RunAsync(db, full: true));

        var markedNeeded = await NeededAsync(marked);
        Assert.Equal(2, markedNeeded.Count);
        Assert.Equal(sellersEvent.Id, Assert.Single(markedNeeded, e => e.ActorSub == seller.Sub).Id);
        AssertFor(Assert.Single(markedNeeded, e => e.ActorSub == other.Sub), await LiveCopyAsync(other.Sub, marked), EngineEvent.ReasonPlatformDefault);

        // Run again, both ways: no copy made, so none recorded.
        var count = await ReadAsync(_host, db => db.EngineEvents.CountAsync(e => e.Type == EngineEvent.ParametersNeeded));
        await WithDbAsync(db => DefaultStrategyFill.RunAsync(db, full: false));
        await WithDbAsync(db => DefaultStrategyFill.RunAsync(db, full: true));
        Assert.Equal(count, await ReadAsync(_host, db => db.EngineEvents.CountAsync(e => e.Type == EngineEvent.ParametersNeeded)));
    }

    // ---- Once per copy ---------------------------------------------------------------------

    [Fact]
    public async Task T63_10_TheStager_ReadsTheCopysKeyFirst_NoneForACopyAlreadyAsked_NoneForACopyWithEverythingSet()
    {
        var (_, buyer, _, negotiation) = await StartAsync();
        var copy = await LiveCopyAsync(buyer.Sub, negotiation);

        // Its event recorded at the start: staged again, nothing is added.
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await new DefaultStrategyCopies(db).StageParametersNeededAsync([copy]);
            Assert.Empty(db.ChangeTracker.Entries<EngineEvent>());
        }

        // With the event gone, it is staged once, as at the copy's making.
        await ReadAsync(_host, db => db.EngineEvents.Where(e => e.DedupeKey == EngineEvent.ParametersNeededKey(copy.Id)).ExecuteDeleteAsync());
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await new DefaultStrategyCopies(db).StageParametersNeededAsync([copy]);
            AssertFor(Assert.Single(db.ChangeTracker.Entries<EngineEvent>()).Entity, copy, EngineEvent.ReasonPlatformDefault);
        }

        // A copy with nothing not set, or one that is not a default copy: none.
        var named = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST attached"}"""));
        var plain = await LiveCopyAsync(buyer.Sub, negotiation);
        Assert.Equal(named.GetProperty("copyId").GetGuid(), plain.Id);
        using (var scope = _host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await new DefaultStrategyCopies(db).StageParametersNeededAsync([plain]);
            Assert.Empty(db.ChangeTracker.Entries<EngineEvent>());
        }
    }

    // ---- The delivery ----------------------------------------------------------------------

    [Fact]
    public async Task T63_10_DeliveredToTheSidesOwnerAndThePlatformForIt_Only_ByYou_TheNegotiationAndTheReason_NoValue()
    {
        // So that the delivery pass sees this test's events from the Platform's start.
        await DeliveryTestSupport.QuietAsync(_host);
        var (seller, buyer, _, negotiation) = await StartAsync();
        var needed = await NeededAsync(negotiation);
        Assert.Equal(2, needed.Count);

        foreach (var e in needed)
        {
            var (owner, other) = e.ActorSub == buyer.Sub ? (buyer, seller) : (seller, buyer);
            await WaitingAcceptSupport.AssertToTheOwnerAloneAsync(_host, e.Id, owner.Sub, other.Sub);
            var delivery = Assert.Single(await DeliveryTestSupport.DeliveriesOfEventAsync(_host, e.Id));
            Assert.Equal(EventDelivery.PlatformDestination, delivery.Destination);
            var body = JsonDocument.Parse(delivery.Body).RootElement;
            Assert.Equal(MessageMembers, body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(EngineEvent.ParametersNeeded, body.GetProperty("type").GetString());
            Assert.Equal(EventMessages.ByYou, body.GetProperty("by").GetString());
            Assert.Equal(owner.Sub, body.GetProperty("recipient").GetString());
            Assert.Equal(negotiation, body.GetProperty("negotiationId").GetGuid());
            Assert.Equal(EngineEvent.ReasonPlatformDefault, body.GetProperty("reason").GetString());
            foreach (var never in new[] { "lowestValue", "highestValue", "currency", "notSet", "endTime", "sale" })
                Assert.DoesNotContain(never, delivery.Body, StringComparison.Ordinal);
        }

        // The Platform was sent each, once, for its own recipient.
        foreach (var e in needed)
            Assert.Single(_host.Sent.Calls, c => c.Body.Contains(e.Id.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task T63_10_ToNoOne_WhenItsActorIsNotAParty()
    {
        await DeliveryTestSupport.QuietAsync(_host);
        var (_, _, _, negotiation) = await StartAsync();
        var stranger = await PartyAsync();
        var e = EngineEvent.Record(
            EngineEvent.ParametersNeeded, DateTimeOffset.UtcNow, stranger.Sub, negotiationId: negotiation,
            reason: EngineEvent.ReasonPlatformDefault, dedupeKey: EngineEvent.ParametersNeededKey(Guid.NewGuid()));
        await ReadAsync(_host, db =>
        {
            db.EngineEvents.Add(e);
            return db.SaveChangesAsync();
        });

        await DeliveryTestSupport.PassAsync(_host, _host.Clock.GetUtcNow());
        await ReadAsync(_host, DeliveryTestSupport.FreeLeaseAsync);

        Assert.Empty(await DeliveryTestSupport.DeliveriesOfEventAsync(_host, e.Id));
        Assert.NotNull((await ReadAsync(_host, db => db.EngineEvents.AsNoTracking().SingleAsync(x => x.Id == e.Id))).ExpandedAt);
        Assert.DoesNotContain(_host.Sent.Calls, c => c.Body.Contains(e.Id.ToString(), StringComparison.Ordinal));
    }
}

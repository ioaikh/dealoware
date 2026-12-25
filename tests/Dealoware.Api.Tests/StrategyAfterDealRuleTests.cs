using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21d (E3.6, E5.1, PRD decision 61, questions 1 (a) and 2 (a), task document 2.6): the
/// strategy's stricter after-deal rule. At an accept on a repeatable listing, the listing is
/// reserved as a single item (reason <c>AfterDealRule</c>, the other live negotiations paused with
/// their events) exactly when the copy that applies to the listing owner's side of the agreed
/// negotiation says <c>stricterAfterDeal</c>: the owner's copy on the negotiation, or else on the
/// listing. The copy decides, never its original; the buyer's copy never does; a single listing
/// never asks; whoever accepts, by key, full bot or pass. On both databases (the PostgreSQL CI
/// job runs this class by name). T21-19 and T21-20.
/// <para>
/// T62 (task document 2.3, 2.6, T62-10, T62-24): the owner's listing copy applies only on a
/// negotiation whose start did not run T62's copy step. T21's tests that attach a listing copy
/// after the start make the agreed negotiation so in the store (<see cref="StrategyTestSupport.UnmarkAsync"/>),
/// as a release before T62 started it; the others attach the listing copy before the start. The
/// tests of T62-10 prove the rule on negotiations started from T62.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class StrategyAfterDealRuleTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyAfterDealRuleTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private const string Stricter = """{"name":"TEST stricter","strategyBody":"Treat it as one item.","guardrails":{"stricterAfterDeal":true}}""";

    private const string NotStricter = """{"name":"TEST not stricter","strategyBody":"Sell as many as asked.","guardrails":{"stricterAfterDeal":false}}""";

    /// <summary>The flag edits of a copy or an original: the whole set replaced, the flag as given.</summary>
    private static string FlagEdit(bool stricter) => "{\"guardrails\":{\"stricterAfterDeal\":" + (stricter ? "true" : "false") + "}}";

    /// <summary>
    /// A repeatable listing, the first buyer's negotiation with the owner's offer to accept, and
    /// another live negotiation on it. T62: the first negotiation made one a release before T62
    /// started (unmarked), where the owner's listing copy, attached after the start, applies.
    /// </summary>
    private async Task<(Deal Deal, Side Other)> RepeatableAsync()
    {
        var deal = await DealAsync(_factory, repeatable: true);
        await UnmarkAsync(_factory, deal.Negotiation);
        return (deal, await AnotherSideAsync(_factory, deal));
    }

    /// <summary>Makes an original of <paramref name="party"/>'s and attaches it at <paramref name="target"/>; the original's ID.</summary>
    private static async Task<Guid> AttachNewAsync(ListingParty party, string target, string original)
    {
        var id = await CreateIdAsync(party.Client, original);
        await AttachOkAsync(party.Client, target, id);
        return id;
    }

    private static string TargetOf(Deal deal, bool onNegotiation) => onNegotiation ? OnNegotiation(deal.Negotiation) : OnListing(deal.Listing);

    /// <summary>The buyer accepts the owner's offer; 200 or the test fails. The event mark taken just before.</summary>
    private async Task<long> BuyerAcceptsAsync(Deal deal)
    {
        var mark = await EventTestSupport.MarkAsync(_factory);
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(deal.Buyer.Client, deal.Offer));
        return mark;
    }

    // ---- T21-19: the owner's copy decides ------------------------------------------------------

    // The owner's copy says stricterAfterDeal, on the listing, then (another deal) on the
    // negotiation: the repeatable listing is reserved at the accept, reason AfterDealRule, the
    // other live negotiation paused with its event.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_TheOwnersCopySaysStricter_TheRepeatableListingIsReserved_TheOtherPaused(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
    }

    // The owner's copy with the flag false (the default), on either target: not reserved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_TheOwnersCopysFlagFalse_NotReserved(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), NotStricter);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // A stricter copy detached before the accept: on the listing nothing applies; on the
    // negotiation the detach gives the side its default copy (T63 task document 2.12), the
    // platform's, whose flag is false. Not reserved either way.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_AfterTheStricterCopyIsDetached_NotReserved(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);
        using (var detach = await DetachAsync(deal.Owner.Client, TargetOf(deal, onNegotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // Question 3: the original's flag edited to false after the copy was made changes no copy;
    // the copy still says stricter, so the listing is reserved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_TheOriginalsFlagEditedToFalseAfterTheCopy_StillReserved_TheCopyDecides(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        var original = await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);
        using (var patch = await PatchAsync(deal.Owner.Client, original, FlagEdit(stricter: false)))
            Assert.False((await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("guardrails").GetProperty("stricterAfterDeal").GetBoolean());

        var mark = await BuyerAcceptsAsync(deal);

        await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
    }

    // The copy's own flag edited to false: not reserved; and the reverse, a copy made from an
    // original that is not stricter, edited to true: reserved (its original still says false).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_TheCopysFlagEdited_TheEditDecides(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);
        Assert.False((await EditCopyOkAsync(deal.Owner.Client, TargetOf(deal, onNegotiation), FlagEdit(stricter: false)))
            .GetProperty("guardrails").GetProperty("stricterAfterDeal").GetBoolean());

        var mark = await BuyerAcceptsAsync(deal);

        await AssertNotReservedAsync(_factory, deal, other, mark);

        var (raised, raisedOther) = await RepeatableAsync();
        var original = await AttachNewAsync(raised.Owner, TargetOf(raised, onNegotiation), NotStricter);
        await EditCopyOkAsync(raised.Owner.Client, TargetOf(raised, onNegotiation), FlagEdit(stricter: true));
        Assert.False((await GetAsync(raised.Owner.Client, original)).GetProperty("guardrails").GetProperty("stricterAfterDeal").GetBoolean());

        mark = await BuyerAcceptsAsync(raised);

        await AssertReservedByTheRuleAsync(_factory, raised, raisedOther, mark);
    }

    // Question 3: the original deleted after the copy was made: the copy stays live and still
    // applies, so the listing is reserved.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_AfterTheOriginalIsDeleted_StillReserved(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        var original = await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);
        using (var delete = await deal.Owner.Client.DeleteAsync($"/strategies/{original}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.False((await StoredAsync(_factory, original))!.IsActive);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
    }

    // Settled in T21d (task document 5.4): the rule reads the copy's stricterAfterDeal alone. A
    // copy whose latestEndAt has passed still applies its flag: the end time stops the assistant
    // only (question 6), and the stricter rule applies at every accept (2.2).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T21_19_ACopyPastItsLatestEndTime_StillReserved(bool onNegotiation)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, TargetOf(deal, onNegotiation), Stricter);
        DateTimeOffset? past = DateTimeOffset.UtcNow.AddDays(-1);
        // T63f (T63-28): on the copy's target only; the owner's default copy on the other
        // negotiation (the start gave it one) is not this copy.
        var target = onNegotiation ? deal.Negotiation : deal.Listing;
        Assert.Equal(1, await ReadAsync(_factory, db => db.AttachedStrategies
            .Where(a => a.OwnerParticipantId == deal.Owner.Sub && a.DetachedAt == null && a.TargetId == target)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LatestEndAt, past))));

        var mark = await BuyerAcceptsAsync(deal);

        await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
    }

    // ---- T21-20: whose copy, which listing, whoever accepts ------------------------------------

    // Settled in T21d (task document 5.4): in a negotiation the listing's owner is not a party to
    // (a negotiation of the previous release, T13-07), the owner has no side, so no copy of theirs
    // applies (2.5, rule 1) and the rule says no, whatever their listing copy says: the accept is
    // 200, the repeatable listing is not reserved, and T13's "cannot be reserved" refusal is never
    // reached through a strategy.
    [Fact]
    public async Task T21_20_TheOwnerNotAParty_TheOwnersStricterListingCopy_DoesNotApply_NotReserved()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "owner");
        var a = await ListingTestHarness.RegisterAsync(_factory, "old-a");
        var b = await ListingTestHarness.RegisterAsync(_factory, "old-b");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
        await AttachNewAsync(owner, OnListing(listing), Stricter);
        var negotiation = Guid.NewGuid();
        await InsertAsThePreviousReleaseAsync(negotiation, listing, a.Sub, b.Sub);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(a.Client, negotiation, 500m));
        var listingBefore = await ListingTestHarness.ListingAsync(_factory, listing);

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(b.Client, offer));

        Assert.Equal(NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(_factory, negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, listing));
        var after = await ListingTestHarness.ListingAsync(_factory, listing);
        Assert.Equal((Dealoware.Domain.Artifacts.ListingStatus.Active, listingBefore.Version), (after.StoredStatus, after.Version));
    }

    // Security review S2: the rule asks for the listing's current owner, never for the
    // negotiation's selling party. A former owner, still the selling party of a negotiation of the
    // previous release, keeps a stricter copy on that negotiation and a stricter listing copy from
    // when the listing was theirs; the listing now belongs to someone who is not a party and has no
    // copy. Not reserved, 200. Were the selling party asked, its negotiation copy would say yes and
    // T13's single path would refuse the accept (the owner not a party): 409.
    [Fact]
    public async Task T21_20_AFormerOwnerStillTheSellingParty_ItsStricterCopies_DoNotApply_NotReserved()
    {
        var former = await ListingTestHarness.RegisterAsync(_factory, "former-owner");
        var current = await ListingTestHarness.RegisterAsync(_factory, "current-owner");
        var b = await ListingTestHarness.RegisterAsync(_factory, "old-b");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client, ListingTestHarness.RepeatableBody());
        await AttachNewAsync(former, OnListing(listing), Stricter);
        var negotiation = Guid.NewGuid();
        await InsertAsThePreviousReleaseAsync(negotiation, listing, former.Sub, b.Sub);
        await AttachNewAsync(former, OnNegotiation(negotiation), Stricter);
        await MoveInTheStoreAsync(listing, current.Sub);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(former.Client, negotiation, 500m));
        var listingBefore = await ListingTestHarness.ListingAsync(_factory, listing);

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(b.Client, offer));

        Assert.Equal(NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(_factory, negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, listing));
        var after = await ListingTestHarness.ListingAsync(_factory, listing);
        Assert.Equal((Dealoware.Domain.Artifacts.ListingStatus.Active, listingBefore.Version), (after.StoredStatus, after.Version));
    }

    // Security review S2, the reverse: the current owner is a party (here the buyer who started the
    // negotiation, before the listing was moved to them in the store) and has no copy; the former
    // owner, the selling party, keeps stricter copies on the negotiation and on the listing. Not
    // reserved. Were the selling party asked, the listing would be reserved (the owner is a party).
    [Fact]
    public async Task T21_20_TheCurrentOwnerAPartyWithNoCopy_TheSellingFormerOwnersStricterCopies_DoNotApply_NotReserved()
    {
        var former = await ListingTestHarness.RegisterAsync(_factory, "former-owner");
        var current = await ListingTestHarness.RegisterAsync(_factory, "current-owner");
        var listing = await ListingTestHarness.CreateIdAsync(former.Client, ListingTestHarness.RepeatableBody());
        var negotiation = await NegotiationStartHelper.StartIdAsync(current.Client, listing);
        await AttachNewAsync(former, OnListing(listing), Stricter);
        await AttachNewAsync(former, OnNegotiation(negotiation), Stricter);
        await MoveInTheStoreAsync(listing, current.Sub);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(former.Client, negotiation, 500m));
        var listingBefore = await ListingTestHarness.ListingAsync(_factory, listing);

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(current.Client, offer));

        Assert.Equal(NegotiationStatus.Agreed, (await ListingTestHarness.NegotiationAsync(_factory, negotiation)).Status);
        Assert.Empty(await ReservationsAsync(_factory, listing));
        var after = await ListingTestHarness.ListingAsync(_factory, listing);
        Assert.Equal((Dealoware.Domain.Artifacts.ListingStatus.Active, listingBefore.Version), (after.StoredStatus, after.Version));
    }

    // Question 2 (a): the buyer's copy never decides what happens to the owner's listing: a
    // buyer's stricter copy on the negotiation, with no owner's copy, and then with the owner's
    // listing copy saying false: not reserved.
    [Fact]
    public async Task T21_20_TheBuyersStricterCopy_IsIgnored()
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Buyer, OnNegotiation(deal.Negotiation), Stricter);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertNotReservedAsync(_factory, deal, other, mark);

        var (withOwners, withOwnersOther) = await RepeatableAsync();
        await AttachNewAsync(withOwners.Owner, OnListing(withOwners.Listing), NotStricter);
        await AttachNewAsync(withOwners.Buyer, OnNegotiation(withOwners.Negotiation), Stricter);

        mark = await BuyerAcceptsAsync(withOwners);

        await AssertNotReservedAsync(_factory, withOwners, withOwnersOther, mark);
    }

    // Question 1 (a): the owner's negotiation copy overrides the owner's listing copy, both ways.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task T21_20_TheNegotiationsCopyOverridesTheListings_BothWays(bool listingSays, bool negotiationSays)
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, OnListing(deal.Listing), listingSays ? Stricter : NotStricter);
        await AttachNewAsync(deal.Owner, OnNegotiation(deal.Negotiation), negotiationSays ? Stricter : NotStricter);

        var mark = await BuyerAcceptsAsync(deal);

        if (negotiationSays)
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        else
            await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // The rule is never asked for a single listing: with the owner's stricter copies on both
    // targets, the accept on a single listing reserves it for its kind (reason ListingKind) and
    // sends no statement that reads a copy; on a repeatable listing, the same accept sends exactly
    // one, the rule's read through the resolver, inside the accept's transaction.
    [Fact]
    public async Task T21_20_NeverAskedForASingleListing_NoCopyIsRead_OnARepeatableOneOneRead()
    {
        var log = new CommandLog();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(log))));

        foreach (var repeatable in new[] { false, true })
        {
            var deal = await DealAsync(_factory, repeatable);
            var other = await AnotherSideAsync(_factory, deal);
            await AttachNewAsync(deal.Owner, OnListing(deal.Listing), Stricter);
            await AttachNewAsync(deal.Owner, OnNegotiation(deal.Negotiation), Stricter);
            var mark = await EventTestSupport.MarkAsync(_factory);
            log.Clear();

            using (var buyer = ListingTestHarness.ClientOf(host, deal.Buyer))
                await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer, deal.Offer));

            var reads = log.Statements.Where(s => s.Sql.Contains("\"AttachedStrategies\"", StringComparison.Ordinal)).ToList();
            if (!repeatable)
            {
                Assert.Empty(reads);
                var reservation = Assert.Single(await ReservationsAsync(_factory, deal.Listing));
                Assert.Equal(ReservationReason.ListingKind, reservation.Reason);
                continue;
            }

            var read = Assert.Single(reads);
            Assert.True(read.InTransaction, $"the rule's read ran outside a transaction: {read.Sql}");
            Assert.DoesNotContain("\"Strategies\"", read.Sql, StringComparison.Ordinal);
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        }
    }

    // Whichever party accepts: here the owner accepts the buyer's offer (the owner is the
    // acceptor and the offer the buyer's); the owner's copy still decides.
    [Fact]
    public async Task T21_20_TheOwnerAccepts_TheBuyersOffer_TheOwnersCopyDecides()
    {
        var (deal, other) = await RepeatableAsync();
        await AttachNewAsync(deal.Owner, OnListing(deal.Listing), Stricter);
        var buyersOffer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Buyer.Client, deal.Negotiation, 470m));
        var mark = await EventTestSupport.MarkAsync(_factory);

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(deal.Owner.Client, buyersOffer));

        await AssertReservedByTheRuleAsync(_factory, deal, other, mark, buyersOffer);
    }

    // Whoever accepts and however: a full bot key (the buyer's), and a pass signed by the
    // Platform (the owner's, accepting the buyer's offer). Each accept on a repeatable listing
    // whose owner's copy says stricter reserves it.
    [Fact]
    public async Task T21_20_AFullBotKeyOrAPass_Accepts_TheRuleApplies()
    {
        await using var host = new PlatformTestHost();
        foreach (var byPass in new[] { false, true })
        {
            // Both parties made by the Platform, each client signed in with a full bot's key.
            var owner = await PlatformTestSupport.PlatformPartyAsync(host);
            var buyer = await PlatformTestSupport.PlatformPartyAsync(host);
            var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
            // T62: the owner's listing copy before the starts, so each start copies it.
            await AttachNewAsync(owner, OnListing(listing), Stricter);
            var deal = new Deal(owner, listing, await SideAsync(owner, buyer, listing));
            var other = await SideAsync(owner, await PlatformTestSupport.PlatformPartyAsync(host), listing, 480m);
            var mark = await EventTestSupport.MarkAsync(host);

            Guid accepted;
            if (byPass)
            {
                accepted = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(buyer.Client, deal.Negotiation, 470m));
                var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
                using var accept = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Post, $"/offers/{accepted}/accept");
                await JsonOfAsync(accept, HttpStatusCode.OK);
            }
            else
            {
                accepted = deal.Offer;
                using var accept = await ListingTestHarness.AcceptAsync(buyer.Client, accepted);
                await JsonOfAsync(accept, HttpStatusCode.OK);
            }

            await AssertReservedByTheRuleAsync(host, deal, other, mark, accepted);
        }
    }

    // ---- T62-10: the rule's input from T62 (task document 2.6) ----------------------------------

    /// <summary>
    /// A repeatable listing whose owner attached <paramref name="original"/> to it before any start;
    /// then the first buyer's negotiation with the owner's offer to accept, and another live one.
    /// Both started from T62, so each holds a start copy of the listing's copy for the owner.
    /// </summary>
    private async Task<(Deal Deal, Side Other)> RepeatableWithListingCopyAsync(string original)
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "owner");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
        await AttachNewAsync(owner, OnListing(listing), original);
        var deal = new Deal(owner, listing, await SideAsync(owner, await ListingTestHarness.RegisterAsync(_factory, "buyer"), listing));
        Assert.True(await MarkedAsync(_factory, deal.Negotiation));
        Assert.NotNull(Assert.Single(await SideRowsAsync(_factory, owner.Sub, deal.Negotiation)).SourceCopyId);
        return (deal, await AnotherSideAsync(_factory, deal));
    }

    // The listing copy's flag as it was at the start decides, through the start copy.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T62_10_TheListingCopysFlagAtTheStart_Decides(bool stricter)
    {
        var (deal, other) = await RepeatableWithListingCopyAsync(stricter ? Stricter : NotStricter);

        var mark = await BuyerAcceptsAsync(deal);

        if (stricter)
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        else
            await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // The listing copy's flag changed after the start reaches only later negotiations: turned off,
    // still reserved; turned on, still not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T62_10_TheListingCopysFlagChangedAfterTheStart_DoesNotDecide(bool stricterAtTheStart)
    {
        var (deal, other) = await RepeatableWithListingCopyAsync(stricterAtTheStart ? Stricter : NotStricter);
        Assert.Equal(!stricterAtTheStart, (await EditCopyOkAsync(deal.Owner.Client, OnListing(deal.Listing), FlagEdit(!stricterAtTheStart)))
            .GetProperty("guardrails").GetProperty("stricterAfterDeal").GetBoolean());

        var mark = await BuyerAcceptsAsync(deal);

        if (stricterAtTheStart)
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        else
            await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // The negotiation copy's flag edited decides, both ways.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T62_10_TheNegotiationCopysFlagEdited_Decides(bool stricterAtTheStart)
    {
        var (deal, other) = await RepeatableWithListingCopyAsync(stricterAtTheStart ? Stricter : NotStricter);
        await EditCopyOkAsync(deal.Owner.Client, OnNegotiation(deal.Negotiation), FlagEdit(!stricterAtTheStart));

        var mark = await BuyerAcceptsAsync(deal);

        if (stricterAtTheStart)
            await AssertNotReservedAsync(_factory, deal, other, mark);
        else
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
    }

    // The negotiation's copy detached (point A): none applies, the listing's stricter copy does not
    // come back, not reserved.
    [Fact]
    public async Task T62_10_TheNegotiationCopyDetached_NotReserved_TheListingsDoesNotComeBack()
    {
        var (deal, other) = await RepeatableWithListingCopyAsync(Stricter);
        using (var detach = await DetachAsync(deal.Owner.Client, OnNegotiation(deal.Negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        var mark = await BuyerAcceptsAsync(deal);

        await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // The listing had no copy at the start: a stricter copy attached to it afterwards does not
    // decide; not reserved. The same negotiation unmarked, as a release before T62 started it:
    // the listing's copy decides, as in T21-19.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T62_10_NoListingCopyAtTheStart_OneAttachedAfter_DecidesOnlyOnAnUnmarkedNegotiation(bool unmarked)
    {
        var deal = await DealAsync(_factory, repeatable: true);
        var other = await AnotherSideAsync(_factory, deal);
        // T63f (T63-22, T63-28): no listing copy at the start, so the owner got its default copy,
        // the platform default's, whose stricterAfterDeal is false; unmarked, as a release before
        // T62 (and T63) started it, the owner has no copy there.
        var given = Assert.Single(await SideRowsAsync(_factory, deal.Owner.Sub, deal.Negotiation));
        Assert.Equal((StrategyDefaultKind.Platform, false), (given.DefaultKind, given.StricterAfterDeal));
        if (unmarked)
            await UnmarkAsync(_factory, deal.Negotiation);
        await AttachNewAsync(deal.Owner, OnListing(deal.Listing), Stricter);

        var mark = await BuyerAcceptsAsync(deal);

        if (unmarked)
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        else
            await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    // ---- T63-22: the rule reads a default copy (T63f) ---------------------------------------------

    // The owner's own default says stricterAfterDeal: the start gives the owner its own default
    // copy (no listing copy), which reserves the repeatable listing at the accept; the platform
    // default's flag is false: not reserved.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T63_22_AnOwnDefaultStricter_Reserves_APlatformDefault_DoesNot(bool ownDefault)
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "owner");
        if (ownDefault)
        {
            var stricter = await CreateIdAsync(owner.Client, Stricter);
            using var marked = await SendAsync(owner.Client, HttpMethod.Put, $"/strategies/{stricter}/default");
            Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        }

        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
        var deal = new Deal(owner, listing, await SideAsync(owner, await ListingTestHarness.RegisterAsync(_factory, "buyer"), listing));
        var other = await AnotherSideAsync(_factory, deal);
        var given = Assert.Single(await SideRowsAsync(_factory, owner.Sub, deal.Negotiation));
        Assert.Equal(
            ownDefault ? (StrategyDefaultKind.Own, true) : (StrategyDefaultKind.Platform, false),
            (given.DefaultKind, given.StricterAfterDeal));

        var mark = await BuyerAcceptsAsync(deal);

        if (ownDefault)
            await AssertReservedByTheRuleAsync(_factory, deal, other, mark);
        else
            await AssertNotReservedAsync(_factory, deal, other, mark);
    }

    /// <summary>
    /// A negotiation with the previous release's columns named (no <c>PausedAt</c>), as
    /// <c>NegotiationDealAcceptTests</c> writes one: party A sells, party B buys, and neither owns
    /// the listing.
    /// </summary>
    private Task InsertAsThePreviousReleaseAsync(Guid id, Guid listing, string partyA, string partyB)
        => ReadAsync(_factory, db =>
        {
            string G(Guid g) => g.ToString("D").ToUpperInvariant();
            const string At = "'2026-11-20T08:00:00.0000000Z'";
#pragma warning disable EF1003 // test constants and IDs the test made, as literals so each database coerces them
            return db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"Negotiations\" (\"Id\", \"ArtifactId\", \"PartyAParticipantId\", \"PartyBParticipantId\", \"PartyAIntent\", "
                + "\"PartyBIntent\", \"Status\", \"StartsAt\", \"EndsAt\", \"CreatedAt\", \"UpdatedAt\", \"DeletedAt\", \"Version\") "
                + $"VALUES ('{G(id)}', '{G(listing)}', '{partyA}', '{partyB}', 'sell', 'buy', 0, NULL, NULL, {At}, NULL, NULL, 0)");
#pragma warning restore EF1003
        });

    // ---- T21-22 on the stricter path (security review S3) --------------------------------------

    /// <summary>A marker unique to the run, in letters only (a run of digits would read as a phone number).</summary>
    private static string Marker(string prefix)
        => prefix + new string(Guid.NewGuid().ToString("N").Select(c => char.IsDigit(c) ? (char)('g' + (c - '0')) : c).ToArray());

    /// <summary>An ID with or without its hyphens (T63f: <c>parameters-needed</c>'s dedupe key names its copy without them).</summary>
    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}(-?)[0-9a-fA-F]{4}\\1[0-9a-fA-F]{4}\\1[0-9a-fA-F]{4}\\1[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static readonly Regex AnyTime = new("\\d{4}-\\d{2}-\\d{2}T[0-9:.]+(Z|[+-]\\d{2}:\\d{2})?", RegexOptions.Compiled);

    /// <summary>A text with every ID and time put in a fixed form, to compare two deals.</summary>
    private static string Normalised(string text) => AnyTime.Replace(AnyId.Replace(text, "(id)"), "(time)");

    /// <summary>One of two twin deals: a repeatable listing of one owner's, the buyer's negotiation and the owner's offer in it, another party's negotiation with the owner's offer, and the IDs of the owner's original and copy.</summary>
    private sealed record Twin(Guid Listing, Guid Negotiation, Guid Offer, Guid OtherNegotiation, Guid OtherOffer, List<string> Secrets);

    /// <summary>A twin deal whose owner's listing copy, named and written with <paramref name="marker"/>, says <paramref name="stricter"/>.</summary>
    private async Task<Twin> TwinAsync(ListingParty owner, ListingParty buyer, ListingParty other, bool stricter, string marker)
    {
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.RepeatableBody());
        var original = await CreateIdAsync(owner.Client, System.Text.Json.JsonSerializer.Serialize(new
        {
            name = $"{marker} name",
            strategyBody = $"{marker} body",
            guardrails = new { stricterAfterDeal = stricter, acceptedTerms = new[] { $"{marker} term" } }
        }));
        // T62: the listing copy before the starts, so each start copies it for the owner's side;
        // the start copies' IDs are the owner's too, and reach no other party either.
        var copy = await AttachOkAsync(owner.Client, OnListing(listing), original);
        var side = await SideAsync(owner, buyer, listing);
        var otherSide = await SideAsync(owner, other, listing, 480m);
        var starts = new List<string>();
        foreach (var negotiation in new[] { side.Negotiation, otherSide.Negotiation })
            starts.Add(Assert.Single(await SideRowsAsync(_factory, owner.Sub, negotiation)).Id.ToString());
        return new Twin(listing, side.Negotiation, side.Offer, otherSide.Negotiation, otherSide.Offer,
            [original.ToString(), copy.GetProperty("copyId").GetGuid().ToString(), .. starts]);
    }

    /// <summary>
    /// What a party receives about one negotiation, by row: its read, its history, the offer, each
    /// of its events (what T17 delivers, as stored, without its number) and its deal record.
    /// </summary>
    private async Task<SortedDictionary<string, string>> ReceivedAsync(ListingParty party, Guid negotiation, Guid offer)
    {
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (row, path) in new[] { ("negotiation", $"/negotiations/{negotiation}"), ("history", $"/negotiations/{negotiation}/history"), ("offer", $"/offers/{offer}") })
        {
            using var response = await party.Client.GetAsync(path);
            rows[row] = $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        }

        var events = await EventTestSupport.EventsOfNegotiationAsync(_factory, negotiation);
        for (var i = 0; i < events.Count; i++)
            rows[$"event {i:D2}"] = EventText(events[i]);
        var deals = await ReadAsync(_factory, db => db.DealRecords.AsNoTracking().Where(d => d.NegotiationId == negotiation).ToListAsync());
        for (var i = 0; i < deals.Count; i++)
            rows[$"deal {i}"] = deals[i].Body;
        return rows;
    }

    /// <summary>An event as stored, every member but its number in the log.</summary>
    private static string EventText(Dealoware.Domain.Events.EngineEvent e)
        => string.Join('|', e.Id, e.Type, e.FormatVersion, e.CreatedAt.ToString("O"), e.NegotiationId, e.OfferId, e.ReplacesOfferId, e.ArtifactId,
            e.Reason, e.EndsAt?.ToString("O"), e.Amount, e.Currency, e.ActorKind, e.ActorSub, e.DedupeKey, e.OrderGroup);

    /// <summary>No text holds a strategy word, the marker, or the original's or the copy's ID.</summary>
    private static void AssertHoldsNoStrategy(string what, string text, Twin twin, string marker)
    {
        foreach (var word in new[] { "stricter", "afterdeal", "strateg", "guardrail", "copyid", marker })
            Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{what} holds \"{word}\": {text}");
        foreach (var secret in twin.Secrets)
            Assert.False(text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what} holds the ID {secret}: {text}");
    }

    // Security review S3 (HLS S7, task document 4.4): the one path where a copy changes what the
    // engine sends. Two twin deals of one owner, with the same buyer and the same other party, on
    // repeatable listings; the owner's listing copy says stricterAfterDeal in one and not in the
    // other. After each accept, the buyer's accept answer and everything the buyer receives about
    // its negotiation (its read, history, offer, events and deal record) are the same in both but
    // for IDs and times; the other party's are the same but for the pause itself (the status read
    // Paused, and one negotiation-paused event). Nothing either receives holds the original's or
    // the copy's ID, the copy's name, body or terms, stricterAfterDeal or AfterDealRule.
    [Fact]
    public async Task T21_22_OnTheStricterPath_TheBuyerAndThePausedParty_ReceiveWhatTheirTwinsDo_ButThePause()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "owner");
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "buyer");
        var other = await ListingTestHarness.RegisterAsync(_factory, "another");
        var marker = Marker("StricterMark");
        var strict = await TwinAsync(owner, buyer, other, stricter: true, marker);
        var plain = await TwinAsync(owner, buyer, other, stricter: false, marker);

        var answers = new List<string>();
        foreach (var twin in new[] { strict, plain })
        {
            using var accept = await ListingTestHarness.AcceptAsync(buyer.Client, twin.Offer);
            answers.Add((await JsonOfAsync(accept, HttpStatusCode.OK)).GetRawText());
        }

        Assert.Single(await ReservationsAsync(_factory, strict.Listing));
        Assert.Empty(await ReservationsAsync(_factory, plain.Listing));
        AssertHoldsNoStrategy("the accept's answer", answers[0], strict, marker);
        Assert.Equal(Normalised(answers[1]), Normalised(answers[0]));

        // The buyer: everything the same.
        var buyerStrict = await ReceivedAsync(buyer, strict.Negotiation, strict.Offer);
        var buyerPlain = await ReceivedAsync(buyer, plain.Negotiation, plain.Offer);
        foreach (var (row, text) in buyerStrict)
            AssertHoldsNoStrategy($"the buyer's {row}", text, strict, marker);
        Assert.Contains("deal 0", buyerStrict.Keys);
        Assert.Contains("event 00", buyerStrict.Keys);
        Assert.Equal(buyerPlain.Keys, buyerStrict.Keys);
        foreach (var (row, text) in buyerStrict)
            Assert.True(Normalised(text) == Normalised(buyerPlain[row]), $"the buyer's {row} differs from its twin's:\n{text}\n{buyerPlain[row]}");

        // The other party: the same but for the pause itself.
        var otherStrict = await ReceivedAsync(other, strict.OtherNegotiation, strict.OtherOffer);
        var otherPlain = await ReceivedAsync(other, plain.OtherNegotiation, plain.OtherOffer);
        foreach (var (row, text) in otherStrict)
            AssertHoldsNoStrategy($"the paused party's {row}", text, strict, marker);
        Assert.Contains("\"Paused\"", otherStrict["negotiation"], StringComparison.Ordinal);
        var paused = otherStrict.Where(r => r.Key.StartsWith("event ", StringComparison.Ordinal) && r.Value.Contains($"|{Dealoware.Domain.Events.EngineEvent.NegotiationPaused}|", StringComparison.Ordinal)).ToList();
        Assert.Single(paused);
        Assert.DoesNotContain(otherPlain.Values, v => v.Contains($"|{Dealoware.Domain.Events.EngineEvent.NegotiationPaused}|", StringComparison.Ordinal));
        static IEnumerable<string> Events(SortedDictionary<string, string> rows, string? leaveOut)
            => rows.Where(r => r.Key.StartsWith("event ", StringComparison.Ordinal) && r.Key != leaveOut).Select(r => Normalised(r.Value));
        Assert.Equal(Events(otherPlain, null), Events(otherStrict, paused[0].Key));
        foreach (var row in otherStrict.Keys.Where(k => !k.StartsWith("event ", StringComparison.Ordinal)))
        {
            var withThePause = Normalised(otherStrict[row]);
            var asOpen = row == "negotiation" ? withThePause.Replace("\"Paused\"", "\"Open\"", StringComparison.Ordinal) : withThePause;
            Assert.True(asOpen == Normalised(otherPlain[row]), $"the paused party's {row} differs from its twin's but for the pause:\n{otherStrict[row]}\n{otherPlain[row]}");
        }
    }

    /// <summary>
    /// Gives the listing to <paramref name="owner"/> in the store, leaving every copy live, as no
    /// route would (the operator's owner move detaches the old owner's listing copy and is refused
    /// while a negotiation is Open), as T21-16 does for a former owner's copy.
    /// </summary>
    private Task MoveInTheStoreAsync(Guid listing, string owner)
        => ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == listing)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerParticipantId, owner)));

    /// <summary>Every statement EF sends through the contexts it is added to, with whether it ran inside a transaction.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<(string Sql, bool InTransaction)> _statements = new();

        public IReadOnlyList<(string Sql, bool InTransaction)> Statements => _statements.ToArray();

        public void Clear() => _statements.Clear();

        private void Add(DbCommand command) => _statements.Enqueue((command.CommandText, command.Transaction is not null));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Add(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

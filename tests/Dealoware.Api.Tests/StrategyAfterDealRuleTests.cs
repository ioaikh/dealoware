using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using Dealoware.Domain.Negotiations;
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

    /// <summary>A repeatable listing, the first buyer's negotiation with the owner's offer to accept, and another live negotiation on it.</summary>
    private async Task<(Deal Deal, Side Other)> RepeatableAsync()
    {
        var deal = await DealAsync(_factory, repeatable: true);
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

    // A stricter copy detached before the accept: nothing applies, not reserved.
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
        Assert.Equal(1, await ReadAsync(_factory, db => db.AttachedStrategies
            .Where(a => a.OwnerParticipantId == deal.Owner.Sub && a.DetachedAt == null)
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
            var deal = new Deal(owner, listing, await SideAsync(owner, buyer, listing));
            var other = await SideAsync(owner, await PlatformTestSupport.PlatformPartyAsync(host), listing, 480m);
            await AttachNewAsync(owner, OnListing(listing), Stricter);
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

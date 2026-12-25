using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21c (E5.2, question 1 (a), task document 2.4, 2.5, 3.2): the copy that applies to one side of
/// one negotiation, through <see cref="IStrategyResolver"/> and through the <c>applies</c> member of
/// <c>GET /negotiations/{id}/strategy</c>, and the operator's owner move, which detaches the old
/// owner's listing copy. On both databases (the PostgreSQL CI job runs this class by name). T21-16.
/// <para>
/// T62 (task document 2.3, T62-09, T62-24): the listing's copy applies only on a negotiation whose
/// start did not run T62's copy step (the marker false). T21's tests of that rule make their
/// negotiation so in the store (<see cref="StrategyTestSupport.UnmarkAsync"/>), as a release
/// before T62 started it; the tests of T62-09 prove the rule on marked negotiations.
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class StrategyResolverTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyResolverTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private const string ListingOriginal = """{"name":"TEST on the listing","strategyBody":"Hold at the asking price.","guardrails":{"lowestValue":90,"currency":"USD","maxRounds":4,"stricterAfterDeal":true}}""";

    private const string NegotiationOriginal = """{"name":"TEST on the negotiation","strategyBody":"Come down a little.","guardrails":{"lowestValue":70,"currency":"USD","maxRounds":8}}""";

    /// <summary>An owner's listing and a buyer's negotiation on it: the owner is party B, the buyer party A.</summary>
    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Listing, Guid Negotiation)> NegotiationAsync()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        return (owner, buyer, listing, negotiation);
    }

    /// <summary>As <see cref="NegotiationAsync"/>, the negotiation then made one a release before T62 started (unmarked).</summary>
    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Listing, Guid Negotiation)> UnmarkedNegotiationAsync()
    {
        var made = await NegotiationAsync();
        await UnmarkAsync(_factory, made.Negotiation);
        return made;
    }

    /// <summary>A second buyer's negotiation on the listing, made one a release before T62 started (unmarked).</summary>
    private async Task<Guid> UnmarkedOtherAsync(Guid listing)
    {
        var other = await NegotiationStartHelper.StartIdAsync((await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer")).Client, listing);
        await UnmarkAsync(_factory, other);
        return other;
    }

    private async Task<AppliedStrategy?> ResolveAsync(Guid negotiation, string sub)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IStrategyResolver>().ForSideAsync(negotiation, sub);
    }

    /// <summary>The <c>applies</c> member of the caller's <c>GET /negotiations/{id}/strategy</c>.</summary>
    private static async Task<JsonElement> AppliesAsync(HttpClient client, Guid negotiation)
    {
        var answer = await ReadTargetAsync(client, OnNegotiation(negotiation));
        // T22f (question 9 (a)): the GET answer also carries everyAcceptWaits; the attach and edit answers do not.
        // T63d (T63-28): and the caller's side's goal.
        Assert.Equal(["negotiationId", "attached", "applies", "everyAcceptWaits", "goal"], answer.EnumerateObject().Select(p => p.Name).ToArray());
        return answer.GetProperty("applies");
    }

    /// <summary>Asserts <c>applies</c> names <paramref name="copyId"/>, attached on <paramref name="from"/>.</summary>
    private static void AssertApplies(JsonElement applies, Guid copyId, string from)
    {
        Assert.Equal(["copyId", "from"], applies.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(copyId, applies.GetProperty("copyId").GetGuid());
        Assert.Equal(from, applies.GetProperty("from").GetString());
    }

    private static Guid IdOf(JsonElement copy) => copy.GetProperty("copyId").GetGuid();

    // ---- T21-16: which copy applies -----------------------------------------------------------

    // Question 1 (a): the negotiation's copy applies there; the listing's applies to the listing's
    // other negotiations. The resolver answers the copy's own name, body, guardrails and version.
    [Fact]
    public async Task T21_16_TheNegotiationsCopyOverTheListings_TheListingsInTheOtherNegotiations()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var other = await UnmarkedOtherAsync(listing);
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var onNegotiation = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));

        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(onNegotiation), "negotiation");
        AssertApplies(await AppliesAsync(owner.Client, other), IdOf(onListing), "listing");

        var applied = await ResolveAsync(negotiation, owner.Sub);
        Assert.NotNull(applied);
        Assert.Equal(StrategyTargetKind.Negotiation, applied.From);
        Assert.Equal(
            (IdOf(onNegotiation), "TEST on the negotiation", "Come down a little.", 70m, 8, 0u),
            (applied.Copy.Id, applied.Copy.Name, applied.Copy.StrategyBody, applied.Copy.LowestValue!.Value, applied.Copy.MaxRounds!.Value, applied.Copy.Version));

        var fromListing = await ResolveAsync(other, owner.Sub);
        Assert.NotNull(fromListing);
        Assert.Equal((StrategyTargetKind.Listing, IdOf(onListing), true), (fromListing.From, fromListing.Copy.Id, fromListing.Copy.StricterAfterDeal));
    }

    [Fact]
    public async Task T21_16_OnlyTheListingsCopy_ItApplies_FromTheListing()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));

        var answer = await ReadTargetAsync(owner.Client, OnNegotiation(negotiation));

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("attached").ValueKind);
        AssertApplies(answer.GetProperty("applies"), IdOf(onListing), "listing");
        Assert.Equal(IdOf(onListing), (await ResolveAsync(negotiation, owner.Sub))!.Copy.Id);
    }

    // The buyer is a party but does not own the listing: the seller's listing copy never applies
    // to the buyer's side. The buyer's own copy on the negotiation applies to the buyer only.
    [Fact]
    public async Task T21_16_TheBuyer_NoneFromTheSellersListingCopy_OnlyItsOwnCopy()
    {
        var (owner, buyer, listing, negotiation) = await UnmarkedNegotiationAsync();
        var sellers = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));

        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(buyer.Client, negotiation)).ValueKind);
        Assert.Null(await ResolveAsync(negotiation, buyer.Sub));

        var buyers = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, NegotiationOriginal));

        AssertApplies(await AppliesAsync(buyer.Client, negotiation), IdOf(buyers), "negotiation");
        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(sellers), "listing");
        Assert.Equal(buyer.Sub, (await ResolveAsync(negotiation, buyer.Sub))!.Copy.OwnerParticipantId);
        Assert.Equal(owner.Sub, (await ResolveAsync(negotiation, owner.Sub))!.Copy.OwnerParticipantId);
    }

    // Not a party, or no such negotiation: none, whatever copies there are.
    [Fact]
    public async Task T21_16_ANonPartyOrAnUnknownNegotiation_None()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var stranger = await ListingTestHarness.RegisterAsync(_factory, "strategy-stranger");
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));

        Assert.Null(await ResolveAsync(negotiation, stranger.Sub));
        Assert.Null(await ResolveAsync(Guid.NewGuid(), owner.Sub));
        Assert.Null(await ResolveAsync(negotiation, string.Empty));
        using var get = await stranger.Client.GetAsync(OnNegotiation(negotiation));
        await AssertBare404Async(get);
    }

    // Rule 1 alone decides here (security review S1): after the operator moves the listing to a
    // new owner who attaches a listing copy, the new owner owns the listing and has a live copy on
    // it, but is not a party to the negotiation started under the old owner: none, and the route
    // is a bare 404. Without the party filter the resolver would answer the new owner's copy.
    [Fact]
    public async Task T21_16_ANonPartyListingOwnerWithACopy_None()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        using (var close = await owner.Client.PostAsync($"/negotiations/{negotiation}/close", null))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        using (var move = await NegotiationDealHelper.OwnerMoveAsync(_factory, listing, newOwner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        await AttachOkAsync(newOwner.Client, OnListing(listing), await CreateIdAsync(newOwner.Client, ListingOriginal));
        Assert.Null(Assert.Single(await SideRowsAsync(_factory, newOwner.Sub, listing)).DetachedAt);

        Assert.Null(await ResolveAsync(negotiation, newOwner.Sub));
        using var get = await newOwner.Client.GetAsync(OnNegotiation(negotiation));
        await AssertBare404Async(get);
    }

    // Settled in T21c (task document 5.4): the resolver filters on no soft deletion of the
    // negotiation and no removal of the listing, as on no status. The routes answer 404 there
    // before asking it, so it is asked directly.
    [Fact]
    public async Task T21_16_ASoftDeletedNegotiationOrARemovedOrCompletedListing_TheCopyStillResolves()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        var other = await UnmarkedOtherAsync(listing);
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var onNegotiation = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));

        await NegotiationDealHelper.SoftDeleteNegotiationAsync(_factory, negotiation);
        Assert.Equal((IdOf(onNegotiation), StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));

        await ListingTestHarness.SetStatusAsync(_factory, listing, Dealoware.Domain.Artifacts.ListingStatus.Completed);
        Assert.Equal((IdOf(onListing), StrategyTargetKind.Listing), Of(await ResolveAsync(other, owner.Sub)));

        await ListingTestHarness.SetRemovedAsync(_factory, listing);
        Assert.Equal((IdOf(onListing), StrategyTargetKind.Listing), Of(await ResolveAsync(other, owner.Sub)));
        Assert.Equal((IdOf(onNegotiation), StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));

        static (Guid, StrategyTargetKind) Of(AppliedStrategy? applied)
        {
            Assert.NotNull(applied);
            return (applied.Copy.Id, applied.From);
        }
    }

    // After a detach of the negotiation's copy the listing's applies again; after the listing's
    // too, none. T63f (T63 answer Q1, T63-28): on an Open negotiation the detach gives the side
    // its default copy, which applies; with it removed in the store (a side the previous release's
    // detach left with no copy), the listing's applies again, as T21's rule says.
    [Fact]
    public async Task T21_16_AfterDetach_TheListingsCopyAgain_ThenNone()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));

        using (var detach = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        var given = Assert.Single((await SideRowsAsync(_factory, owner.Sub, negotiation)).Where(r => r.DetachedAt is null));
        Assert.Equal(StrategyDefaultKind.Platform, given.DefaultKind);
        AssertApplies(await AppliesAsync(owner.Client, negotiation), given.Id, "negotiation");

        await WithoutDefaultCopiesAsync(_factory, negotiation);
        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(onListing), "listing");

        using (var detach = await DetachAsync(owner.Client, OnListing(listing)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(owner.Client, negotiation)).ValueKind);
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));
    }

    // Question 3: the copy applies whatever is done to its original. Edited: the copy, with its own
    // content, not the original's new one. Deleted after it was attached: still the copy.
    [Fact]
    public async Task T21_16_AfterTheOriginalIsEditedOrDeleted_StillTheCopy_WithItsOwnContent()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        // T62: the other negotiation started before the listing's copy, as a release before T62
        // started it, so the listing's copy applies there (T21's rule 3).
        var other = await UnmarkedOtherAsync(listing);
        var listingOriginal = await CreateIdAsync(owner.Client, ListingOriginal);
        var negotiationOriginal = await CreateIdAsync(owner.Client, NegotiationOriginal);
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), listingOriginal);
        var onNegotiation = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), negotiationOriginal);

        foreach (var id in new[] { listingOriginal, negotiationOriginal })
        {
            using var patch = await PatchAsync(owner.Client, id, """{"name":"TEST edited original","guardrails":{"maxRounds":1}}""");
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(onNegotiation), "negotiation");
        AssertApplies(await AppliesAsync(owner.Client, other), IdOf(onListing), "listing");
        var edited = (await ResolveAsync(negotiation, owner.Sub))!.Copy;
        Assert.Equal(("TEST on the negotiation", 8), (edited.Name, edited.MaxRounds!.Value));

        foreach (var id in new[] { listingOriginal, negotiationOriginal })
        {
            using var delete = await owner.Client.DeleteAsync($"/strategies/{id}");
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(onNegotiation), "negotiation");
        AssertApplies(await AppliesAsync(owner.Client, other), IdOf(onListing), "listing");
        var afterDelete = (await ResolveAsync(other, owner.Sub))!.Copy;
        Assert.Equal(("TEST on the listing", 4, true), (afterDelete.Name, afterDelete.MaxRounds!.Value, afterDelete.StricterAfterDeal));
    }

    // Task document 2.5: no filter on the negotiation's or the listing's status; each caller
    // checks the statuses it needs (the after-deal rule asks after the move to Agreed).
    [Theory]
    [InlineData(NegotiationStatus.Paused)]
    [InlineData(NegotiationStatus.Agreed)]
    [InlineData(NegotiationStatus.Closed)]
    [InlineData(NegotiationStatus.Expired)]
    public async Task T21_16_NoStatusIsFiltered_AnEndedNegotiationStillHasItsCopy(NegotiationStatus status)
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, status);

        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(onListing), "listing");
        Assert.Equal(IdOf(onListing), (await ResolveAsync(negotiation, owner.Sub))!.Copy.Id);
    }

    // A listing copy whose owner is no longer the listing's owner is ignored (the listing's owner
    // changed in the store, with the copy left live, as no route of the engine would leave it).
    [Fact]
    public async Task T21_16_AListingCopyOfAFormerOwner_IsIgnored()
    {
        var (owner, _, listing, negotiation) = await UnmarkedNegotiationAsync();
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == listing)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerParticipantId, newOwner.Sub)));

        Assert.Null(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).DetachedAt);
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(owner.Client, negotiation)).ValueKind);
        // The new owner is not a party to the negotiation started under the old one.
        Assert.Null(await ResolveAsync(negotiation, newOwner.Sub));
    }

    // The resolver sends one statement, naming only the copies, the negotiation and the listing
    // tables: never Strategies.
    [Fact]
    public async Task T21_16_TheResolverSendsOneStatement_NamingOnlyCopiesNegotiationsAndListings()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));
        var log = new CommandLog();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(log))));

        foreach (var sub in new[] { owner.Sub, "participant:not-a-party" })
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await db.Database.OpenConnectionAsync();
            log.Commands.Clear();

            await scope.ServiceProvider.GetRequiredService<IStrategyResolver>().ForSideAsync(negotiation, sub);

            var sql = Assert.Single(log.Commands);
            var tables = Regex.Matches(sql, "(?:FROM|JOIN)\\s+\"(\\w+)\"", RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value)
                .Distinct()
                .Order()
                .ToArray();
            Assert.True(
                tables.SequenceEqual(new[] { "Artifacts", "AttachedStrategies", "Negotiations" }),
                $"tables {string.Join(", ", tables)} in: {sql}");
            Assert.DoesNotContain("\"Strategies\"", sql, StringComparison.Ordinal);
        }
    }

    // Settled in T21c (task document 5.4): where the policy denies reading a copy as such
    // (StrategyAttachment), applies is null, as attached is; the copy still applies.
    [Fact]
    public async Task T21_16_APolicyThatDeniesReadingAttachments_AnswersAppliesNull_AsAttached()
    {
        var (owner, _, _, negotiation) = await NegotiationAsync();
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyAttachment));
        }));
        using var client = ListingTestHarness.ClientOf(host, owner);

        var answer = await ReadTargetAsync(client, OnNegotiation(negotiation));

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("attached").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("applies").ValueKind);
        Assert.NotNull(await ResolveAsync(negotiation, owner.Sub));
    }

    // ---- T62-09: the rule from T62 (task document 2.3) -----------------------------------------

    // A negotiation started from T62 is marked. Its start copy applies, from the negotiation; a
    // listing copy attached after the start never applies there; the same listing copy applies,
    // from the listing, on an unmarked negotiation of the same listing, as in T21.
    [Fact]
    public async Task T62_09_AMarkedNegotiation_ItsOwnCopyApplies_NeverTheListings_AnUnmarkedOneAsInT21()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var bare = await NegotiationStartHelper.StartIdAsync((await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer")).Client, listing);
        var old = await UnmarkedOtherAsync(listing);
        var onListing = await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var copied = await NegotiationStartHelper.StartIdAsync((await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer")).Client, listing);
        Assert.True(await MarkedAsync(_factory, bare));
        Assert.True(await MarkedAsync(_factory, copied));

        // The start copy, made from the listing's copy, applies where it was made.
        var start = Assert.Single(await SideRowsAsync(_factory, owner.Sub, copied));
        Assert.Equal(IdOf(onListing), start.SourceCopyId);
        AssertApplies(await AppliesAsync(owner.Client, copied), start.Id, "negotiation");
        Assert.Equal((start.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(copied, owner.Sub)));

        // Started before the listing had a copy: T63f (T63-28) the seller's default copy, made at
        // the start, applies from the negotiation; the listing's copy attached since never.
        var sellersDefault = Assert.Single(await SideRowsAsync(_factory, owner.Sub, bare));
        Assert.Equal(StrategyDefaultKind.Platform, sellersDefault.DefaultKind);
        Assert.Equal((sellersDefault.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(bare, owner.Sub)));
        AssertApplies(await AppliesAsync(owner.Client, bare), sellersDefault.Id, "negotiation");

        // With no copy there, written to the store as the previous release left it: none applies,
        // and still never the listing's copy.
        await WithoutDefaultCopiesAsync(_factory, bare);
        Assert.Null(await ResolveAsync(bare, owner.Sub));
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(owner.Client, bare)).ValueKind);

        // Unmarked: the listing's copy, as T21's rule 3.
        Assert.Equal((IdOf(onListing), StrategyTargetKind.Listing), Of(await ResolveAsync(old, owner.Sub)));
        AssertApplies(await AppliesAsync(owner.Client, old), IdOf(onListing), "listing");

        // Not a party: none, marked or not.
        Assert.Null(await ResolveAsync(copied, "participant:not-a-party"));
        Assert.Null(await ResolveAsync(old, "participant:not-a-party"));
    }

    // T21's known limit 17 closed for marked negotiations (task document 2.7, security review
    // NIT 2): a buyer who later owns the listing (the listing written to them in the store) and
    // keeps a copy on it gets none on a marked negotiation; on the same negotiation unmarked, as
    // T21's rule 3, they get their listing copy.
    [Fact]
    public async Task T62_09_ABuyerWhoLaterOwnsTheListing_GetsNoListingCopyOnAMarkedNegotiation_ButDoesOnAnUnmarkedOne()
    {
        var (owner, buyer, listing, negotiation) = await NegotiationAsync();
        Assert.True(await MarkedAsync(_factory, negotiation));
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == listing)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerParticipantId, buyer.Sub)));
        var buyersListingCopy = await AttachOkAsync(buyer.Client, OnListing(listing), await CreateIdAsync(buyer.Client, ListingOriginal));

        // T63f (T63-28): each side's default copy, made at the start, applies from the negotiation;
        // the buyer's listing copy never.
        var buyersDefault = Assert.Single(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        Assert.Equal((buyersDefault.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, buyer.Sub)));
        AssertApplies(await AppliesAsync(buyer.Client, negotiation), buyersDefault.Id, "negotiation");

        // With no copy on either side, written to the store: none, still never the listing's copy.
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        Assert.Null(await ResolveAsync(negotiation, buyer.Sub));
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(buyer.Client, negotiation)).ValueKind);
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));

        await UnmarkAsync(_factory, negotiation);
        Assert.Equal((IdOf(buyersListingCopy), StrategyTargetKind.Listing), Of(await ResolveAsync(negotiation, buyer.Sub)));
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));
    }

    // Point A: a seller who detaches the negotiation's copy leaves none applying there; the
    // listing's copy does not come back. A copy attached there afterwards applies. T63f (T63
    // answer Q1, task document 2.12, T63-28): the detach now gives the seller its default copy,
    // which applies; with no copy, written to the store, none applies; never the listing's.
    [Fact]
    public async Task T62_09_AMarkedNegotiation_TheSellerDetachesItsCopy_NoneApplies_TheListingsDoesNotComeBack()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var negotiation = await NegotiationStartHelper.StartIdAsync((await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer")).Client, listing);
        Assert.NotNull(await ResolveAsync(negotiation, owner.Sub));

        using (var detach = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        var given = Assert.Single(await SideRowsAsync(_factory, owner.Sub, negotiation), r => r.DetachedAt is null);
        Assert.Equal((StrategyDefaultKind.Platform, 1u), (given.DefaultKind, given.Version));
        Assert.Equal((given.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));
        AssertApplies(await AppliesAsync(owner.Client, negotiation), given.Id, "negotiation");

        await WithoutDefaultCopiesAsync(_factory, negotiation);
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(owner.Client, negotiation)).ValueKind);

        var attached = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client, NegotiationOriginal));
        AssertApplies(await AppliesAsync(owner.Client, negotiation), IdOf(attached), "negotiation");
    }

    // The listing is joined only for rule 3, by a left join: a marked negotiation whose listing row
    // is gone (as no route of the engine leaves it) still resolves its own copy; an unmarked one
    // there has its own copy too, and no listing copy.
    [Fact]
    public async Task T62_09_AMarkedNegotiationWhoseListingRowIsMissing_StillResolvesItsOwnCopy()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var negotiation = await NegotiationStartHelper.StartIdAsync((await ListingTestHarness.RegisterAsync(_factory, "strategy-buyer")).Client, listing);
        var start = Assert.Single(await SideRowsAsync(_factory, owner.Sub, negotiation));

        Assert.Equal(1, await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"Artifacts\" WHERE \"Id\" = {0}", listing)));

        Assert.Equal((start.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));
        await UnmarkAsync(_factory, negotiation);
        Assert.Equal((start.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));
        using (var detach = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        // T63f (T63-28): the detach gives the seller its default copy (no listing row needed: the
        // type is the negotiation's own intent); with none, written to the store, none applies.
        var given = Assert.Single(await SideRowsAsync(_factory, owner.Sub, negotiation), r => r.DetachedAt is null);
        Assert.Equal((given.Id, StrategyTargetKind.Negotiation), Of(await ResolveAsync(negotiation, owner.Sub)));
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        Assert.Null(await ResolveAsync(negotiation, owner.Sub));
    }

    // One statement, on a marked and an unmarked negotiation alike, naming only the copies, the
    // negotiations and the listings, with the listing left-joined.
    [Fact]
    public async Task T62_09_TheResolverSendsOneStatement_WithTheListingLeftJoined()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        var old = await UnmarkedOtherAsync(listing);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var log = new CommandLog();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(log))));

        foreach (var id in new[] { negotiation, old })
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            await db.Database.OpenConnectionAsync();
            log.Commands.Clear();

            await scope.ServiceProvider.GetRequiredService<IStrategyResolver>().ForSideAsync(id, owner.Sub);

            var sql = Assert.Single(log.Commands);
            Assert.Matches(new Regex("LEFT JOIN\\s+\"Artifacts\"", RegexOptions.IgnoreCase), sql);
            Assert.Contains("\"StrategyCopiedAtStart\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Strategies\"", sql, StringComparison.Ordinal);
        }
    }

    private static (Guid, StrategyTargetKind) Of(AppliedStrategy? applied)
    {
        Assert.NotNull(applied);
        return (applied.Copy.Id, applied.From);
    }

    // ---- T21-16: the operator's owner move detaches the old owner's listing copy ---------------

    [Fact]
    public async Task T21_16_TheOwnerMove_DetachesTheOldOwnersListingCopy_OwnerMoved_ItNeverAppliesAgain()
    {
        var (owner, buyer, listing, closed) = await UnmarkedNegotiationAsync();
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        var original = await CreateIdAsync(owner.Client, ListingOriginal);
        var copy = await AttachOkAsync(owner.Client, OnListing(listing), original);
        // A negotiation that ended does not stop the move; its old owner is still a party to it.
        using (var close = await buyer.Client.PostAsync($"/negotiations/{closed}/close", null))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        AssertApplies(await AppliesAsync(owner.Client, closed), IdOf(copy), "listing");
        var audits = await ReadAsync(_factory, db => db.AdminAuditLog.CountAsync());

        using (var move = await NegotiationDealHelper.OwnerMoveAsync(_factory, listing, newOwner.Sub, session))
        {
            var text = await move.Content.ReadAsStringAsync();
            Assert.True(move.StatusCode == HttpStatusCode.OK, $"{(int)move.StatusCode}: {text}");
            Assert.Equal(newOwner.Sub, JsonDocument.Parse(text).RootElement.GetProperty("ownerParticipantId").GetString());
        }

        // One audit row, as built; the copy's row detached with its reason, its content kept.
        Assert.Equal(audits + 1, await ReadAsync(_factory, db => db.AdminAuditLog.CountAsync()));
        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((IdOf(copy), AttachedStrategy.ReasonOwnerMoved, "TEST on the listing"), (row.Id, row.DetachReason, row.Name));
        Assert.NotNull(row.DetachedAt);
        Assert.True(row.DetachedAt >= row.AttachedAt);
        Assert.Equal(0, (await GetAsync(owner.Client, original)).GetProperty("copies").GetArrayLength());
        Assert.Null(await ResolveAsync(closed, owner.Sub));
        Assert.Equal(JsonValueKind.Null, (await AppliesAsync(owner.Client, closed)).ValueKind);

        // The listing back with its old owner: the detached copy does not apply again.
        using (var back = await NegotiationDealHelper.OwnerMoveAsync(_factory, listing, owner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Null(await ResolveAsync(closed, owner.Sub));
        Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal(JsonValueKind.Null, CopyIn(await ReadTargetAsync(owner.Client, OnListing(listing))).ValueKind);
    }

    // A move that is refused (a live negotiation), and an edit naming the current owner, detach
    // nothing; neither does a move of a listing that has no copy touch another listing's copy.
    [Fact]
    public async Task T21_16_ARefusedMove_OrTheCurrentOwnerNamed_DetachesNothing()
    {
        var (owner, _, listing, _) = await NegotiationAsync();
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        var original = await CreateIdAsync(owner.Client, ListingOriginal);
        await AttachOkAsync(owner.Client, OnListing(listing), original);
        var kept = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Kept here"));
        await AttachOkAsync(owner.Client, OnListing(kept), original);
        var moved = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Moved away"));
        var before = (await CopyRowsAsync(_factory, owner.Sub)).Select(RowOf).ToList();

        using (var refused = await NegotiationDealHelper.OwnerMoveAsync(_factory, listing, newOwner.Sub, session))
            await NegotiationDealHelper.AssertOwnerMoveRefusedAsync(refused, NegotiationDealHelper.OwnerMoveOneLive);
        // Naming the current owner moves nothing (with a name, so the edit has a change to save).
        using (var same = await ListingTestHarness.AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{kept}", session,
                   JsonSerializer.Serialize(new { ownerParticipantId = owner.Sub, name = "Still its owner" }),
                   await ListingTestHarness.AdminETagAsync(_factory, session, kept)))
            Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        using (var other = await NegotiationDealHelper.OwnerMoveAsync(_factory, moved, newOwner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, other.StatusCode);

        Assert.Equal(before, (await CopyRowsAsync(_factory, owner.Sub)).Select(RowOf).ToList());
        Assert.Equal(2, (await GetAsync(owner.Client, original)).GetProperty("copies").GetArrayLength());
    }

    // Correctness review C3 (task document 5.4): a move that fails after its detach (here a
    // collision forced once the rows are claimed and the copy detached, before the save) is
    // rolled back whole: 409, the listing still the old owner's, the copy row unchanged and live.
    [Fact]
    public async Task T21_16_AMoveThatFailsAfterItsDetach_IsRolledBack_409_TheCopyUnchangedAndLive()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));
        var etag = await ListingTestHarness.AdminETagAsync(_factory, session, listing);
        // The hook runs inside the move's transaction once its body has run, the detach included.
        // It reads the copy row on the move's own context, so inside that transaction: the row is
        // detached there (owner-moved) before the collision, so the rollback below undoes a detach
        // that was made, not one the move never reached.
        AttachedStrategy? inTheMove = null;
        await using var host = NegotiationDealHelper.WithAdminAfterClaim(_factory, async db =>
        {
            inTheMove = await db.AttachedStrategies.AsNoTracking()
                .SingleAsync(a => a.OwnerParticipantId == owner.Sub && a.TargetId == listing);
            throw new DbUpdateConcurrencyException("A collision forced after the detach.");
        });

        using (var move = await ListingTestHarness.AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                   JsonSerializer.Serialize(new { ownerParticipantId = newOwner.Sub }), etag))
            Assert.Equal(HttpStatusCode.Conflict, move.StatusCode);

        Assert.NotNull(inTheMove);
        Assert.NotNull(inTheMove.DetachedAt);
        Assert.Equal(AttachedStrategy.ReasonOwnerMoved, inTheMove.DetachReason);
        Assert.Equal(owner.Sub, (await ListingTestHarness.ListingAsync(_factory, listing)).OwnerParticipantId);
        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal(before, RowOf(row));
        Assert.Null(row.DetachedAt);
    }

    // Spec review N3: a move sent with an edit token that another console write made stale is 409
    // and detaches nothing.
    [Fact]
    public async Task T21_16_AMoveWithAStaleEditToken_409_DetachesNothing()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, ListingOriginal));
        var stale = await ListingTestHarness.AdminETagAsync(_factory, session, listing);
        using (var rename = await ListingTestHarness.AdminRenameAsync(_factory, session, listing, "Renamed first", stale))
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));

        using (var move = await ListingTestHarness.AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                   JsonSerializer.Serialize(new { ownerParticipantId = newOwner.Sub }), stale))
            Assert.Equal(HttpStatusCode.Conflict, move.StatusCode);

        Assert.Equal(owner.Sub, (await ListingTestHarness.ListingAsync(_factory, listing)).OwnerParticipantId);
        Assert.Equal(before, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));
    }

    /// <summary>Every statement EF sends through the contexts it is added to, as text.</summary>
    private sealed class CommandLog : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Commands { get; } = new();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Commands.Enqueue(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}

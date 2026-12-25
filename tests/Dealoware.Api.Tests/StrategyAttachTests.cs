using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Speed;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21b (E5.2, question 3, task document 2.4, 2.7, 2.8, 3.1 to 3.4): attaching a copy of an
/// original to a listing or to one side of a negotiation, and detaching it, on both databases
/// (the PostgreSQL CI job runs this class by name). T21-10 to T21-13, the attach and detach part
/// of T21-18, and T21-29. T63b: T63-23's attach rule (a default copy is never an unchanged copy).
/// </summary>
[Collection("WebAppTests")]
public class StrategyAttachTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyAttachTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    /// <summary>
    /// An original with every guardrail set, made through the real call. T62 (T62-24): but the end
    /// time, a parameter asked at the attach; the helpers give it "no limit" (its dates are
    /// T62-26's, in StrategyParameterTests).
    /// </summary>
    private const string Full = """
        {
          "name": "TEST bikes",
          "strategyBody": "Open at the asking price.",
          "guardrails": {
            "lowestValue": 80, "highestValue": 120.5, "currency": "usd", "maxRounds": 6,
            "acceptNeedsOwner": false,
            "acceptedTerms": ["Pick-up only", "Cash on collection"], "stricterAfterDeal": true
          }
        }
        """;

    /// <summary>An owner's listing and a buyer's negotiation on it: the owner is party B.</summary>
    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Listing, Guid Negotiation)> NegotiationAsync()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        return (owner, buyer, listing, negotiation);
    }

    /// <summary>Asserts a copy equals its original as answered, at version <paramref name="version"/>, never edited.</summary>
    private static void AssertFreshCopyOf(JsonElement copy, JsonElement original, uint version)
    {
        Assert.Equal(
            ["copyId", "name", "strategyBody", "includesStrategyBody", "version", "attachedAt", "updatedAt", "copiedFrom", "guardrails"],
            copy.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(ContentOf(original), ContentOf(copy));
        Assert.True(copy.GetProperty("includesStrategyBody").GetBoolean());
        Assert.Equal(version, copy.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("updatedAt").ValueKind);
        var from = copy.GetProperty("copiedFrom");
        // T62 (task document 3.2): listingCopyId, null on a copy made by attaching.
        // T63d (T63-28): copiedFrom gains default, null on a copy that is not a default copy.
        Assert.Equal(["strategyId", "version", "state", "listingCopyId", "default"], from.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, from.GetProperty("listingCopyId").ValueKind);
        Assert.Equal(JsonValueKind.Null, from.GetProperty("default").ValueKind);
        Assert.Equal(original.GetProperty("id").GetGuid(), from.GetProperty("strategyId").GetGuid());
        Assert.Equal(original.GetProperty("version").GetUInt32(), from.GetProperty("version").GetUInt32());
        Assert.Equal("same", from.GetProperty("state").GetString());
    }

    // ---- T21-10 -------------------------------------------------------------------------------

    [Theory]
    [InlineData(ListingStatus.Active)]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    public async Task T21_10_AttachToOwnListing_EachLiveStatus_ACopyEqualToTheOriginal_ShownByGetAndInTheOriginalsCopies(ListingStatus status)
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        if (status != ListingStatus.Active)
            await ListingTestHarness.SetStatusAsync(_factory, listing, status);
        var original = await CreateAsync(owner.Client, Full);
        var id = original.GetProperty("id").GetGuid();

        JsonElement copy;
        using (var put = await AttachAsync(owner.Client, OnListing(listing), id))
        {
            var answer = await JsonOfAsync(put, HttpStatusCode.OK);
            Assert.Equal(["listingId", "copy"], answer.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(listing, answer.GetProperty("listingId").GetGuid());
            copy = answer.GetProperty("copy");
        }

        AssertFreshCopyOf(copy, original, 0);
        Assert.Equal("USD", copy.GetProperty("guardrails").GetProperty("currency").GetString());
        var read = await ReadTargetAsync(owner.Client, OnListing(listing));
        Assert.Equal(copy.GetRawText(), read.GetProperty("copy").GetRawText());

        // The original lists it, by itself and in the list.
        var copyId = copy.GetProperty("copyId").GetGuid();
        foreach (var answer in new[] { await GetAsync(owner.Client, id), await OneOfListAsync(owner.Client, id) })
        {
            var link = Assert.Single(answer.GetProperty("copies").EnumerateArray());
            // T62 (task document 3.5): listingCopyId, null on a copy made by attaching.
            Assert.Equal(["copyId", "listingId", "attachedAt", "updatedAt", "listingCopyId"], link.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(JsonValueKind.Null, link.GetProperty("listingCopyId").ValueKind);
            Assert.Equal(copyId, link.GetProperty("copyId").GetGuid());
            Assert.Equal(listing, link.GetProperty("listingId").GetGuid());
            Assert.Equal(copy.GetProperty("attachedAt").GetDateTimeOffset(), link.GetProperty("attachedAt").GetDateTimeOffset());
            Assert.Equal(JsonValueKind.Null, link.GetProperty("updatedAt").ValueKind);
        }

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((StrategyTargetKind.Listing, id, 0u, (DateTimeOffset?)null), (row.TargetKind, row.SourceStrategyId, row.Version, row.DetachedAt));
        // Attaching is not an edit of the original.
        Assert.Equal(0u, (await StoredAsync(_factory, id))!.Version);
        Assert.Equal(status, (await ListingTestHarness.ListingAsync(_factory, listing)).StoredStatus);
    }

    [Fact]
    public async Task T21_10_TheSameUnchangedOriginalAgain_200_TheSameCopy_NoNewRow()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await CreateIdAsync(owner.Client, Full);

        var first = await AttachOkAsync(owner.Client, OnListing(listing), id);
        var again = await AttachOkAsync(owner.Client, OnListing(listing), id);

        Assert.Equal(first.GetRawText(), again.GetRawText());
        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Null(row.DetachedAt);
    }

    [Fact]
    public async Task T21_10_AfterTheCopyIsEdited_TheSameOriginalAgain_ANewCopyWithTheOriginalsContent_TheEditedOneReplaced()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var original = await CreateAsync(owner.Client, Full);
        var id = original.GetProperty("id").GetGuid();
        var first = await AttachOkAsync(owner.Client, OnListing(listing), id);
        var edited = await EditCopyOkAsync(owner.Client, OnListing(listing), """{"name":"Edited here","guardrails":{"maxRounds":2}}""");
        Assert.Equal(1u, edited.GetProperty("version").GetUInt32());

        var again = await AttachOkAsync(owner.Client, OnListing(listing), id);

        AssertFreshCopyOf(again, original, 2);
        Assert.NotEqual(first.GetProperty("copyId").GetGuid(), again.GetProperty("copyId").GetGuid());
        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal(2, rows.Count);
        Assert.Equal(("Edited here", 2, AttachedStrategy.ReasonReplaced), (rows[0].Name, rows[0].MaxRounds!.Value, rows[0].DetachReason));
        Assert.NotNull(rows[0].DetachedAt);
        Assert.Equal(("TEST bikes", (string?)null), (rows[1].Name, rows[1].DetachReason));
    }

    [Fact]
    public async Task T21_10_AfterTheOriginalIsEdited_AttachingAgain_ANewCopyWithTheNewContent_TheOldOneReplaced()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await CreateIdAsync(owner.Client, Full);
        var first = await AttachOkAsync(owner.Client, OnListing(listing), id);
        using (var patch = await PatchAsync(owner.Client, id, """{"strategyBody":"Hold firm.","guardrails":{"maxRounds":9}}"""))
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        var editedOriginal = await GetAsync(owner.Client, id);

        var again = await AttachOkAsync(owner.Client, OnListing(listing), id);

        AssertFreshCopyOf(again, editedOriginal, 1);
        Assert.Equal(1u, again.GetProperty("copiedFrom").GetProperty("version").GetUInt32());
        Assert.Equal("Hold firm.", again.GetProperty("strategyBody").GetString());
        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal([first.GetProperty("copyId").GetGuid(), again.GetProperty("copyId").GetGuid()], rows.Select(r => r.Id).ToArray());
        Assert.Equal(AttachedStrategy.ReasonReplaced, rows[0].DetachReason);
        Assert.Equal("Open at the asking price.", rows[0].StrategyBody);
    }

    [Fact]
    public async Task T21_10_WithAnotherOriginal_TheFirstReplaced_OneLive_TheFirstOriginalListsNoCopy()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var firstId = await CreateIdAsync(owner.Client, Full);
        var other = await CreateAsync(owner.Client, """{"name":"TEST other","guardrails":{"currency":"EUR"}}""");
        await AttachOkAsync(owner.Client, OnListing(listing), firstId);

        var second = await AttachOkAsync(owner.Client, OnListing(listing), other.GetProperty("id").GetGuid());

        AssertFreshCopyOf(second, other, 1);
        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal([AttachedStrategy.ReasonReplaced, null], rows.Select(r => r.DetachReason).ToArray());
        Assert.Single(rows, r => r.DetachedAt is null);
        Assert.Equal(0, (await GetAsync(owner.Client, firstId)).GetProperty("copies").GetArrayLength());
        Assert.Single((await GetAsync(owner.Client, other.GetProperty("id").GetGuid())).GetProperty("copies").EnumerateArray());
    }

    // Point C: copies do not count toward the 100 originals.
    [Fact]
    public async Task T21_10_AParticipantWith100Originals_StillAttachesCopiesToFiveListingsAndTwoNegotiations()
    {
        var owner = await PartyAsync();
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 1);
        var id = await CreateIdAsync(owner.Client, Full);
        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));

        var targets = new List<string>();
        for (var i = 0; i < 5; i++)
            targets.Add(OnListing(await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body($"Item {i}"))));
        var listing = Guid.Parse(targets[0].Split('/')[2]);
        for (var i = 0; i < 2; i++)
            targets.Add(OnNegotiation(await NegotiationStartHelper.StartIdAsync((await PartyAsync("strategy-buyer")).Client, listing)));

        foreach (var target in targets)
            await AttachOkAsync(owner.Client, target, id);

        Assert.Equal(7, (await CopyRowsAsync(_factory, owner.Sub)).Count(r => r.DetachedAt is null));
        Assert.Equal(7, (await GetAsync(owner.Client, id)).GetProperty("copies").GetArrayLength());
        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
        using var create = await PostAsync(owner.Client, """{"name":"The 101st"}""");
        await AssertErrorAsync(create, HttpStatusCode.Conflict, StrategyEndpoints.TooMany);
    }

    // ---- T21-11 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_11_AnothersRemovedOrUnknownListing_404NoBody_Completed409_NothingStored()
    {
        var owner = await PartyAsync();
        var stranger = await PartyAsync("strategy-stranger");
        var id = await CreateIdAsync(owner.Client, Full);
        var strangersListing = await ListingTestHarness.CreateIdAsync(stranger.Client);
        var removed = await ListingTestHarness.CreateIdAsync(owner.Client);
        await ListingTestHarness.SetRemovedAsync(_factory, removed);
        var completed = await ListingTestHarness.CreateIdAsync(owner.Client);
        await ListingTestHarness.SetStatusAsync(_factory, completed, ListingStatus.Completed);

        foreach (var listing in new[] { strangersListing, removed, Guid.NewGuid() })
        {
            using (var put = await AttachAsync(owner.Client, OnListing(listing), id))
                await AssertBare404Async(put);
            using (var get = await owner.Client.GetAsync(OnListing(listing)))
                await AssertBare404Async(get);
            using (var patch = await EditCopyAsync(owner.Client, OnListing(listing), """{"name":"x"}"""))
                await AssertBare404Async(patch);
        }

        using (var put = await AttachAsync(owner.Client, OnListing(completed), id))
            await AssertErrorAsync(put, HttpStatusCode.Conflict, StrategyCopyEndpoints.ListingCompleted);
        // A Completed listing can still be read: nothing is attached.
        Assert.Equal(JsonValueKind.Null, (await ReadTargetAsync(owner.Client, OnListing(completed))).GetProperty("copy").ValueKind);

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
        Assert.Empty(await CopyRowsAsync(_factory, stranger.Sub));
    }

    [Fact]
    public async Task T21_11_AnothersOrADeletedOriginal_404StrategyNotFound_AlsoWhenTheTargetIsRefusedToo()
    {
        var owner = await PartyAsync();
        var stranger = await PartyAsync("strategy-stranger");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var strangersOriginal = await CreateIdAsync(stranger.Client);
        var deleted = await CreateIdAsync(owner.Client);
        using (var delete = await owner.Client.DeleteAsync($"/strategies/{deleted}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        foreach (var original in new[] { strangersOriginal, deleted, Guid.NewGuid() })
        {
            using var put = await AttachAsync(owner.Client, OnListing(listing), original);
            await AssertErrorAsync(put, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
        }

        // Both refused: the original's row is taken first, so the strategy's answer (task document 3.4).
        var strangersListing = await ListingTestHarness.CreateIdAsync(stranger.Client);
        using (var both = await AttachAsync(owner.Client, OnListing(strangersListing), strangersOriginal))
            await AssertErrorAsync(both, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);

        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"strategyId":null}""")]
    [InlineData("""{"strategyId":""}""")]
    [InlineData("""{"strategyId":"not-an-id"}""")]
    public async Task T21_11_AStrategyIdMissingOrNotAGuid_Is400_WithItsFault(string body)
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);

        using var put = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing), body);

        Assert.Equal([StrategyCopyEndpoints.StrategyIdFault], await FaultsOfAsync(put));
        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
    }

    // A PUT with no body at all is refused by the framework before the route runs (400, not the
    // listed fault, which `{}` gets); nothing is stored.
    [Fact]
    public async Task T21_11_APutWithNoBody_Is400FromTheFramework_NothingStored()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);

        using var put = await SendAsync(owner.Client, HttpMethod.Put, OnListing(listing));

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.DoesNotContain(StrategyCopyEndpoints.StrategyIdFault, await put.Content.ReadAsStringAsync());
        Assert.Empty(await CopyRowsAsync(_factory, owner.Sub));
    }

    // ---- T21-12 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_12_EachParty_OpenAndPaused_200_TheTwoSidesCopiesIndependent_NoColumnOfTheNegotiationOrListingChanges()
    {
        var (owner, buyer, listing, negotiation) = await NegotiationAsync();
        var ownersOriginal = await CreateAsync(owner.Client, Full);
        var buyersOriginal = await CreateAsync(buyer.Client, """{"name":"TEST buyer's","strategyBody":"Start low.","guardrails":{"highestValue":90,"currency":"USD"}}""");

        foreach (var status in new[] { NegotiationStatus.Open, NegotiationStatus.Paused })
        {
            if (status == NegotiationStatus.Paused)
                await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
            var before = await NegotiationDealHelper.SnapshotAsync(_factory, listing);

            JsonElement ownersCopy;
            using (var put = await AttachAsync(owner.Client, OnNegotiation(negotiation), ownersOriginal.GetProperty("id").GetGuid()))
            {
                var answer = await JsonOfAsync(put, HttpStatusCode.OK);
                // T21c: the caller's attached copy, and which copy applies to its side: that one.
                Assert.Equal(["negotiationId", "attached", "applies"], answer.EnumerateObject().Select(p => p.Name).ToArray());
                Assert.Equal(negotiation, answer.GetProperty("negotiationId").GetGuid());
                ownersCopy = answer.GetProperty("attached");
                Assert.Equal(ownersCopy.GetProperty("copyId").GetGuid(), answer.GetProperty("applies").GetProperty("copyId").GetGuid());
                Assert.Equal("negotiation", answer.GetProperty("applies").GetProperty("from").GetString());
            }

            var buyersCopy = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), buyersOriginal.GetProperty("id").GetGuid());
            // A side's copies on a target never repeat a version. T63f (T63-28): the start gave each
            // side its default copy (version 0), so the first attach is version 1; the detach at
            // the end of the Open pass gave the default again (version 2), so the second is 3.
            var version = status == NegotiationStatus.Open ? 1u : 3u;
            AssertFreshCopyOf(ownersCopy, ownersOriginal, version);
            AssertFreshCopyOf(buyersCopy, buyersOriginal, version);

            // Each party reads only its own side: nothing of the other's copy is in the answer.
            var ownersRead = await ReadTargetAsync(owner.Client, OnNegotiation(negotiation));
            var buyersRead = await ReadTargetAsync(buyer.Client, OnNegotiation(negotiation));
            Assert.Equal(ownersCopy.GetRawText(), ownersRead.GetProperty("attached").GetRawText());
            Assert.Equal(buyersCopy.GetRawText(), buyersRead.GetProperty("attached").GetRawText());
            foreach (var secret in new[] { buyersCopy.GetProperty("copyId").GetGuid().ToString(), buyersOriginal.GetProperty("id").GetGuid().ToString(), "Start low.", "TEST buyer's", buyer.Sub })
                Assert.DoesNotContain(secret, ownersRead.GetRawText(), StringComparison.OrdinalIgnoreCase);
            foreach (var secret in new[] { ownersCopy.GetProperty("copyId").GetGuid().ToString(), ownersOriginal.GetProperty("id").GetGuid().ToString(), "Open at the asking price.", "TEST bikes", owner.Sub })
                Assert.DoesNotContain(secret, buyersRead.GetRawText(), StringComparison.OrdinalIgnoreCase);

            // Attaching changes no column of the negotiation or the listing (E3.11, E1.2).
            Assert.Equal(before, await NegotiationDealHelper.SnapshotAsync(_factory, listing));
            Assert.Equal(status, (await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation))).Status);

            // Detached again for the next status, so each attach makes a fresh copy.
            using (var d1 = await DetachAsync(owner.Client, OnNegotiation(negotiation)))
                Assert.Equal(HttpStatusCode.NoContent, d1.StatusCode);
            using (var d2 = await DetachAsync(buyer.Client, OnNegotiation(negotiation)))
                Assert.Equal(HttpStatusCode.NoContent, d2.StatusCode);
        }
    }

    [Theory]
    [InlineData(NegotiationStatus.Agreed)]
    [InlineData(NegotiationStatus.Closed)]
    [InlineData(NegotiationStatus.Expired)]
    public async Task T21_12_AnEndedNegotiation_409_ANonParty_404(NegotiationStatus status)
    {
        var (owner, buyer, _, negotiation) = await NegotiationAsync();
        var stranger = await PartyAsync("strategy-stranger");
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, status);

        foreach (var party in new[] { owner, buyer })
        {
            using var put = await AttachAsync(party.Client, OnNegotiation(negotiation), await CreateIdAsync(party.Client));
            await AssertErrorAsync(put, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
        }

        using (var put = await AttachAsync(stranger.Client, OnNegotiation(negotiation), await CreateIdAsync(stranger.Client)))
            await AssertBare404Async(put);
        using (var get = await stranger.Client.GetAsync(OnNegotiation(negotiation)))
            await AssertBare404Async(get);
        using (var unknown = await AttachAsync(owner.Client, OnNegotiation(Guid.NewGuid()), await CreateIdAsync(owner.Client)))
            await AssertBare404Async(unknown);

        // T63f (T63-28): each party holds only the default copy its start gave.
        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
        await AssertOnlyTheStartDefaultAsync(_factory, buyer.Sub, negotiation);
        Assert.Empty(await CopyRowsAsync(_factory, stranger.Sub));
    }

    // A negotiation the operator soft-deleted is not found for an attach, an edit or a read (404,
    // no body); the copy attached before stays as it was. Another's original on a negotiation that
    // is refused too gets the strategy's answer: the original's row is taken first (task document 3.4).
    [Fact]
    public async Task T21_12_ASoftDeletedNegotiation_PutPatchAndGet_404NoBody_AndBothRefused_StrategyNotFound()
    {
        var (owner, buyer, _, negotiation) = await NegotiationAsync();
        var path = OnNegotiation(negotiation);
        var id = await CreateIdAsync(buyer.Client);
        await AttachOkAsync(buyer.Client, path, id);
        // T63f (T63-28): the attach replaced the start's default copy; the one live row is the attach's.
        var before = RowOf(Assert.Single((await CopyRowsAsync(_factory, buyer.Sub)).Where(r => r.DetachedAt is null)));
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));

        using (var put = await AttachAsync(buyer.Client, path, await CreateIdAsync(buyer.Client)))
            await AssertBare404Async(put);
        using (var patch = await EditCopyAsync(buyer.Client, path, """{"name":"x","version":0}"""))
            await AssertBare404Async(patch);
        using (var get = await buyer.Client.GetAsync(path))
            await AssertBare404Async(get);
        Assert.Equal(before, RowOf(Assert.Single((await CopyRowsAsync(_factory, buyer.Sub)).Where(r => r.DetachedAt is null))));

        // Both refused: another's original on a negotiation the caller is not a party to, and
        // another's original on the soft-deleted negotiation.
        var stranger = await PartyAsync("strategy-stranger");
        var (_, _, _, others) = await NegotiationAsync();
        using (var both = await AttachAsync(stranger.Client, OnNegotiation(others), id))
            await AssertErrorAsync(both, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
        using (var deleted = await AttachAsync(owner.Client, path, id))
            await AssertErrorAsync(deleted, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
        Assert.Empty(await CopyRowsAsync(_factory, stranger.Sub));
        await AssertOnlyTheStartDefaultAsync(_factory, owner.Sub, negotiation);
    }

    // Past its end time but not yet marked Expired (the clock moved): the negotiation counts as
    // Expired, as the accept's own write does; its stored row is left as it is.
    [Theory]
    [InlineData(NegotiationStatus.Open)]
    [InlineData(NegotiationStatus.Paused)]
    public async Task T21_12_OpenOrPausedPastItsEndTime_409_TheStoredRowUnchanged(NegotiationStatus status)
    {
        await using var host = new SpeedWebApplicationFactory();
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var buyer = await SpeedTestSupport.RegisterAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, endsAt: host.Clock.GetUtcNow().AddHours(1));
        if (status == NegotiationStatus.Paused)
            await NegotiationDealHelper.SetNegotiationStatusAsync(host, negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        var id = await CreateIdAsync(buyer.Client);
        var before = await NegotiationDealHelper.SnapshotAsync(host, listing);

        host.Clock.Move(TimeSpan.FromHours(2));

        using (var put = await AttachAsync(buyer.Client, OnNegotiation(negotiation), id))
            await AssertErrorAsync(put, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
        Assert.Equal(before, await NegotiationDealHelper.SnapshotAsync(host, listing));
        Assert.Equal(status, (await host.ReadAsync(db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation))).Status);
        await AssertOnlyTheStartDefaultAsync(host, buyer.Sub, negotiation);
    }

    // ---- T21-13 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_13_Detach_204_DetachedAtAndReasonSet_Again204_OnAListingAndANegotiation()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        var id = await CreateIdAsync(owner.Client, Full);

        foreach (var target in new[] { listing, negotiation })
        {
            var path = target == listing ? OnListing(listing) : OnNegotiation(negotiation);
            var copy = await AttachOkAsync(owner.Client, path, id);

            using (var detach = await DetachAsync(owner.Client, path))
            {
                Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
                Assert.Equal(string.Empty, await detach.Content.ReadAsStringAsync());
            }

            // T63f (T63-28): on the negotiation the side also holds the start's default copy (version
            // 0, replaced by the attach) and the default copy the detach gave (2.12, version 2).
            var rows = await SideRowsAsync(_factory, owner.Sub, target);
            var row = rows.Single(r => r.DefaultKind == StrategyDefaultKind.None);
            Assert.Equal(copy.GetProperty("copyId").GetGuid(), row.Id);
            Assert.NotNull(row.DetachedAt);
            Assert.Equal(AttachedStrategy.ReasonDetached, row.DetachReason);
            var detachedRow = RowOf(row);
            if (target == listing)
            {
                Assert.Single(rows);
                Assert.Equal(JsonValueKind.Null, CopyIn(await ReadTargetAsync(owner.Client, path)).ValueKind);
            }
            else
            {
                Assert.Equal([0u, 1u, 2u], rows.Select(r => r.Version).ToArray());
                var given = rows[2];
                Assert.Equal((StrategyDefaultKind.Platform, (DateTimeOffset?)null), (given.DefaultKind, given.DetachedAt));
                Assert.Equal(given.Id, CopyIn(await ReadTargetAsync(owner.Client, path)).GetProperty("copyId").GetGuid());
            }

            // Again: still 204, and the detached row is not written again. On the listing nothing
            // was attached; on the negotiation the default copy is detached and given again (2.12).
            using (var again = await DetachAsync(owner.Client, path))
                Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
            var after = await SideRowsAsync(_factory, owner.Sub, target);
            Assert.Equal(detachedRow, RowOf(after.Single(r => r.Id == row.Id)));
            Assert.Equal(target == listing ? 1 : 4, after.Count);
        }

        Assert.Equal(0, (await GetAsync(owner.Client, id)).GetProperty("copies").GetArrayLength());
    }

    [Fact]
    public async Task T21_13_OnAnEndedNegotiation_ANegotiationTheOperatorDeleted_AndARemovedListing_204()
    {
        var (owner, buyer, listing, negotiation) = await NegotiationAsync();
        var (_, partyOfClosed, _, closed) = await NegotiationAsync();
        var id = await CreateIdAsync(owner.Client);
        var closedId = await CreateIdAsync(partyOfClosed.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), id);
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client));
        await AttachOkAsync(partyOfClosed.Client, OnNegotiation(closed), closedId);

        await ListingTestHarness.SetRemovedAsync(_factory, listing);
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, closed, NegotiationStatus.Closed);

        foreach (var (party, path, target) in new[]
                 {
                     (owner, OnListing(listing), listing),
                     (buyer, OnNegotiation(negotiation), negotiation),
                     (partyOfClosed, OnNegotiation(closed), closed),
                 })
        {
            using var detach = await DetachAsync(party.Client, path);
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
            // T63f (T63-28): on a negotiation the attach replaced the start's default copy; the
            // detach of an ended or deleted one gives none (2.12): no row of the side is live.
            var rows = await SideRowsAsync(_factory, party.Sub, target);
            var row = rows.Single(r => r.DefaultKind == StrategyDefaultKind.None);
            Assert.Equal(AttachedStrategy.ReasonDetached, row.DetachReason);
            Assert.DoesNotContain(rows, r => r.DetachedAt is null);
            Assert.Equal(target == listing ? 1 : 2, rows.Count);
        }

        // The removed listing and the deleted negotiation are not found for a read.
        using (var get = await owner.Client.GetAsync(OnListing(listing)))
            await AssertBare404Async(get);
        using (var get = await buyer.Client.GetAsync(OnNegotiation(negotiation)))
            await AssertBare404Async(get);
    }

    [Fact]
    public async Task T21_13_ANonOwnerOrNonParty_404NoBody_TheCopyStaysLive()
    {
        var (owner, buyer, listing, negotiation) = await NegotiationAsync();
        var stranger = await PartyAsync("strategy-stranger");
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client));
        await AttachOkAsync(owner.Client, OnNegotiation(negotiation), await CreateIdAsync(owner.Client));

        // The buyer is a party to the negotiation but does not own the listing.
        foreach (var (party, path) in new[] { (buyer, OnListing(listing)), (stranger, OnListing(listing)), (stranger, OnNegotiation(negotiation)) })
        {
            using var detach = await DetachAsync(party.Client, path);
            await AssertBare404Async(detach);
        }

        Assert.Equal(2, (await CopyRowsAsync(_factory, owner.Sub)).Count(r => r.DetachedAt is null));
        // The buyer's own detach on the negotiation touches its own side only: nothing there.
        using (var own = await DetachAsync(buyer.Client, OnNegotiation(negotiation)))
            Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.Equal(2, (await CopyRowsAsync(_factory, owner.Sub)).Count(r => r.DetachedAt is null));
    }

    // ---- T21-18, attach and detach: the policy is asked for Write before each write -----------

    [Fact]
    public async Task T21_18_APolicyThatDeniesWritingAttachments_MakesAttachEditAndDetachChangeNothing_404NoBody()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        var id = await CreateIdAsync(owner.Client, Full);
        await AttachOkAsync(owner.Client, OnListing(listing), id);
        var other = await CreateIdAsync(owner.Client);
        var rowsBefore = (await CopyRowsAsync(_factory, owner.Sub)).Select(RowOf).ToList();
        await using var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, FieldClass.StrategyAttachment));
        using var client = ListingTestHarness.ClientOf(host, owner);

        foreach (var path in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            using (var put = await AttachAsync(client, path, other))
                await AssertBare404Async(put);
            using (var patch = await EditCopyAsync(client, path, """{"name":"Changed"}"""))
                await AssertBare404Async(patch);
            using (var delete = await DetachAsync(client, path))
                await AssertBare404Async(delete);
        }

        Assert.Equal(rowsBefore, (await CopyRowsAsync(_factory, owner.Sub)).Select(RowOf).ToList());
        // Reading is not a write: the same host still answers the owner's read.
        Assert.Equal("TEST bikes", (await ReadTargetAsync(client, OnListing(listing))).GetProperty("copy").GetProperty("name").GetString());
    }

    [Fact]
    public async Task T21_18_APolicyThatDeniesReading_LeavesTheCopyOrItsPartsOutOfTheAnswer()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await CreateIdAsync(owner.Client, Full);
        await AttachOkAsync(owner.Client, OnListing(listing), id);

        await using (var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyGuardrails, FieldClass.StrategyBody)))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            var copy = (await ReadTargetAsync(client, OnListing(listing))).GetProperty("copy");
            Assert.Equal("TEST bikes", copy.GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Null, copy.GetProperty("guardrails").ValueKind);
            Assert.Equal(JsonValueKind.Null, copy.GetProperty("strategyBody").ValueKind);
            Assert.False(copy.GetProperty("includesStrategyBody").GetBoolean());
            Assert.DoesNotContain("Pick-up only", copy.GetRawText(), StringComparison.Ordinal);
        }

        await using (var host = WithPolicy(new DenyingPolicy(new FieldPolicy(), FieldAction.Read, FieldClass.StrategyAttachment)))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            var read = await ReadTargetAsync(client, OnListing(listing));
            Assert.Equal(JsonValueKind.Null, read.GetProperty("copy").ValueKind);
            Assert.Equal(JsonValueKind.Null, (await GetAsync(client, id)).GetProperty("copies").ValueKind);
        }
    }

    [Fact]
    public async Task T21_18_WithTheRealPolicy_AFullBotKey_IsAllowedEveryCopyWrite()
    {
        var (owner, buyer, listing, negotiation) = await NegotiationAsync();
        var key = await PlatformTestSupport.StoredBotKeyAsync(_factory, owner.Sub, "full");
        using var bot = _factory.CreateClient();
        bot.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");
        var id = await CreateIdAsync(bot, Full);

        foreach (var path in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            var attached = await AttachOkAsync(bot, path, id);
            Assert.Equal(id, attached.GetProperty("copiedFrom").GetProperty("strategyId").GetGuid());
            // T63f (T63-28): on the negotiation the attach follows the start's default copy, version 1.
            var version = attached.GetProperty("version").GetUInt32();
            Assert.Equal(path == OnListing(listing) ? 0u : 1u, version);
            Assert.Equal("By the bot", (await EditCopyOkAsync(bot, path, $$"""{"name":"By the bot","version":{{version}}}""")).GetProperty("name").GetString());
            // The owner's key sees the same copy: the bot acted as its owner.
            Assert.Equal("By the bot", CopyIn(await ReadTargetAsync(owner.Client, path)).GetProperty("name").GetString());
            using var detach = await DetachAsync(bot, path);
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        }

        Assert.Equal(2, (await CopyRowsAsync(_factory, owner.Sub)).Count(r => r.DetachReason == AttachedStrategy.ReasonDetached));
        await AssertOnlyTheStartDefaultAsync(_factory, buyer.Sub, negotiation);
    }

    [Fact]
    public async Task T21_18_WithTheRealPolicy_APass_IsAllowedEveryCopyWrite()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformTestSupport.PlatformPartyAsync(host);
        var buyer = await PlatformTestSupport.PlatformPartyAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        Task<HttpResponseMessage> Send(HttpMethod method, string target, object? body = null)
            => PlatformTestSupport.WithPassAsync(host, pass, method, target, body);

        Guid id;
        using (var created = await Send(HttpMethod.Post, "/strategies", new { name = "By pass", guardrails = new { maxRounds = 3 } }))
        {
            var answer = await JsonOfAsync(created, HttpStatusCode.Created);
            Remember(answer);
            id = answer.GetProperty("id").GetGuid();
        }

        foreach (var path in new[] { OnListing(listing), OnNegotiation(negotiation) })
        {
            // T63f (T63-28): on the negotiation the attach follows the start's default copy, version 1.
            var version = path == OnListing(listing) ? 0u : 1u;
            // T62 (T62-24): the parameters the original has no default for.
            using (var put = await Send(HttpMethod.Put, path, new { strategyId = id, parameters = NeutralParameters(id) }))
            {
                var copy = CopyIn(await JsonOfAsync(put, HttpStatusCode.OK));
                Assert.Equal(3, copy.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
                Assert.Equal(version, copy.GetProperty("version").GetUInt32());
            }
            using (var patch = await Send(HttpMethod.Patch, path, new { guardrails = new { maxRounds = 7 }, version }))
                Assert.Equal(7, CopyIn(await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
            using (var get = await Send(HttpMethod.Get, path))
                Assert.Equal(version + 1, CopyIn(await JsonOfAsync(get, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
            using (var delete = await Send(HttpMethod.Delete, path))
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        // T63f (T63-28): beside them, on the negotiation, the start's default copy (replaced) and
        // the one the detach gave (2.12), still live.
        var all = await CopyRowsAsync(host, owner.Sub);
        var defaults = all.Where(r => r.DefaultKind != StrategyDefaultKind.None).ToList();
        Assert.Equal([(0u, AttachedStrategy.ReasonReplaced), (3u, (string?)null)], defaults.Select(r => (r.Version, r.DetachReason)).ToArray());
        Assert.All(defaults, row => Assert.Equal(negotiation, row.TargetId));
        var rows = all.Where(r => r.DefaultKind == StrategyDefaultKind.None).ToList();
        Assert.Equal([listing, negotiation], rows.Select(r => r.TargetId).ToArray());
        Assert.All(rows, row => Assert.Equal((7, AttachedStrategy.ReasonDetached), (row.MaxRounds!.Value, row.DetachReason)));
        await AssertOnlyTheStartDefaultAsync(host, buyer.Sub, negotiation);
    }

    // ---- T21-29 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_29_PutPatchAndDeleteOnATarget_CountAsChanges_The121stInAMinuteIs429()
    {
        await using var host = new SpeedWebApplicationFactory(SpeedTestSupport.Limits(changes: 120));
        // The set-up and the burst in one minute's window.
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host, secondsLeft: 40);
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var buyer = await SpeedTestSupport.RegisterAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var id = await CreateIdAsync(owner.Client);

        // The owner's changes counted in the current minute's window.
        var subject = owner.Id.ToString("D");
        async Task<int> CountedAsync()
        {
            var windows = (await SpeedTestSupport.CountersAsync(host, SpeedWindow.ChangesKind)).Where(w => w.Subject == subject).ToList();
            return windows.Count == 0 ? 0 : windows.MaxBy(w => w.WindowStartedAt)!.Count;
        }

        var start = await CountedAsync();
        var paths = new[] { OnListing(listing), OnNegotiation(negotiation) };
        var sent = 0;
        for (var i = start; i < 120; i++, sent++)
        {
            // Attach, edit, detach on the listing and on the negotiation in turn.
            var path = paths[sent % 2];
            using var response = (sent / 2 % 3) switch
            {
                0 => await AttachAsync(owner.Client, path, id),
                1 => await EditCopyAsync(owner.Client, path, """{"name":"Counted"}"""),
                _ => await DetachAsync(owner.Client, path),
            };
            Assert.True(response.IsSuccessStatusCode, $"change {i + 1}: {(int)response.StatusCode}");
        }

        Assert.Equal(120, await CountedAsync());
        foreach (var refused in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => AttachAsync(owner.Client, paths[0], id),
                     () => EditCopyAsync(owner.Client, paths[1], """{"name":"Refused"}"""),
                     () => DetachAsync(owner.Client, paths[0]),
                 })
        {
            using var response = await refused();
            await SpeedTestSupport.AssertRateLimitedAsync(response);
        }

        // A read is no change: still answered.
        using var read = await owner.Client.GetAsync(paths[0]);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.True(sent > 100);
    }

    // ---- T62-30 -------------------------------------------------------------------------------

    /// <summary>
    /// T62-30 (task document 2.4, 2.14): the same-original exception compares the parameters too.
    /// The same unchanged original with the same parameters changes nothing; another parameter
    /// makes a new copy, the old one <c>replaced</c>.
    /// </summary>
    [Fact]
    public async Task T62_30_TheSameOriginal_TheSameParameters_NothingChanges_AnotherParameter_ANewCopy()
    {
        var (owner, _, listing, negotiation) = await NegotiationAsync();
        var id = await CreateIdAsync(owner.Client, """{"name":"TEST none"}""");
        var targets = new (string Path, Guid Target, object Same, object Other)[]
        {
            (OnListing(listing), listing,
                new { endsAfterMinutes = 60, noLimit = new[] { "highestValue", "lowestValue" } },
                new { endsAfterMinutes = 61, noLimit = new[] { "lowestValue", "highestValue" } }),
            (OnNegotiation(negotiation), negotiation,
                new { latestEndAt = "2031-01-31T10:00:00Z", lowestValue = 5, currency = "USD", noLimit = new[] { "highestValue" } },
                new { latestEndAt = "2031-01-31T10:00:00Z", lowestValue = 6, currency = "USD", noLimit = new[] { "highestValue" } }),
        };

        foreach (var (path, target, same, other) in targets)
        {
            var first = await AttachOkAsync(owner.Client, path, id, same);
            var again = await AttachOkAsync(owner.Client, path, id, same);
            Assert.Equal(first.GetRawText(), again.GetRawText());
            // T63f (T63-28): on the negotiation the side also holds the start's default copy, replaced.
            Assert.Single(await AttachedRowsAsync(owner.Sub, target));

            var changed = await AttachOkAsync(owner.Client, path, id, other);
            Assert.NotEqual(first.GetProperty("copyId").GetGuid(), changed.GetProperty("copyId").GetGuid());
            Assert.Equal(first.GetProperty("version").GetUInt32() + 1, changed.GetProperty("version").GetUInt32());
            var rows = await AttachedRowsAsync(owner.Sub, target);
            Assert.Equal(2, rows.Count);
            Assert.Equal(AttachedStrategy.ReasonReplaced, rows.Single(r => r.Id == first.GetProperty("copyId").GetGuid()).DetachReason);
        }

        // On a negotiation a duration counts from each assignment, so it is never the same copy.
        var timed = new { endsAfterMinutes = 60, noLimit = new[] { "lowestValue", "highestValue" } };
        var once = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), id, timed);
        await Task.Delay(5);
        var twice = await AttachOkAsync(owner.Client, OnNegotiation(negotiation), id, timed);
        Assert.NotEqual(once.GetProperty("copyId").GetGuid(), twice.GetProperty("copyId").GetGuid());
    }

    /// <summary>T63f (T63-28): the side's rows on a target that are not default copies.</summary>
    private async Task<List<AttachedStrategy>> AttachedRowsAsync(string sub, Guid target)
        => (await SideRowsAsync(_factory, sub, target)).Where(r => r.DefaultKind == StrategyDefaultKind.None).ToList();

    // ---- T63-23 -------------------------------------------------------------------------------

    /// <summary>
    /// T63-23 (task document 2.17, the attach rule; T63b): attaching the original that is the
    /// side's own default, over its default copy, makes a new copy, the old one <c>replaced</c>,
    /// even when its content and parameters are the default copy's: a default copy is never the
    /// unchanged copy of its original. The new copy is a plain attach (no default kind, nothing
    /// not set), and attaching it again changes nothing, as T21's rule says. T63f: the default copy
    /// is the one the start gave, the side's own default being marked before it.
    /// </summary>
    [Fact]
    public async Task T63_23_AttachingTheOwnDefaultOverItsDefaultCopy_ANewCopy_TheDefaultCopyReplaced()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await CreateIdAsync(buyer.Client, """{"name":"TEST own default","guardrails":{"lowestValue":40,"highestValue":90,"currency":"USD","noLimit":["endTime"]}}""");
        using (var mark = await SendAsync(buyer.Client, HttpMethod.Put, $"/strategies/{id}/default"))
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);

        var byDefault = Assert.Single(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        Assert.Equal((StrategyDefaultKind.Own, id, 0u, 0, (DateTimeOffset?)null), (byDefault.DefaultKind, byDefault.SourceStrategyId, byDefault.Version, byDefault.NotSet, byDefault.DetachedAt));

        var attached = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), id);

        Assert.NotEqual(byDefault.Id, attached.GetProperty("copyId").GetGuid());
        Assert.Equal(1u, attached.GetProperty("version").GetUInt32());
        var rows = await SideRowsAsync(_factory, buyer.Sub, negotiation);
        Assert.Equal(2, rows.Count);
        var old = rows.Single(r => r.Id == byDefault.Id);
        Assert.Equal((AttachedStrategy.ReasonReplaced, StrategyDefaultKind.Own), (old.DetachReason, old.DefaultKind));
        Assert.NotNull(old.DetachedAt);
        var fresh = rows.Single(r => r.Id != byDefault.Id);
        Assert.Equal((StrategyDefaultKind.None, (string?)null, 0, (DateTimeOffset?)null), (fresh.DefaultKind, fresh.DefaultType, fresh.NotSet, fresh.DetachedAt));
        Assert.Equal((old.LowestValue, old.HighestValue, old.Currency, old.LatestEndAt), (fresh.LowestValue, fresh.HighestValue, fresh.Currency, fresh.LatestEndAt));

        // The new copy is a plain attach: the same original again changes nothing.
        var again = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), id);
        Assert.Equal(attached.GetRawText(), again.GetRawText());
        Assert.Equal(2, (await SideRowsAsync(_factory, buyer.Sub, negotiation)).Count);
    }

    private async Task<JsonElement> OneOfListAsync(HttpClient client, Guid id)
    {
        using var list = await client.GetAsync("/strategies");
        return (await JsonOfAsync(list, HttpStatusCode.OK)).EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id);
    }

    private WebApplicationFactory<Program> WithPolicy(IFieldPolicy policy)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton(policy);
        }));
}

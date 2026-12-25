using System.Net;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Speed;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62c (E5.2, E5.1, PRD decisions 114 and 118, points A and B, task document 2.5, 3.1 to 3.4):
/// saving a copy as a template, <c>POST /artifacts/{id}/strategy/template</c> and
/// <c>POST /negotiations/{id}/strategy/template</c>. A new original from the caller's own live
/// copy, in any status of the negotiation; its end time a duration, never a date; nothing else
/// changes; the target, the policy, the body, the copy, the participant and the cap refuse in that
/// order; who may call; T18 counts each call as a change. On both databases (the PostgreSQL CI job
/// runs this class by name). T62-07 (the routes), T62-12 to T62-14, T62-20.
/// </summary>
[Collection("WebAppTests")]
public class StrategyTemplateTests
{
    private const string Full = """
        {
          "name": "TEST worked well",
          "strategyBody": "Open at the asking price.",
          "guardrails": {
            "lowestValue": 80, "highestValue": 120.5, "currency": "USD", "maxRounds": 6,
            "acceptNeedsOwner": false,
            "acceptedTerms": ["Pick-up only", "Cash on collection"], "stricterAfterDeal": true
          }
        }
        """;

    // T63b (task document 2.6): an original's answers carry isDefault; a template is never marked.
    private static readonly string[] Members =
    [
        "id", "ownerParticipantId", "name", "strategyBody", "includesStrategyBody", "createdAt", "updatedAt",
        "version", "guardrails", "copies", "isDefault", "savedFrom"
    ];

    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyTemplateTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    private static string OnListingTemplate(Guid listing) => OnListing(listing) + "/template";

    private static string OnNegotiationTemplate(Guid negotiation) => OnNegotiation(negotiation) + "/template";

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, string path, object? body = null)
        => SendAsync(client, HttpMethod.Post, path, body is null ? null : JsonSerializer.Serialize(body));

    /// <summary>Saves; 201 or the test fails. The answer, after checking its members and its <c>Location</c>.</summary>
    private static async Task<JsonElement> SaveOkAsync(HttpClient client, string path, object? body = null)
    {
        using var response = await SaveAsync(client, path, body);
        var saved = await JsonOfAsync(response, HttpStatusCode.Created);
        Assert.Equal(Members, saved.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.False(saved.GetProperty("isDefault").GetBoolean());
        Assert.Equal($"/strategies/{saved.GetProperty("id").GetGuid()}", response.Headers.Location?.OriginalString);
        Assert.Equal(["copyId", "endsAfterClamped"], saved.GetProperty("savedFrom").EnumerateObject().Select(p => p.Name).ToArray());
        return saved;
    }

    /// <summary>An owner's listing with a live copy of <see cref="Full"/> there, its end time a week, as a duration.</summary>
    private async Task<(ListingParty Owner, Guid Listing, Guid Original, JsonElement Copy)> ListingCopyAsync()
    {
        var owner = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var original = await CreateIdAsync(owner.Client, Full);
        var copy = await AttachOkAsync(owner.Client, OnListing(listing), original, new { endsAfterMinutes = 10080 });
        return (owner, listing, original, copy);
    }

    /// <summary>
    /// The saved original's content against the copy's: name (or <paramref name="name"/>), body
    /// and the fixed guardrails as they are; the end time and the "no limit" defaults as given.
    /// </summary>
    private static void AssertSavedFrom(JsonElement saved, JsonElement copy, int? endsAfterMinutes, string[] noLimit, string? name = null)
    {
        Assert.Equal(name ?? copy.GetProperty("name").GetString(), saved.GetProperty("name").GetString());
        Assert.Equal(copy.GetProperty("strategyBody").GetString(), saved.GetProperty("strategyBody").GetString());
        Assert.True(saved.GetProperty("includesStrategyBody").GetBoolean());
        Assert.Equal(0u, saved.GetProperty("version").GetUInt32());
        Assert.Equal(0, saved.GetProperty("copies").GetArrayLength());
        Assert.Equal(saved.GetProperty("createdAt").GetDateTimeOffset(), saved.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(copy.GetProperty("copyId").GetGuid(), saved.GetProperty("savedFrom").GetProperty("copyId").GetGuid());

        var g = saved.GetProperty("guardrails");
        var c = copy.GetProperty("guardrails");
        Assert.Equal(OriginalGuardrailMembers, g.EnumerateObject().Select(p => p.Name).ToArray());
        foreach (var member in new[] { "lowestValue", "highestValue", "currency", "maxRounds", "acceptNeedsOwner", "acceptedTerms", "stricterAfterDeal" })
            Assert.True(c.GetProperty(member).GetRawText() == g.GetProperty(member).GetRawText(), member);
        Assert.Equal(endsAfterMinutes, g.GetProperty("endsAfterMinutes").ValueKind == JsonValueKind.Null ? null : g.GetProperty("endsAfterMinutes").GetInt32());
        Assert.Equal(noLimit, g.GetProperty("noLimit").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    /// <summary>The original as stored and as <c>GET /strategies/{id}</c> answers it: the save's answer but for <c>savedFrom</c>.</summary>
    private async Task AssertStoredAsync(HttpClient owner, string sub, JsonElement saved)
    {
        var id = saved.GetProperty("id").GetGuid();
        var read = await GetAsync(owner, id);
        var withoutSavedFrom = saved.EnumerateObject().Where(p => p.Name != "savedFrom").Select(p => p.Name + "=" + p.Value.GetRawText());
        Assert.Equal(withoutSavedFrom, read.EnumerateObject().Select(p => p.Name + "=" + p.Value.GetRawText()));
        var row = (await StoredAsync(_factory, id))!;
        Assert.Equal((sub, true, 0u, (DateTimeOffset?)null), (row.OwnerParticipantId, row.IsActive, row.Version, row.LatestEndAt));
    }

    // ---- T62-12 -------------------------------------------------------------------------------

    // From a listing copy, its own edits included: the new original holds the copy's content, its
    // duration as the end time's default; nothing of the copy or the listing changes; no event.
    [Fact]
    public async Task T62_12_FromAListingCopy_201_TheCopysContent_Version0_NoCopies_SavedFrom_NothingElseChanges_NoEvent()
    {
        var (owner, listing, original, _) = await ListingCopyAsync();
        var copy = await EditCopyOkAsync(owner.Client, OnListing(listing), """{"name":"TEST edited on the listing","strategyBody":"Edited.","guardrails":{"lowestValue":85,"highestValue":130,"currency":"EUR","maxRounds":9,"acceptedTerms":["Cash"],"endsAfterMinutes":10080}}""");
        var rowBefore = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));
        var listingBefore = await ListingTestHarness.ListingAsync(_factory, listing);
        var originalBefore = (await StoredAsync(_factory, original))!;
        var kept = await KeptCountAsync(_factory, owner.Sub);
        var mark = await EventTestSupport.MarkAsync(_factory);

        var saved = await SaveOkAsync(owner.Client, OnListingTemplate(listing));

        AssertSavedFrom(saved, copy, 10080, []);
        Assert.Equal("TEST edited on the listing", saved.GetProperty("name").GetString());
        Assert.False(saved.GetProperty("savedFrom").GetProperty("endsAfterClamped").GetBoolean());
        Assert.Equal(owner.Sub, saved.GetProperty("ownerParticipantId").GetString());
        await AssertStoredAsync(owner.Client, owner.Sub, saved);
        Assert.Equal(kept + 1, await KeptCountAsync(_factory, owner.Sub));

        // The copy, the listing and the original it came from are as they were; no event.
        Assert.Equal(rowBefore, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));
        var listingAfter = await ListingTestHarness.ListingAsync(_factory, listing);
        Assert.Equal((listingBefore.Version, listingBefore.UpdatedAt, listingBefore.StoredStatus), (listingAfter.Version, listingAfter.UpdatedAt, listingAfter.StoredStatus));
        var originalAfter = (await StoredAsync(_factory, original))!;
        Assert.Equal((originalBefore.Version, originalBefore.UpdatedAt, originalBefore.Name), (originalAfter.Version, originalAfter.UpdatedAt, originalAfter.Name));
        Assert.Equal(0, await ReadAsync(_factory, db => db.EngineEvents.CountAsync(e => e.Sequence > mark)));
        // The new original is no copy's source: the copy still reads as copied from the old one.
        var read = CopyIn(await ReadTargetAsync(owner.Client, OnListing(listing)));
        Assert.Equal(original, read.GetProperty("copiedFrom").GetProperty("strategyId").GetGuid());
    }

    // A listing in any status but removed (2.5): its copy is saved as on an Active one.
    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T62_12_FromAListingCopy_InEachStatusButRemoved_201(ListingStatus status)
    {
        var (owner, listing, _, copy) = await ListingCopyAsync();
        await ListingTestHarness.SetStatusAsync(_factory, listing, status);

        var saved = await SaveOkAsync(owner.Client, OnListingTemplate(listing));

        AssertSavedFrom(saved, copy, 10080, []);
        Assert.Equal(status, (await ListingTestHarness.ListingAsync(_factory, listing)).StoredStatus);
    }

    [Fact]
    public async Task T62_12_TheNameSent_ReplacesTheCopysName_NullOrLeftOut_TheCopysName()
    {
        var (owner, listing, _, copy) = await ListingCopyAsync();

        var named = await SaveOkAsync(owner.Client, OnListingTemplate(listing), new { name = "Used cars, worked well" });
        AssertSavedFrom(named, copy, 10080, [], "Used cars, worked well");
        var nulled = await SaveOkAsync(owner.Client, OnListingTemplate(listing), new { name = (string?)null });
        AssertSavedFrom(nulled, copy, 10080, []);
        var empty = await SaveOkAsync(owner.Client, OnListingTemplate(listing), new { });
        AssertSavedFrom(empty, copy, 10080, []);

        // Each save is a new original, never one overwritten: three, with three IDs.
        Assert.Equal(3, new[] { named, nulled, empty }.Select(s => s.GetProperty("id").GetGuid()).Distinct().Count());
    }

    /// <summary>A negotiation on a seller's listing with a listing copy (so the seller has a start copy), and the buyer's own copy on it.</summary>
    private async Task<(ListingParty Seller, ListingParty Buyer, Guid Negotiation, JsonElement BuyerCopy)> NegotiationCopiesAsync()
    {
        var (seller, listing, _, _) = await ListingCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var buyerOriginal = await CreateIdAsync(buyer.Client, """{"name":"TEST buyer","strategyBody":"Offer low.","guardrails":{"maxRounds":3}}""");
        var buyerCopy = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), buyerOriginal,
            new { latestEndAt = "2031-01-31T10:00:00Z", highestValue = 99, currency = "USD", noLimit = new[] { "lowestValue" } });
        return (seller, buyer, negotiation, buyerCopy);
    }

    // Point B: a negotiation in any status, ended ones included; each party saves its own side's
    // copy (the seller's start copy, the buyer's attached one); the negotiation does not change.
    [Theory]
    [InlineData(NegotiationStatus.Open)]
    [InlineData(NegotiationStatus.Paused)]
    [InlineData(NegotiationStatus.Agreed)]
    [InlineData(NegotiationStatus.Closed)]
    [InlineData(NegotiationStatus.Expired)]
    public async Task T62_12_FromANegotiationCopy_InEachStatus_EachPartyItsOwnSide_TheNegotiationUnchanged(NegotiationStatus status)
    {
        var (seller, buyer, negotiation, buyerCopy) = await NegotiationCopiesAsync();
        var sellerCopy = (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached");
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, status, status == NegotiationStatus.Paused ? DateTimeOffset.UtcNow : null);
        var negotiationBefore = ListingTestHarness.NegotiationRowOf(await ListingTestHarness.NegotiationAsync(_factory, negotiation));
        var rowsBefore = (await SideRowsAsync(_factory, seller.Sub, negotiation)).Concat(await SideRowsAsync(_factory, buyer.Sub, negotiation)).Select(RowOf).ToList();
        var mark = await EventTestSupport.MarkAsync(_factory);

        var bySeller = await SaveOkAsync(seller.Client, OnNegotiationTemplate(negotiation));
        var byBuyer = await SaveOkAsync(buyer.Client, OnNegotiationTemplate(negotiation));

        // The seller's start copy holds a date (the start's time plus the week): a week again.
        AssertSavedFrom(bySeller, sellerCopy, 10080, []);
        Assert.Equal(seller.Sub, bySeller.GetProperty("ownerParticipantId").GetString());
        // The buyer's date, years away, is cut to 365 days; its lowest bound had no value.
        AssertSavedFrom(byBuyer, buyerCopy, StrategyRules.EndsAfterMinutesHighest, ["lowestValue"]);
        Assert.True(byBuyer.GetProperty("savedFrom").GetProperty("endsAfterClamped").GetBoolean());
        Assert.Equal(buyer.Sub, byBuyer.GetProperty("ownerParticipantId").GetString());

        Assert.Equal(negotiationBefore, ListingTestHarness.NegotiationRowOf(await ListingTestHarness.NegotiationAsync(_factory, negotiation)));
        Assert.Equal(rowsBefore, (await SideRowsAsync(_factory, seller.Sub, negotiation)).Concat(await SideRowsAsync(_factory, buyer.Sub, negotiation)).Select(RowOf).ToList());
        Assert.Equal(0, await ReadAsync(_factory, db => db.EngineEvents.CountAsync(e => e.Sequence > mark)));
    }

    // ---- T62-13 -------------------------------------------------------------------------------

    /// <summary>
    /// The end time and the bounds of a copy, written to its row in the store (the copy's other
    /// members as attached), then saved: what the original's defaults are. The date is
    /// <c>attachedAt</c> plus <c>dateAfter</c> (null: no date).
    /// </summary>
    public static TheoryData<string, int?, long?, bool, bool, int?, string[], bool> EndTimes() => new()
    {
        // case, stored duration, date after attachedAt (seconds), lowest set, highest set, endsAfterMinutes, noLimit, clamped
        { "a listing copy's duration, as it is", 10080, null, true, true, 10080, [], false },
        { "the shortest duration", 1, null, true, true, 1, [], false },
        { "the longest duration", 525_600, null, true, true, 525_600, [], false },
        { "a stored duration over the range, held to it", 600_000, null, true, true, 525_600, [], true },
        { "a date, rounded down to whole minutes", null, 7 * 24 * 3600 + 59, true, true, 10080, [], false },
        { "a date at attachedAt: no default", null, 0, true, true, null, [], false },
        { "a date before attachedAt: no default", null, -3600, true, true, null, [], false },
        { "a date 30 seconds after: 1 minute", null, 30, true, true, 1, [], false },
        { "a date 400 days after: 365 days, said", null, 400L * 24 * 3600, true, true, 525_600, [], true },
        { "no end time: no limit", null, null, true, true, null, ["endTime"], false },
        { "no bounds: no limit for each", 60, null, false, false, 60, ["highestValue", "lowestValue"], false },
        { "no end time, no lowest bound", null, null, false, true, null, ["endTime", "lowestValue"], false },
    };

    [Theory]
    [MemberData(nameof(EndTimes))]
    public async Task T62_13_TheEndTimeAsADuration_AndBoundsWithNoValue_AsNoLimit(
        string what, int? storedMinutes, long? dateAfterSeconds, bool lowest, bool highest, int? expectedMinutes, string[] noLimit, bool clamped)
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        var copyId = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).Id;
        await ReadAsync(_factory, async db =>
        {
            var attachedAt = await db.AttachedStrategies.Where(a => a.Id == copyId).Select(a => a.AttachedAt).SingleAsync();
            DateTimeOffset? date = dateAfterSeconds is { } s ? attachedAt.AddSeconds(s) : null;
            return await db.AttachedStrategies.Where(a => a.Id == copyId).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.EndsAfterMinutes, storedMinutes)
                .SetProperty(a => a.LatestEndAt, date)
                .SetProperty(a => a.LowestValue, lowest ? 80m : (decimal?)null)
                .SetProperty(a => a.HighestValue, highest ? 120.5m : (decimal?)null));
        });
        var copy = CopyIn(await ReadTargetAsync(owner.Client, OnListing(listing)));

        var saved = await SaveOkAsync(owner.Client, OnListingTemplate(listing));

        AssertSavedFrom(saved, copy, expectedMinutes, noLimit);
        Assert.True(clamped == saved.GetProperty("savedFrom").GetProperty("endsAfterClamped").GetBoolean(), what);
        await AssertStoredAsync(owner.Client, owner.Sub, saved);
        var row = (await StoredAsync(_factory, saved.GetProperty("id").GetGuid()))!;
        Assert.Equal(expectedMinutes, row.EndsAfterMinutes);
    }

    // The original saved can be assigned again as it is: its defaults fill every parameter.
    [Fact]
    public async Task T62_13_TheSavedOriginal_IsAssignedWithNoParameter_ItsDefaultsFillEach()
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        var saved = await SaveOkAsync(owner.Client, OnListingTemplate(listing));
        var other = await ListingTestHarness.CreateIdAsync(owner.Client);

        using var response = await SendAsync(owner.Client, HttpMethod.Put, OnListing(other), JsonSerializer.Serialize(new { strategyId = saved.GetProperty("id").GetGuid() }));
        var copy = CopyIn(await JsonOfAsync(response, HttpStatusCode.OK));
        Assert.Equal(10080, copy.GetProperty("guardrails").GetProperty("endsAfterMinutes").GetInt32());
        Assert.Equal(80m, copy.GetProperty("guardrails").GetProperty("lowestValue").GetDecimal());
    }

    // ---- T62-14 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_14_NoLiveCopy_NeverAttachedOrDetached_404NothingAttached_NothingStored()
    {
        var owner = await PartyAsync();
        var bare = await ListingTestHarness.CreateIdAsync(owner.Client);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, Full), new { endsAfterMinutes = 60 });
        using (var detach = await DetachAsync(owner.Client, OnListing(listing)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        var kept = await KeptCountAsync(_factory, owner.Sub);

        foreach (var path in new[] { OnListingTemplate(bare), OnListingTemplate(listing) })
        {
            using var response = await SaveAsync(owner.Client, path);
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
        }

        Assert.Equal(kept, await KeptCountAsync(_factory, owner.Sub));
    }

    // Point A: a seller who detached the negotiation's copy has nothing to save there, though the
    // listing still has one; and on a negotiation started before T62 (unmarked), where the
    // listing's copy applies, the seller has no copy on the negotiation to save (2.5).
    [Fact]
    public async Task T62_14_PointA_TheStartCopyDetached_AndAnUnmarkedNegotiation_404NothingAttached()
    {
        var (seller, listing, _, _) = await ListingCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var detached = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        using (var detach = await DetachAsync(seller.Client, OnNegotiation(detached)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        // T63f (T63-28): the detach gives the seller its default copy; with no copy there, written
        // to the store as the previous release's detach left it, there is nothing to save.
        await WithoutDefaultCopiesAsync(_factory, detached);

        var unmarked = await NegotiationStartHelper.StartIdAsync((await PartyAsync("strategy-buyer")).Client, listing);
        await ReadAsync(_factory, db => db.AttachedStrategies.Where(a => a.TargetId == unmarked).ExecuteDeleteAsync());
        await UnmarkAsync(_factory, unmarked);
        var applies = (await ReadTargetAsync(seller.Client, OnNegotiation(unmarked))).GetProperty("applies");
        Assert.Equal("listing", applies.GetProperty("from").GetString());
        var kept = await KeptCountAsync(_factory, seller.Sub);

        foreach (var negotiation in new[] { detached, unmarked })
        {
            using var response = await SaveAsync(seller.Client, OnNegotiationTemplate(negotiation));
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
        }

        // The listing's route saves it.
        await SaveOkAsync(seller.Client, OnListingTemplate(listing));
        Assert.Equal(kept + 1, await KeptCountAsync(_factory, seller.Sub));
    }

    // A target the caller cannot see: 404 with no body, before the body is checked.
    [Fact]
    public async Task T62_14_ATargetNotTheCallers_RemovedSoftDeletedOrUnknown_404NoBody_BeforeTheBody()
    {
        var (seller, listing, _, _) = await ListingCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var stranger = await PartyAsync("strategy-stranger");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var keptBefore = (await KeptCountAsync(_factory, seller.Sub), await KeptCountAsync(_factory, buyer.Sub), await KeptCountAsync(_factory, stranger.Sub));
        var badName = new { name = new string('n', 501) };

        foreach (var (party, path) in new[]
                 {
                     (stranger, OnListingTemplate(listing)), (buyer, OnListingTemplate(listing)),
                     (stranger, OnNegotiationTemplate(negotiation)),
                     (seller, OnListingTemplate(Guid.NewGuid())), (seller, OnNegotiationTemplate(Guid.NewGuid())),
                 })
        {
            foreach (var body in new object?[] { null, badName })
            {
                using var response = await SaveAsync(party.Client, path, body);
                await AssertBare404Async(response);
            }
        }

        await NegotiationDealHelper.SoftDeleteNegotiationAsync(_factory, negotiation);
        using (var softDeleted = await SaveAsync(seller.Client, OnNegotiationTemplate(negotiation)))
            await AssertBare404Async(softDeleted);
        await ListingTestHarness.SetRemovedAsync(_factory, listing);
        using (var removed = await SaveAsync(seller.Client, OnListingTemplate(listing)))
            await AssertBare404Async(removed);

        Assert.Equal(keptBefore, (await KeptCountAsync(_factory, seller.Sub), await KeptCountAsync(_factory, buyer.Sub), await KeptCountAsync(_factory, stranger.Sub)));
    }

    // Each party saves only its own side: never the other's copy, with or without one of its own.
    [Fact]
    public async Task T62_14_ABuyersSaveNeverTakesTheSellersCopy_NorTheSellersTheBuyers()
    {
        var (seller, listing, _, _) = await ListingCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        // T63f (T63-28): the buyer's side with no copy, written to the store (the start gives it its default).
        await WithoutDefaultCopiesAsync(_factory, negotiation);

        // The buyer has no copy there; the seller's start copy is not theirs to save.
        using (var none = await SaveAsync(buyer.Client, OnNegotiationTemplate(negotiation)))
            await AssertErrorAsync(none, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
        Assert.Equal(0, await KeptCountAsync(_factory, buyer.Sub));

        var buyerCopy = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client, """{"name":"TEST buyer","strategyBody":"Buyer's own."}"""));
        var sellerCopy = (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached");
        var byBuyer = await SaveOkAsync(buyer.Client, OnNegotiationTemplate(negotiation));
        var bySeller = await SaveOkAsync(seller.Client, OnNegotiationTemplate(negotiation));
        Assert.Equal((buyerCopy.GetProperty("copyId").GetGuid(), "Buyer's own.", buyer.Sub),
            (byBuyer.GetProperty("savedFrom").GetProperty("copyId").GetGuid(), byBuyer.GetProperty("strategyBody").GetString(), byBuyer.GetProperty("ownerParticipantId").GetString()));
        Assert.Equal((sellerCopy.GetProperty("copyId").GetGuid(), seller.Sub),
            (bySeller.GetProperty("savedFrom").GetProperty("copyId").GetGuid(), bySeller.GetProperty("ownerParticipantId").GetString()));

        // Neither original is readable by the other party.
        using (var notYours = await seller.Client.GetAsync($"/strategies/{byBuyer.GetProperty("id").GetGuid()}"))
            Assert.Equal(HttpStatusCode.NotFound, notYours.StatusCode);
    }

    // The name as POST /strategies checks it; the body before the copy is read, so a listing with
    // no copy and a wrong name is 400, not 404.
    [Fact]
    public async Task T62_14_AWrongName_400_EvenWithNoCopy_NothingStored()
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        var bare = await ListingTestHarness.CreateIdAsync(owner.Client);
        var kept = await KeptCountAsync(_factory, owner.Sub);

        foreach (var path in new[] { OnListingTemplate(listing), OnListingTemplate(bare) })
        {
            using (var tooLong = await SaveAsync(owner.Client, path, new { name = new string('n', 501) }))
                Assert.Equal([StrategyRules.NameTooLong], await FaultsOfAsync(tooLong));
            using (var nul = await SaveAsync(owner.Client, path, new { name = "a\0b" }))
                Assert.Equal([StrategyRules.NameHasNul], await FaultsOfAsync(nul));
        }

        Assert.Equal(kept, await KeptCountAsync(_factory, owner.Sub));
        var longest = await SaveOkAsync(owner.Client, OnListingTemplate(listing), new { name = new string('n', 500) });
        Assert.Equal(500, longest.GetProperty("name").GetString()!.Length);
    }

    /// <summary>Writes <paramref name="count"/> live copies for <paramref name="sub"/> on listings that do not exist, straight to the store.</summary>
    private Task SeedCopiesAsync(string sub, int count)
        => ReadAsync(_factory, async db =>
        {
            var original = Strategy.Create(sub, "TEST source").Strategy!;
            var none = new ResolvedParameters(null, null, null, null, null, ParameterColumns.None, ParameterDefaults.None);
            for (var i = 0; i < count; i++)
                db.AttachedStrategies.Add(AttachedStrategy.CopyOf(original, StrategyTargetKind.Listing, Guid.NewGuid(), 0, DateTimeOffset.UtcNow, none));
            return await db.SaveChangesAsync();
        });

    // The cap counts originals only: 100 live copies do not count; the save that makes the 100th
    // is made, and counts; the next is 409.
    [Fact]
    public async Task T62_14_AtTheCap_409_LiveCopiesNotCounted_ASaveCounts()
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 2);
        await SeedCopiesAsync(owner.Sub, 100);
        Assert.Equal(StrategyRules.MaxPerParticipant - 1, await KeptCountAsync(_factory, owner.Sub));

        await SaveOkAsync(owner.Client, OnListingTemplate(listing));
        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));

        using (var full = await SaveAsync(owner.Client, OnListingTemplate(listing)))
            await AssertErrorAsync(full, HttpStatusCode.Conflict, StrategyEndpoints.TooMany);
        using (var create = await PostAsync(owner.Client, """{"name":"TEST one more"}"""))
            await AssertErrorAsync(create, HttpStatusCode.Conflict, StrategyEndpoints.TooMany);
        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
    }

    /// <summary>The same host and store, with the engine's unit of work wrapped: <paramref name="beforeTransaction"/> runs just before the save's transaction begins.</summary>
    private WebApplicationFactory<Program> WithBeforeTransaction(Func<Task> beforeTransaction)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new BeforeTransactionUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), beforeTransaction));
        }));

    private sealed class BeforeTransactionUnitOfWork(IEngineUnitOfWork inner, Func<Task> beforeTransaction) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            await beforeTransaction();
            return await inner.ExecuteAsync(writeAsync, cancellationToken);
        }
    }

    // The copy detached after the first read and before the transaction: read again there, it is
    // gone: 404, nothing stored. An edit in that window is what is saved.
    [Fact]
    public async Task T62_14_TheCopyDetachedWhileTheSaveRan_404NothingAttached_AnEditThen_IsWhatIsSaved()
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        var kept = await KeptCountAsync(_factory, owner.Sub);
        await using (var host = WithBeforeTransaction(async () =>
                     {
                         using var edit = await EditCopyAsync(owner.Client, OnListing(listing), """{"strategyBody":"Edited while saving."}""");
                         Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
                     }))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            var saved = await SaveOkAsync(client, OnListingTemplate(listing));
            Assert.Equal("Edited while saving.", saved.GetProperty("strategyBody").GetString());
        }

        await using (var host = WithBeforeTransaction(async () =>
                     {
                         using var detach = await DetachAsync(owner.Client, OnListing(listing));
                         Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
                     }))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            using var response = await SaveAsync(client, OnListingTemplate(listing));
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
        }

        Assert.Equal(kept + 1, await KeptCountAsync(_factory, owner.Sub));
    }

    // The participant deactivated after sign-in: the hold matches nothing: 401, nothing stored.
    [Fact]
    public async Task T62_14_AParticipantDeactivatedAfterSignIn_401_NothingStored()
    {
        var (owner, listing, _, _) = await ListingCopyAsync();
        var kept = await KeptCountAsync(_factory, owner.Sub);
        Task<int> SetActiveAsync(bool active)
            => ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active)));
        await using (var host = WithBeforeTransaction(() => SetActiveAsync(false)))
        {
            using var client = ListingTestHarness.ClientOf(host, owner);
            using var response = await SaveAsync(client, OnListingTemplate(listing));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        await SetActiveAsync(true);
        Assert.Equal(kept, await KeptCountAsync(_factory, owner.Sub));
    }

    // ---- T62-07, the routes --------------------------------------------------------------------

    /// <summary>A policy that denies one action on one class, for every principal.</summary>
    private sealed class DenyingPolicy(FieldAction action, FieldClass fieldClass) : IFieldPolicy
    {
        private readonly FieldPolicy _inner = new();

        public bool Evaluate(FieldPrincipal principal, FieldClass asked, FieldAction askedAction, FieldResourceContext resourceContext)
            => !(asked == fieldClass && askedAction == action) && _inner.Evaluate(principal, asked, askedAction, resourceContext);

        public bool IsRegistered(FieldClass asked) => _inner.IsRegistered(asked);
    }

    [Theory]
    [InlineData(FieldAction.Read, "StrategyAttachment")]
    [InlineData(FieldAction.Write, "StrategyGuardrails")]
    public async Task T62_07_APolicyDenyingReadOnTheCopyOrWriteOnTheGuardrails_404NoBody_NothingStored(FieldAction action, string denied)
    {
        var fieldClass = denied == "StrategyAttachment" ? FieldClass.StrategyAttachment : FieldClass.StrategyGuardrails;
        var (seller, buyer, negotiation, _) = await NegotiationCopiesAsync();
        var listing = (await ListingTestHarness.NegotiationAsync(_factory, negotiation)).ArtifactId;
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(action, fieldClass));
        }));

        foreach (var (party, path) in new[] { (seller, OnListingTemplate(listing)), (seller, OnNegotiationTemplate(negotiation)), (buyer, OnNegotiationTemplate(negotiation)) })
        {
            using var client = ListingTestHarness.ClientOf(host, party);
            // The policy before the body: a wrong name is not looked at.
            foreach (var body in new object?[] { null, new { name = new string('n', 501) } })
            {
                using var response = await SaveAsync(client, path, body);
                await AssertBare404Async(response);
            }
        }

        Assert.Equal((1, 1), (await KeptCountAsync(_factory, seller.Sub), await KeptCountAsync(_factory, buyer.Sub)));
    }

    /// <summary>A Platform-made owner with a listing copy and a negotiation (their start copy there) a buyer started.</summary>
    private static async Task<(ListingParty Owner, Guid Listing, Guid Negotiation)> PlatformSetUpAsync(PlatformTestHost host)
    {
        var owner = await PlatformTestSupport.PlatformPartyAsync(host);
        var buyer = await PlatformTestSupport.PlatformPartyAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, Full), new { endsAfterMinutes = 60 });
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        return (owner, listing, negotiation);
    }

    private static Task<int> KeptAsync(PlatformTestHost host, string sub)
        => host.ReadAsync(db => db.Strategies.CountAsync(s => s.OwnerParticipantId == sub && s.IsActive));

    [Fact]
    public async Task T62_07_AnAssistantKeyAndItsToken_403_ThePlatformAlone_401_NothingStored()
    {
        await using var host = new PlatformTestHost();
        var (owner, listing, negotiation) = await PlatformSetUpAsync(host);
        var assistant = await PlatformTestSupport.CreateBotAsync(host, owner.Sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);
        var kept = await KeptAsync(host, owner.Sub);
        var paths = new[] { OnListingTemplate(listing), OnNegotiationTemplate(negotiation) };

        foreach (var client in new[] { PlatformTestSupport.KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                foreach (var path in paths)
                {
                    using var response = await SaveAsync(client, path, new { name = "By the assistant" });
                    Assert.Equal((HttpStatusCode.Forbidden, GateRefusal), (response.StatusCode, await response.Content.ReadAsStringAsync()));
                }
            }
        }

        foreach (var path in paths)
        {
            using var response = await PlatformTestSupport.SignedAsync(host, HttpMethod.Post, path, new { name = "By the Platform" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(kept, await KeptAsync(host, owner.Sub));
    }

    [Fact]
    public async Task T62_07_AFullBotKeyAndASignedPass_SaveAsTheOwner()
    {
        await using var host = new PlatformTestHost();
        // The owner's client signs in with a full bot's key (PlatformPartyAsync).
        var (owner, listing, negotiation) = await PlatformSetUpAsync(host);
        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        var kept = await KeptAsync(host, owner.Sub);
        var made = new List<JsonElement>();

        foreach (var path in new[] { OnListingTemplate(listing), OnNegotiationTemplate(negotiation) })
        {
            made.Add(await SaveOkAsync(owner.Client, path, new { name = "By the full bot" }));
            using var byPass = await PlatformTestSupport.WithPassAsync(host, pass, HttpMethod.Post, path, new { name = "By the pass" });
            made.Add(await JsonOfAsync(byPass, HttpStatusCode.Created));
        }

        Assert.All(made, m => Assert.Equal(owner.Sub, m.GetProperty("ownerParticipantId").GetString()));
        Assert.Equal(kept + 4, await KeptAsync(host, owner.Sub));
    }

    // ---- T62-20 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_20_EachTemplateRoute_CountsAsAChange_The121stInAMinuteIs429()
    {
        await using var host = new SpeedWebApplicationFactory(SpeedTestSupport.Limits(changes: 120));
        await SpeedTestSupport.AwayFromWindowEdgeAsync(host, secondsLeft: 40);
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var buyer = await SpeedTestSupport.RegisterAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client, Full), new { endsAfterMinutes = 60 });
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);

        var subject = owner.Id.ToString("D");
        async Task<int> CountedAsync()
        {
            var windows = (await SpeedTestSupport.CountersAsync(host, SpeedWindow.ChangesKind)).Where(w => w.Subject == subject).ToList();
            return windows.Count == 0 ? 0 : windows.MaxBy(w => w.WindowStartedAt)!.Count;
        }

        // Saves on the listing and on the negotiation in turn, each new original deleted again so
        // the cap is never met: a save and a delete, two changes.
        var paths = new[] { OnListingTemplate(listing), OnNegotiationTemplate(negotiation) };
        var saves = 0;
        var counted = await CountedAsync();
        while (counted < 120)
        {
            using var save = await SaveAsync(owner.Client, paths[saves++ % 2]);
            var saved = await JsonOfAsync(save, HttpStatusCode.Created);
            counted++;
            if (counted < 120)
            {
                using var delete = await SendAsync(owner.Client, HttpMethod.Delete, $"/strategies/{saved.GetProperty("id").GetGuid()}");
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
                counted++;
            }
        }

        Assert.Equal(120, await CountedAsync());
        foreach (var path in paths)
        {
            using var refused = await SaveAsync(owner.Client, path);
            await SpeedTestSupport.AssertRateLimitedAsync(refused);
        }

        Assert.True(saves > 50);
    }
}

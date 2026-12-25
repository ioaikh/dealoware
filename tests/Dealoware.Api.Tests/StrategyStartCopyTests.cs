using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T62a (E5.2, PRD decision 112, task document 2.2, 3.5): the copy at the start. A start copies
/// the seller's live listing copy onto the new negotiation, for the seller's side, and marks the
/// negotiation; after the start each copy stands alone; the stored values are copied as they are,
/// the policy is not asked, and the start's answer does not change; an original lists a start copy
/// only while its negotiation is Open or Paused. On both databases (the PostgreSQL CI job runs this
/// class by name). T62-01 to T62-04, T62-15. T62b: a start naming the buyer's original
/// (<c>strategyId</c>) makes the buyer's copy too (T62-05), and asks the policy for it (T62-07);
/// T62d: and for StrategyDefaults when it saves to the profile.
/// </summary>
[Collection("WebAppTests")]
public class StrategyStartCopyTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyStartCopyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private const string ListingOriginal = """
        {
          "name": "TEST on the listing",
          "strategyBody": "Hold at the asking price.",
          "guardrails": {
            "lowestValue": 90, "highestValue": 150.5, "currency": "USD", "maxRounds": 4,
            "acceptNeedsOwner": false,
            "acceptedTerms": ["Pick-up only"], "stricterAfterDeal": true
          }
        }
        """;

    /// <summary>T62e: the end time is asked at assignment, not kept in the original (T62-24).</summary>
    private static readonly object ListingEnd = new { latestEndAt = "2031-01-31T10:00:00Z" };

    private Task<ListingParty> PartyAsync(string role) => ListingTestHarness.RegisterAsync(_factory, role);

    /// <summary>A seller's listing whose live copy is made from <see cref="ListingOriginal"/>; the original's ID and the listing copy's answer.</summary>
    private async Task<(ListingParty Seller, Guid Listing, Guid Original, JsonElement ListingCopy)> ListingWithCopyAsync(string original = ListingOriginal, object? parameters = null)
    {
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var id = await CreateIdAsync(seller.Client, original);
        var copy = await AttachOkAsync(seller.Client, OnListing(listing), id, parameters ?? ListingEnd);
        return (seller, listing, id, copy);
    }

    private async Task<Guid> StartAsync(Guid listing)
        => await NegotiationStartHelper.StartIdAsync((await PartyAsync("strategy-buyer")).Client, listing);

    private static Guid IdOf(JsonElement copy) => copy.GetProperty("copyId").GetGuid();

    /// <summary>The seller's live copy on the negotiation as stored, or none.</summary>
    private async Task<AttachedStrategy?> LiveOnAsync(string sub, Guid negotiation)
        => (await SideRowsAsync(_factory, sub, negotiation)).SingleOrDefault(r => r.DetachedAt is null);

    /// <summary>The seller's read of the negotiation: its copy is <c>attached</c> and the one that <c>applies</c>, from the negotiation.</summary>
    private static async Task<JsonElement> AssertAttachedAndAppliesAsync(HttpClient seller, Guid negotiation)
    {
        var answer = await ReadTargetAsync(seller, OnNegotiation(negotiation));
        var attached = answer.GetProperty("attached");
        var applies = answer.GetProperty("applies");
        Assert.Equal(JsonValueKind.Object, attached.ValueKind);
        Assert.Equal(IdOf(attached), IdOf(applies));
        Assert.Equal("negotiation", applies.GetProperty("from").GetString());
        return attached;
    }

    /// <summary>
    /// T63f (T63-04, T63-28): with no live listing copy at the start, the seller's side gets no
    /// start copy but its default copy (the platform default's, none marked), which is attached
    /// and applies, from the negotiation; a listing copy never applies there.
    /// </summary>
    private async Task AssertOnlyTheDefaultCopyAsync(ListingParty seller, Guid negotiation)
    {
        var row = Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation));
        Assert.Equal((StrategyDefaultKind.Platform, (Guid?)null, (DateTimeOffset?)null), (row.DefaultKind, row.SourceCopyId, row.DetachedAt));
        Assert.Equal(row.Id, IdOf(await AssertAttachedAndAppliesAsync(seller.Client, negotiation)));
    }

    private static async Task AssertNothingOnAsync(HttpClient seller, Guid negotiation)
    {
        var answer = await ReadTargetAsync(seller, OnNegotiation(negotiation));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("attached").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("applies").ValueKind);
    }

    // ---- T62-01 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_01_TheStartCopiesTheSellersLiveListingCopy_ItsOwnEditsIncluded_Version0_CopiedFromAndListingCopyId_Marked()
    {
        var (seller, listing, original, _) = await ListingWithCopyAsync();
        // The listing copy's own edit is what is copied, not the original.
        var listingCopy = await EditCopyOkAsync(seller.Client, OnListing(listing),
            """{"strategyBody":"Edited on the listing.","guardrails":{"maxRounds":9,"acceptedTerms":["Pick-up only","Cash"]}}""");

        var negotiation = await StartAsync(listing);

        Assert.True(await MarkedAsync(_factory, negotiation));
        var copy = await AssertAttachedAndAppliesAsync(seller.Client, negotiation);
        Assert.NotEqual(IdOf(listingCopy), IdOf(copy));
        Assert.Equal(ContentOf(listingCopy), ContentOf(copy));
        Assert.Equal("Edited on the listing.", copy.GetProperty("strategyBody").GetString());
        Assert.Equal(0u, copy.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("updatedAt").ValueKind);
        var from = copy.GetProperty("copiedFrom");
        // T63d (T63-28): copiedFrom gains default, null on a start copy.
        Assert.Equal(["strategyId", "version", "state", "listingCopyId", "default"], from.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, from.GetProperty("default").ValueKind);
        Assert.Equal(original, from.GetProperty("strategyId").GetGuid());
        Assert.Equal(listingCopy.GetProperty("copiedFrom").GetProperty("version").GetUInt32(), from.GetProperty("version").GetUInt32());
        Assert.Equal(listingCopy.GetProperty("copiedFrom").GetProperty("state").GetString(), from.GetProperty("state").GetString());
        Assert.Equal(IdOf(listingCopy), from.GetProperty("listingCopyId").GetGuid());

        // The stored row: the seller's, on the negotiation, attached at the negotiation's start time.
        var row = Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation));
        var stored = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));
        Assert.Equal((StrategyTargetKind.Negotiation, IdOf(listingCopy), 0u), (row.TargetKind, row.SourceCopyId, row.Version));
        Assert.Equal(StrategyRules.ToStoredInstant(stored.CreatedAt), row.AttachedAt);
        Assert.Equal((DateTimeOffset?)null, row.UpdatedAt);
        Assert.Null(row.EndsAfterMinutes);

        // The listing copy itself is untouched.
        Assert.Equal(listingCopy.GetRawText(), (await ReadTargetAsync(seller.Client, OnListing(listing))).GetProperty("copy").GetRawText());
    }

    // A duration on the listing copy (written by T62e's assignment; here in the store) becomes the
    // negotiation's start time plus the duration on the start copy (2.2).
    [Fact]
    public async Task T62_01_AListingCopysDuration_BecomesTheStartTimePlusTheDuration()
    {
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync();
        await ReadAsync(_factory, db => db.AttachedStrategies.Where(a => a.Id == IdOf(listingCopy))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndsAfterMinutes, 90).SetProperty(a => a.LatestEndAt, (DateTimeOffset?)null)));

        var negotiation = await StartAsync(listing);

        var row = Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation));
        var stored = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));
        Assert.Equal(StrategyRules.ToStoredInstant(stored.CreatedAt).AddMinutes(90), row.LatestEndAt);
        Assert.Null(row.EndsAfterMinutes);
    }

    // A stored duration at either end of the range is used as it is; one outside it (which no call
    // writes: T62e refuses it) is held to the range, so the start never fails for it (security
    // review NIT 1, task document 4.3).
    [Theory]
    [InlineData(1, 1)]
    [InlineData(525_600, 525_600)]
    [InlineData(0, 1)]
    [InlineData(-2_000_000_000, 1)]
    [InlineData(int.MaxValue, 525_600)]
    public async Task T62_01_AListingCopysDuration_AtEitherEndOfTheRange_AndOutsideIt_TheStartNeverFails(int stored, int used)
    {
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync();
        await ReadAsync(_factory, db => db.AttachedStrategies.Where(a => a.Id == IdOf(listingCopy))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndsAfterMinutes, stored).SetProperty(a => a.LatestEndAt, (DateTimeOffset?)null)));

        var negotiation = await StartAsync(listing);

        var row = Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation));
        var started = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));
        Assert.Equal(StrategyRules.ToStoredInstant(started.CreatedAt).AddMinutes(used), row.LatestEndAt);
    }

    // The operator's owner move: the old owner's listing copy is detached (owner-moved) and never
    // copied; a start copies the new owner's listing copy, or none when the new owner has none.
    [Fact]
    public async Task T62_01_AfterTheOwnerMove_AStartCopiesTheNewOwnersListingCopy_NeverTheOldOwners()
    {
        var (oldOwner, listing, _, _) = await ListingWithCopyAsync();
        var newOwner = await PartyAsync("strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        using (var move = await NegotiationDealHelper.OwnerMoveAsync(_factory, listing, newOwner.Sub, session))
            Assert.Equal(HttpStatusCode.OK, move.StatusCode);
        Assert.Equal(AttachedStrategy.ReasonOwnerMoved, Assert.Single(await SideRowsAsync(_factory, oldOwner.Sub, listing)).DetachReason);

        // The new owner has no listing copy: no start copy for anyone (T63f: the new owner gets
        // its default copy instead; the old owner, no party, nothing).
        var none = await StartAsync(listing);
        Assert.True(await MarkedAsync(_factory, none));
        Assert.Empty(await SideRowsAsync(_factory, oldOwner.Sub, none));
        await AssertOnlyTheDefaultCopyAsync(newOwner, none);
        using (var close = await newOwner.Client.PostAsync($"/negotiations/{none}/close", null))
            Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        // The new owner attaches their own: a start copies it.
        var theirs = await AttachOkAsync(newOwner.Client, OnListing(listing), await CreateIdAsync(newOwner.Client, """{"name":"TEST the new owner's","strategyBody":"Mine."}"""));
        var negotiation = await StartAsync(listing);
        var copy = await AssertAttachedAndAppliesAsync(newOwner.Client, negotiation);
        Assert.Equal(IdOf(theirs), copy.GetProperty("copiedFrom").GetProperty("listingCopyId").GetGuid());
        Assert.Equal("TEST the new owner's", copy.GetProperty("name").GetString());
        Assert.Empty(await SideRowsAsync(_factory, oldOwner.Sub, negotiation));
    }

    // ---- T62-02 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_02_NoListingCopy_NoStartCopy_Marked_NothingApplies_ACopyAttachedAfterwardsNeverApplies()
    {
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiation = await StartAsync(listing);

        // T63f (T63-28): no start copy, but the seller's default copy, which applies; a listing
        // copy attached afterwards never applies, and the default copy stays as it was.
        Assert.True(await MarkedAsync(_factory, negotiation));
        await AssertOnlyTheDefaultCopyAsync(seller, negotiation);
        var given = RowOf(Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation)));

        await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, ListingOriginal), ListingEnd);
        await AssertOnlyTheDefaultCopyAsync(seller, negotiation);
        Assert.Equal(given, RowOf(Assert.Single(await SideRowsAsync(_factory, seller.Sub, negotiation))));

        // With no copy there, written to the store as the previous release left it: nothing applies.
        await WithoutDefaultCopiesAsync(_factory, negotiation);
        await AssertNothingOnAsync(seller.Client, negotiation);
    }

    [Fact]
    public async Task T62_02_AnEditAReplaceAndADetachOfTheListingCopyAfterTheStart_LeaveTheStartCopyAsItWas_ALaterStartGetsTheEdit()
    {
        var (seller, listing, _, _) = await ListingWithCopyAsync();
        var negotiation = await StartAsync(listing);
        var before = RowOf((await LiveOnAsync(seller.Sub, negotiation))!);
        var read = (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached").GetRawText();

        // An edit of the listing copy: the start copy is as it was; a second start gets the edit.
        var edited = await EditCopyOkAsync(seller.Client, OnListing(listing), """{"name":"TEST edited on the listing"}""");
        Assert.Equal(before, RowOf((await LiveOnAsync(seller.Sub, negotiation))!));
        var second = await StartAsync(listing);
        var secondCopy = await AssertAttachedAndAppliesAsync(seller.Client, second);
        Assert.Equal(ContentOf(edited), ContentOf(secondCopy));
        Assert.Equal("TEST edited on the listing", secondCopy.GetProperty("name").GetString());

        // A replace and a detach of the listing copy: neither start copy changes.
        var secondRow = RowOf((await LiveOnAsync(seller.Sub, second))!);
        await AttachOkAsync(seller.Client, OnListing(listing), await CreateIdAsync(seller.Client, """{"name":"TEST another","strategyBody":"Another."}"""));
        using (var detach = await DetachAsync(seller.Client, OnListing(listing)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);

        Assert.Equal(before, RowOf((await LiveOnAsync(seller.Sub, negotiation))!));
        Assert.Equal(secondRow, RowOf((await LiveOnAsync(seller.Sub, second))!));
        Assert.Equal(read, (await ReadTargetAsync(seller.Client, OnNegotiation(negotiation))).GetProperty("attached").GetRawText());
        await AssertAttachedAndAppliesAsync(seller.Client, negotiation);

        // And a start after the detach gets no start copy: T63f (T63-28), the seller's default copy.
        var third = await StartAsync(listing);
        await AssertOnlyTheDefaultCopyAsync(seller, third);
    }

    // ---- T62-03 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_03_EachCopyStandsAlone_AnEditOfOneNegotiationsCopy_ChangesNeitherTheListingsNorAnothers_ADetachLeavesNone()
    {
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync();
        var first = await StartAsync(listing);
        var second = await StartAsync(listing);
        var listingRow = RowOf(Assert.Single(await SideRowsAsync(_factory, seller.Sub, listing)));
        var secondRow = RowOf((await LiveOnAsync(seller.Sub, second))!);

        var edited = await EditCopyOkAsync(seller.Client, OnNegotiation(first), """{"strategyBody":"Only on the first.","guardrails":{"maxRounds":2}}""");
        Assert.Equal("Only on the first.", edited.GetProperty("strategyBody").GetString());
        Assert.Equal(IdOf(listingCopy), edited.GetProperty("copiedFrom").GetProperty("listingCopyId").GetGuid());
        Assert.Equal(listingRow, RowOf(Assert.Single(await SideRowsAsync(_factory, seller.Sub, listing))));
        Assert.Equal(secondRow, RowOf((await LiveOnAsync(seller.Sub, second))!));

        // Point A: a detach of the negotiation's copy leaves none applying; the listing's does not
        // come back. T63f (T63 answer Q1, T63-28): the detach gives the seller its default copy,
        // the next version (the edit made the start copy version 1, so 2), which applies; never
        // the listing's.
        using (var detach = await DetachAsync(seller.Client, OnNegotiation(first)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        var given = (await LiveOnAsync(seller.Sub, first))!;
        Assert.Equal((StrategyDefaultKind.Platform, 2u), (given.DefaultKind, given.Version));
        Assert.Equal(given.Id, IdOf(await AssertAttachedAndAppliesAsync(seller.Client, first)));
        Assert.Equal(listingRow, RowOf(Assert.Single(await SideRowsAsync(_factory, seller.Sub, listing))));
        Assert.Equal(secondRow, RowOf((await LiveOnAsync(seller.Sub, second))!));
    }

    // A start copy is never an unchanged copy of its original (2.2): attaching that original,
    // unchanged since, to the negotiation makes a new copy and replaces the start copy.
    [Fact]
    public async Task T62_03_AttachingTheOriginalTheStartCopyCameFrom_UnchangedSince_MakesANewCopy_TheStartCopyReplaced()
    {
        var (seller, listing, original, _) = await ListingWithCopyAsync();
        var negotiation = await StartAsync(listing);
        var start = (await LiveOnAsync(seller.Sub, negotiation))!;

        var attached = await AttachOkAsync(seller.Client, OnNegotiation(negotiation), original);

        Assert.NotEqual(start.Id, IdOf(attached));
        Assert.Equal(1u, attached.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, attached.GetProperty("copiedFrom").GetProperty("listingCopyId").ValueKind);
        var rows = await SideRowsAsync(_factory, seller.Sub, negotiation);
        Assert.Equal([(start.Id, AttachedStrategy.ReasonReplaced), (IdOf(attached), (string?)null)], rows.Select(r => (r.Id, r.DetachReason)).ToArray());

        // Attaching it again now is T21's unchanged copy: the same copy, no new row.
        var again = await AttachOkAsync(seller.Client, OnNegotiation(negotiation), original);
        Assert.Equal(IdOf(attached), IdOf(again));
        Assert.Equal(2, (await SideRowsAsync(_factory, seller.Sub, negotiation)).Count);
    }

    // ---- T62-04 -------------------------------------------------------------------------------

    [Fact]
    public async Task T62_04_StoredValuesCopiedAsTheyAre_AnEndTimeThatPassed_And20AcceptedTerms()
    {
        var terms = Enumerable.Range(1, 20).Select(i => $"Term {i}").ToArray();
        var original = JsonSerializer.Serialize(new
        {
            name = "TEST twenty terms",
            strategyBody = "Every term.",
            guardrails = new { maxRounds = 3, acceptedTerms = terms }
        });
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync(original,
            new { latestEndAt = "2031-01-31T10:00:00Z", noLimit = new[] { "lowestValue", "highestValue" } });
        var passed = StrategyRules.ToStoredInstant(DateTimeOffset.UtcNow.AddDays(-3));
        await ReadAsync(_factory, db => db.AttachedStrategies.Where(a => a.Id == IdOf(listingCopy))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LatestEndAt, passed)));

        var negotiation = await StartAsync(listing);

        var row = (await LiveOnAsync(seller.Sub, negotiation))!;
        var source = Assert.Single(await SideRowsAsync(_factory, seller.Sub, listing));
        Assert.Equal(passed, row.LatestEndAt);
        Assert.Equal(source.AcceptedTermsJson, row.AcceptedTermsJson);
        Assert.Equal(source.Guardrails, row.Guardrails);
        var copy = await AssertAttachedAndAppliesAsync(seller.Client, negotiation);
        Assert.Equal(terms, copy.GetProperty("guardrails").GetProperty("acceptedTerms").EnumerateArray().Select(t => t.GetString()!).ToArray());
    }

    private static readonly Regex AnyId = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private static readonly Regex AnyTime = new("\\d{4}-\\d{2}-\\d{2}T[0-9:.]+(Z|[+-]\\d{2}:\\d{2})?", RegexOptions.Compiled);

    private static string Normalised(string text) => AnyTime.Replace(AnyId.Replace(text, "(id)"), "(time)");

    private static async Task<string> AnswerOfAsync(HttpResponseMessage response)
        => $"{(int)response.StatusCode} {Normalised(response.Headers.Location?.ToString() ?? "(no Location)")} {Normalised(await response.Content.ReadAsStringAsync())}";

    // The start's answer, its Location and its refusals are the same with or without a listing copy.
    [Fact]
    public async Task T62_04_TheStartsStatusBodyLocationAndRefusals_AreTheSameWithOrWithoutAListingCopy()
    {
        var seller = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var with = await ListingTestHarness.CreateIdAsync(seller.Client);
        var without = await ListingTestHarness.CreateIdAsync(seller.Client);
        await AttachOkAsync(seller.Client, OnListing(with), await CreateIdAsync(seller.Client, ListingOriginal), ListingEnd);

        var answers = new Dictionary<Guid, List<string>>();
        foreach (var listing in new[] { with, without })
        {
            var list = answers[listing] = [];
            using (var start = await NegotiationStartHelper.StartAsync(buyer.Client, listing))
            {
                Assert.Equal(HttpStatusCode.Created, start.StatusCode);
                list.Add(await AnswerOfAsync(start));
            }

            // Refused: a second start by the same buyer (a live negotiation), and the owner's own.
            using (var again = await NegotiationStartHelper.StartAsync(buyer.Client, listing))
                list.Add(await AnswerOfAsync(again));
            using (var own = await NegotiationStartHelper.StartAsync(seller.Client, listing, "sell"))
                list.Add(await AnswerOfAsync(own));
            Assert.All(list.Skip(1), a => Assert.False(a.StartsWith("201", StringComparison.Ordinal), a));
        }

        Assert.Equal(answers[without], answers[with]);
        Assert.DoesNotContain(answers[with], a => a.StartsWith("201", StringComparison.Ordinal) && a.Contains("strateg", StringComparison.OrdinalIgnoreCase));
        // One start copy (with the listing copy); T63f (T63-05): and one default copy (without it).
        var onNegotiations = (await CopyRowsAsync(_factory, seller.Sub)).Where(r => r.TargetKind == StrategyTargetKind.Negotiation).ToList();
        Assert.Equal(2, onNegotiations.Count);
        Assert.Single(onNegotiations, r => r.SourceCopyId is not null && r.DefaultKind == StrategyDefaultKind.None);
        Assert.Single(onNegotiations, r => r.SourceCopyId is null && r.DefaultKind == StrategyDefaultKind.Platform);
    }

    /// <summary>A policy that denies every action on <c>StrategyAttachment</c> for every principal.</summary>
    private sealed class DenyingAttachments(IFieldPolicy inner) : IFieldPolicy
    {
        public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
            => fieldClass != FieldClass.StrategyAttachment && inner.Evaluate(principal, fieldClass, action, resourceContext);

        public bool IsRegistered(FieldClass fieldClass) => inner.IsRegistered(fieldClass);
    }

    // The start copy is the engine's: the policy is not asked for it (2.2).
    [Fact]
    public async Task T62_04_APolicyDenyingStrategyAttachmentToEveryone_DoesNotStopTheStartCopy()
    {
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingAttachments(new FieldPolicy()));
        }));
        using var client = ListingTestHarness.ClientOf(host, buyer);

        var negotiation = await NegotiationStartHelper.StartIdAsync(client, listing);

        var row = (await LiveOnAsync(seller.Sub, negotiation))!;
        Assert.Equal(IdOf(listingCopy), row.SourceCopyId);
        Assert.True(await MarkedAsync(_factory, negotiation));
    }

    // ---- T62-05: strategyId at the start (T62b) ------------------------------------------------

    // The buyer names one of their originals at the start: the buyer's side gets a copy of it, made
    // in the start's transaction beside the seller's start copy; the buyer reads it, the seller
    // does not; it is listed under the original; attaching the same unchanged original again, with
    // the same parameters, changes nothing.
    [Fact]
    public async Task T62_05_StrategyIdAtTheStart_TheBuyersCopyEqualsTheOriginal_Version0_ShownToTheBuyerOnly_Listed_TheSameAttachedAgainChangesNothing()
    {
        var (seller, listing, _, listingCopy) = await ListingWithCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var original = await CreateIdAsync(buyer.Client, ListingOriginal);
        var originalAnswer = await GetAsync(buyer.Client, original);

        var started = await NegotiationStartHelper.StartWithStrategyOkAsync(buyer.Client, listing, original);
        var negotiation = started.GetProperty("id").GetGuid();

        // The start's answer: the negotiation as built, with no strategy member and no defaultsNotSaved.
        Assert.DoesNotContain(started.EnumerateObject(), p => p.Name.Contains("strateg", StringComparison.OrdinalIgnoreCase) || p.Name == "defaultsNotSaved");
        Assert.True(await MarkedAsync(_factory, negotiation));

        // The buyer's copy: the original's content, version 0, never edited, copied from the
        // original at its version, no listingCopyId; it is the one that applies to the buyer.
        var copy = await AssertAttachedAndAppliesAsync(buyer.Client, negotiation);
        Assert.Equal(ContentOf(originalAnswer), ContentOf(copy));
        Assert.Equal(0u, copy.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, copy.GetProperty("updatedAt").ValueKind);
        var from = copy.GetProperty("copiedFrom");
        Assert.Equal(original, from.GetProperty("strategyId").GetGuid());
        Assert.Equal(originalAnswer.GetProperty("version").GetUInt32(), from.GetProperty("version").GetUInt32());
        Assert.Equal("same", from.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, from.GetProperty("listingCopyId").ValueKind);

        // Stored: the buyer's, on the negotiation, attached at the negotiation's start time.
        var row = Assert.Single(await SideRowsAsync(_factory, buyer.Sub, negotiation));
        var stored = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));
        Assert.Equal((StrategyTargetKind.Negotiation, (Guid?)null, 0u, original), (row.TargetKind, row.SourceCopyId, row.Version, row.SourceStrategyId));
        Assert.Equal(StrategyRules.ToStoredInstant(stored.CreatedAt), row.AttachedAt);

        // The seller reads their own start copy, nothing of the buyer's.
        var sellers = await ReadTargetAsync(seller.Client, OnNegotiation(negotiation));
        Assert.Equal(IdOf(listingCopy), sellers.GetProperty("attached").GetProperty("copiedFrom").GetProperty("listingCopyId").GetGuid());
        Assert.DoesNotContain(row.Id.ToString(), sellers.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(original.ToString(), sellers.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Listed among the original's copies, as an attached copy is.
        var link = Assert.Single((await GetAsync(buyer.Client, original)).GetProperty("copies").EnumerateArray());
        Assert.Equal((row.Id, negotiation), (link.GetProperty("copyId").GetGuid(), link.GetProperty("negotiationId").GetGuid()));
        Assert.Equal(JsonValueKind.Null, link.GetProperty("listingCopyId").ValueKind);

        // The same unchanged original attached again with the same parameters: nothing changes.
        var again = await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), original);
        Assert.Equal(row.Id, IdOf(again));
        Assert.Equal(RowOf(row), RowOf(Assert.Single(await SideRowsAsync(_factory, buyer.Sub, negotiation))));
    }

    // A listing with no copy: only the buyer's copy is made; the seller's side has none.
    [Fact]
    public async Task T62_05_StrategyIdOnAListingWithNoCopy_OnlyTheBuyersCopy()
    {
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var buyer = await PartyAsync("strategy-buyer");
        var original = await CreateIdAsync(buyer.Client, ListingOriginal);

        var negotiation = (await NegotiationStartHelper.StartWithStrategyOkAsync(buyer.Client, listing, original)).GetProperty("id").GetGuid();

        Assert.Equal(StrategyDefaultKind.None, Assert.Single(await SideRowsAsync(_factory, buyer.Sub, negotiation)).DefaultKind);
        // T63f (T63-04, T63-28): the seller's side has no start copy, but its default copy.
        await AssertOnlyTheDefaultCopyAsync(seller, negotiation);
    }

    /// <summary>A policy that denies Write on <c>StrategyAttachment</c> for every principal, and nothing else.</summary>
    private sealed class DenyingAttachmentWrites(IFieldPolicy inner) : IFieldPolicy
    {
        public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
            => !(fieldClass == FieldClass.StrategyAttachment && action == FieldAction.Write) && inner.Evaluate(principal, fieldClass, action, resourceContext);

        public bool IsRegistered(FieldClass fieldClass) => inner.IsRegistered(fieldClass);
    }

    // T62-07: the policy asked for Write on StrategyAttachment when strategyId is sent (2.4):
    // denied, 404 "Strategy not found." and nothing stored; a start without strategyId is not
    // affected, and still gets its start copy.
    [Fact]
    public async Task T62_07_APolicyDenyingWriteOnStrategyAttachment_MakesTheStartWithStrategyId404_NothingStored()
    {
        var (seller, listing, _, _) = await ListingWithCopyAsync();
        var buyer = await PartyAsync("strategy-buyer");
        var original = await CreateIdAsync(buyer.Client, ListingOriginal);
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingAttachmentWrites(new FieldPolicy()));
        }));
        using var client = ListingTestHarness.ClientOf(host, buyer);

        using (var refused = await NegotiationStartHelper.StartWithStrategyAsync(client, listing, original, NeutralParameters(original)))
            await AssertErrorAsync(refused, HttpStatusCode.NotFound, Dealoware.Api.Endpoints.StrategyCopyEndpoints.StrategyNotFound);
        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Empty(await CopyRowsAsync(_factory, buyer.Sub));

        var negotiation = await NegotiationStartHelper.StartIdAsync(client, listing);
        Assert.NotNull(await LiveOnAsync(seller.Sub, negotiation));
        // T63f (T63-28, task document 2.2): the buyer's default copy, made by the engine without
        // asking the policy, as the start copy is; no copy of the named original.
        var buyers = Assert.Single(await CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal((StrategyDefaultKind.Platform, negotiation), (buyers.DefaultKind, buyers.TargetId));
    }

    // T62-07 (T62b's review): with saveAsMyDefaults true, the start also asks Read and Write on
    // StrategyDefaults, as an attach does: either denied, 404 "Strategy not found." and nothing
    // stored, no profile row; without the save the same start is made.
    [Theory]
    [InlineData(FieldAction.Read)]
    [InlineData(FieldAction.Write)]
    public async Task T62_07_APolicyDenyingStrategyDefaults_MakesTheStartThatSaves404_NothingStored_NoProfileRow(FieldAction denied)
    {
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var buyer = await PartyAsync("strategy-buyer");
        var original = await CreateIdAsync(buyer.Client, """{"name":"TEST none"}""");
        var parameters = new { endsAfterMinutes = 60, lowestValue = 10, highestValue = 20, currency = "EUR" };
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), denied, FieldClass.StrategyDefaults));
        }));
        using var client = ListingTestHarness.ClientOf(host, buyer);

        using (var refused = await NegotiationStartHelper.StartWithStrategyAsync(client, listing, original, parameters, saveAsMyDefaults: true))
            await AssertErrorAsync(refused, HttpStatusCode.NotFound, Dealoware.Api.Endpoints.StrategyCopyEndpoints.StrategyNotFound);
        Assert.Equal(0, await ListingTestHarness.NegotiationCountAsync(_factory, listing));
        Assert.Empty(await CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal(0, await ProfileRowCountAsync(buyer.Sub));

        // Without the save, the same start is made, and still writes no profile row.
        await NegotiationStartHelper.StartWithStrategyOkAsync(client, listing, original, parameters);
        Assert.Single(await CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal(0, await ProfileRowCountAsync(buyer.Sub));
    }

    /// <summary>How many profile defaults rows the participant has: 0 or 1.</summary>
    private Task<int> ProfileRowCountAsync(string sub)
        => ReadAsync(_factory, db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == sub
                select d)
            .CountAsync());

    // ---- T62-15 -------------------------------------------------------------------------------

    /// <summary>The original's <c>copies</c>, by <c>GET /strategies/{id}</c>.</summary>
    private static async Task<List<JsonElement>> CopiesOfAsync(HttpClient owner, Guid original)
        => (await GetAsync(owner, original)).GetProperty("copies").EnumerateArray().ToList();

    [Theory]
    [InlineData(NegotiationStatus.Agreed)]
    [InlineData(NegotiationStatus.Closed)]
    [InlineData(NegotiationStatus.Expired)]
    public async Task T62_15_AnOriginalsCopies_AStartCopyListedWithListingCopyId_WhileOpenOrPaused_NotOnceEnded(NegotiationStatus ended)
    {
        var (seller, listing, original, listingCopy) = await ListingWithCopyAsync();
        var negotiation = await StartAsync(listing);
        var start = (await LiveOnAsync(seller.Sub, negotiation))!;

        // Open: the listing copy and the start copy, oldest first, each with listingCopyId.
        var links = await CopiesOfAsync(seller.Client, original);
        Assert.Equal([IdOf(listingCopy), start.Id], links.Select(l => l.GetProperty("copyId").GetGuid()).ToArray());
        Assert.Equal(JsonValueKind.Null, links[0].GetProperty("listingCopyId").ValueKind);
        Assert.Equal(["copyId", "negotiationId", "attachedAt", "updatedAt", "listingCopyId"], links[1].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(negotiation, links[1].GetProperty("negotiationId").GetGuid());
        Assert.Equal(IdOf(listingCopy), links[1].GetProperty("listingCopyId").GetGuid());

        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        Assert.Equal(2, (await CopiesOfAsync(seller.Client, original)).Count);

        // Soft-deleted while Paused: no longer listed; listed again once the mark is taken away.
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));
        Assert.Equal([IdOf(listingCopy)], (await CopiesOfAsync(seller.Client, original)).Select(l => l.GetProperty("copyId").GetGuid()).ToArray());
        await ReadAsync(_factory, db => db.Negotiations.Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, (DateTimeOffset?)null)));
        Assert.Equal(2, (await CopiesOfAsync(seller.Client, original)).Count);

        // Ended: the start copy is live still, but no longer listed; the listing copy is.
        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, ended);
        Assert.Null((await LiveOnAsync(seller.Sub, negotiation))!.DetachedAt);
        Assert.Equal([IdOf(listingCopy)], (await CopiesOfAsync(seller.Client, original)).Select(l => l.GetProperty("copyId").GetGuid()).ToArray());
    }

    // A copy made by attaching stays listed as in T21, whatever the negotiation's status.
    [Fact]
    public async Task T62_15_AnAttachedCopyOnANegotiation_StaysListedOnceItEnded_AsInT21()
    {
        var seller = await PartyAsync("strategy-seller");
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client);
        var negotiation = await StartAsync(listing);
        var original = await CreateIdAsync(seller.Client, ListingOriginal);
        var copy = await AttachOkAsync(seller.Client, OnNegotiation(negotiation), original);

        await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, NegotiationStatus.Closed);

        var link = Assert.Single(await CopiesOfAsync(seller.Client, original));
        Assert.Equal(IdOf(copy), link.GetProperty("copyId").GetGuid());
        Assert.Equal(JsonValueKind.Null, link.GetProperty("listingCopyId").ValueKind);
    }
}

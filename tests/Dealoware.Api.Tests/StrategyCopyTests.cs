using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21b (E5.2, question 3, points C and D, task document 2.4, 2.8, 3.1 to 3.4): a copy is edited
/// on its target alone, and the original and its copies never change each other, on both
/// databases (the PostgreSQL CI job runs this class by name). T21-14 and T21-15, the copies' part
/// of T21-03 to T21-05, and the copy edit's part of T21-18.
/// </summary>
[Collection("WebAppTests")]
public class StrategyCopyTests
{
    private const string Full = """
        {
          "name": "TEST bikes",
          "strategyBody": "Open at the asking price.",
          "guardrails": {
            "lowestValue": 80, "highestValue": 120.5, "currency": "USD", "maxRounds": 6,
            "acceptNeedsOwner": false,
            "acceptedTerms": ["Pick-up only", "Cash on collection"], "stricterAfterDeal": true
          }
        }
        """;

    /// <summary>
    /// T62 (T62-24): <see cref="Full"/>'s end time, a date, given at the attach as its parameter
    /// (an original keeps no date), so each copy holds all eight guardrails as under T21.
    /// </summary>
    private static readonly object FullEnd = new { latestEndAt = "2031-01-31T10:00:00+02:00" };

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyCopyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private Task<ListingParty> PartyAsync(string role = "strategy-owner") => ListingTestHarness.RegisterAsync(_factory, role);

    /// <summary>An owner with an original (every guardrail set) and its copy on a listing of theirs.</summary>
    private async Task<(ListingParty Owner, Guid Listing, Guid Original, JsonElement Copy)> CopiedAsync()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var original = await CreateIdAsync(owner.Client, Full);
        var copy = await AttachOkAsync(owner.Client, OnListing(listing), original, FullEnd);
        return (owner, listing, original, copy);
    }

    // ---- T21-03, on a copy --------------------------------------------------------------------

    /// <summary>
    /// An original's refusals (T21-03, with T62's), as a copy's edit gives them: a copy keeps its
    /// end time as a date (refused when not after the request, T21-04) or, on a listing, as a
    /// duration, not both (T62, task document 2.14).
    /// </summary>
    public static TheoryData<string, string> CopyRefusals()
    {
        var data = new TheoryData<string, string>();
        foreach (var row in StrategyGuardrailTests.Refusals())
        {
            var (guardrails, message) = ((string)row[0], (string)row[1]);
            if (message != StrategyRules.LatestEndAtNotOnStrategy)
                data.Add(guardrails, message);
        }

        data.Add("""{"latestEndAt":"2020-01-01T00:00:00Z"}""", StrategyRules.LatestEndAtNotAfterNow);
        data.Add("""{"latestEndAt":"2031-01-01T00:00:00Z","endsAfterMinutes":60}""", StrategyRules.EndTimeBothForms);
        return data;
    }

    [Theory]
    [MemberData(nameof(CopyRefusals))]
    public async Task T21_03_EachRefusal_OnAPatchOfACopy_Is400_WithItsMessage_NothingChanged(string guardrails, string message)
    {
        var (owner, listing, _, _) = await CopiedAsync();
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));

        using var response = await EditCopyAsync(owner.Client, OnListing(listing), """{"name":"Refused","guardrails":""" + guardrails + "}");

        Assert.Equal([message], await FaultsOfAsync(response));
        Assert.Equal(before, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));
    }

    [Fact]
    public async Task T21_03_OnACopy_EveryFaultListedTogether_NameAndBodyCountedAsPostgreSqlCounts_AndU0000Refused()
    {
        var (owner, listing, _, _) = await CopiedAsync();
        var path = OnListing(listing);
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));

        using (var all = await EditCopyAsync(owner.Client, path, JsonSerializer.Serialize(new
               {
                   name = new string('n', 501),
                   strategyBody = new string('b', 10_001),
                   guardrails = new { lowestValue = -1, currency = "US", maxRounds = 0, acceptedTerms = new[] { "", "a@example.com" } },
                   version = -1,
               })))
        {
            Assert.Equal(
                new[]
                {
                    StrategyRules.VersionNotAWholeNumber, StrategyRules.NameTooLong, StrategyRules.BodyTooLong,
                    StrategyRules.ValueNegative("lowestValue"), StrategyRules.CurrencyNotThreeLetters, StrategyRules.MaxRoundsOutOfRange,
                    StrategyRules.TermEmpty(0), StrategyRules.TermRefused(1, OfferTerms.ContactDetails),
                }.Order(StringComparer.Ordinal),
                (await FaultsOfAsync(all)).Order(StringComparer.Ordinal));
        }

        using (var nul = await EditCopyAsync(owner.Client, path, JsonSerializer.Serialize(new { name = "a\0b", strategyBody = "\0" })))
            Assert.Equal([StrategyRules.NameHasNul, StrategyRules.BodyHasNul], await FaultsOfAsync(nul));
        using (var version = await EditCopyAsync(owner.Client, path, """{"version":4294967296}"""))
            Assert.Equal([StrategyRules.VersionNotAWholeNumber], await FaultsOfAsync(version));
        Assert.Equal(before, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));

        // 500 and 10,000 characters outside the Basic Multilingual Plane (two UTF-16 units each) pass.
        string Repeat(int n) => string.Concat(Enumerable.Repeat("\U0001F600", n));
        var edited = await EditCopyOkAsync(owner.Client, path, JsonSerializer.Serialize(new { name = Repeat(500), strategyBody = Repeat(10_000) }));
        Assert.Equal(Repeat(500), edited.GetProperty("name").GetString());
        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((Repeat(500), Repeat(10_000)), (row.Name, row.StrategyBody));
        using (var over = await EditCopyAsync(owner.Client, path, JsonSerializer.Serialize(new { name = Repeat(501) })))
            Assert.Equal([StrategyRules.NameTooLong], await FaultsOfAsync(over));
    }

    // ---- T21-04, on a copy --------------------------------------------------------------------

    [Fact]
    public async Task T21_04_OnACopy_APassedEndTimeIsRefusedOnlyWhenSentAsAnotherInstant_AndADateGivenAtAnAttachMustBeAfterTheRequest()
    {
        await using var host = new SpeedWebApplicationFactory();
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var first = await ListingTestHarness.CreateIdAsync(owner.Client);
        var second = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Second item"));
        var end = StrategyRules.ToStoredInstant(host.Clock.GetUtcNow().AddHours(1));
        // T62 (task document 2.14): the end time is a parameter of the attach, not of the original.
        var id = await CreateIdAsync(owner.Client, JsonSerializer.Serialize(new { name = "Ends soon", guardrails = new { maxRounds = 4 } }));
        await AttachOkAsync(owner.Client, OnListing(first), id, new { latestEndAt = end, noLimit = new[] { "lowestValue", "highestValue" } });

        host.Clock.Move(TimeSpan.FromHours(2));

        // T62 (T62-26): a date given at an attach must be after the request, as on an edit; an
        // original holds no date, so none can have passed.
        using (var late = await AttachAsync(owner.Client, OnListing(second), id, new { latestEndAt = end, noLimit = new[] { "lowestValue", "highestValue" } }))
            Assert.Equal([StrategyRules.LatestEndAtNotAfterNow], await FaultsOfAsync(late));
        Assert.Empty(await SideRowsAsync(host, owner.Sub, second));

        var path = OnListing(first);
        // A PATCH of the name alone: the guardrails are not sent, so the end time is not checked.
        Assert.Equal(end, (await EditCopyOkAsync(owner.Client, path, """{"name":"Renamed"}""")).GetProperty("guardrails").GetProperty("latestEndAt").GetDateTimeOffset());

        // A PATCH that sends back the guardrails it read, the same instant written with another offset.
        var read = CopyIn(await ReadTargetAsync(owner.Client, path));
        var sentBack = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(read.GetProperty("guardrails").GetRawText())!;
        sentBack["latestEndAt"] = JsonSerializer.SerializeToElement(end.ToOffset(TimeSpan.FromHours(-5)));
        var kept = await EditCopyOkAsync(owner.Client, path, JsonSerializer.Serialize(new { guardrails = sentBack }));
        Assert.Equal(end, kept.GetProperty("guardrails").GetProperty("latestEndAt").GetDateTimeOffset());
        Assert.Equal(4, kept.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());

        // Another passed time is refused; nothing changes.
        using (var other = await EditCopyAsync(owner.Client, path, JsonSerializer.Serialize(new { guardrails = new { latestEndAt = end.AddMinutes(1) } })))
            Assert.Equal([StrategyRules.LatestEndAtNotAfterNow], await FaultsOfAsync(other));
        var row = Assert.Single(await SideRowsAsync(host, owner.Sub, first));
        Assert.Equal((end, 2u), (row.LatestEndAt!.Value, row.Version));
    }

    // ---- T21-05, on a copy --------------------------------------------------------------------

    [Fact]
    public async Task T21_05_OnACopy_PatchWithoutGuardrailsKeepsThem_NullKeepsThem_WithThemReplacesTheWholeSet()
    {
        var (owner, listing, _, _) = await CopiedAsync();
        var path = OnListing(listing);

        var body = await EditCopyOkAsync(owner.Client, path, """{"strategyBody":"New body"}""");
        Assert.Equal("TEST bikes", body.GetProperty("name").GetString());
        Assert.Equal("New body", body.GetProperty("strategyBody").GetString());
        Assert.Equal(6, body.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());

        var asNull = await EditCopyOkAsync(owner.Client, path, """{"guardrails":null}""");
        Assert.Equal(body.GetProperty("guardrails").GetRawText(), asNull.GetProperty("guardrails").GetRawText());

        var g = (await EditCopyOkAsync(owner.Client, path, """{"guardrails":{"maxRounds":3}}""")).GetProperty("guardrails");
        Assert.Equal(3, g.GetProperty("maxRounds").GetInt32());
        Assert.Equal(JsonValueKind.Null, g.GetProperty("lowestValue").ValueKind);
        Assert.Equal(JsonValueKind.Null, g.GetProperty("currency").ValueKind);
        Assert.True(g.GetProperty("acceptNeedsOwner").GetBoolean());
        Assert.Equal(0, g.GetProperty("acceptedTerms").GetArrayLength());
        Assert.False(g.GetProperty("stricterAfterDeal").GetBoolean());

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal(StrategyGuardrails.Default with { MaxRounds = 3 }, row.Guardrails);
        Assert.Null(row.AcceptedTermsJson);
        Assert.Equal(3u, row.Version);
    }

    // ---- T21-14 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_14_TheOriginalAndItsCopiesNeverChangeEachOther_EditsAndTheDelete()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var first = await ListingTestHarness.CreateIdAsync(owner.Client);
        var second = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body("Second item"));
        var side = await NegotiationDealHelper.SideAsync(owner, buyer, first);
        var id = await CreateIdAsync(owner.Client, Full);
        var paths = new[] { OnListing(first), OnListing(second), OnNegotiation(side.Negotiation) };
        foreach (var path in paths)
            await AttachOkAsync(owner.Client, path, id, FullEnd);
        // T63f (T63-28): the start gave the owner's side its default copy, which the attach
        // replaced; the three copies of the original are the side's other rows.
        async Task<List<AttachedStrategy>> OwnRowsAsync()
            => (await CopyRowsAsync(_factory, owner.Sub)).Where(r => r.DefaultKind == StrategyDefaultKind.None).ToList();
        var startDefault = RowOf(Assert.Single((await CopyRowsAsync(_factory, owner.Sub)).Where(r => r.DefaultKind != StrategyDefaultKind.None)));
        var rows = (await OwnRowsAsync()).Select(RowOf).ToList();
        Assert.Equal(3, rows.Count);

        // Editing the original changes none of the three; each says its original changed.
        using (var patch = await PatchAsync(owner.Client, id, """{"name":"Original edited","guardrails":{"maxRounds":1}}"""))
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        Assert.Equal(rows, (await OwnRowsAsync()).Select(RowOf).ToList());
        foreach (var path in paths)
        {
            var copy = CopyIn(await ReadTargetAsync(owner.Client, path));
            Assert.Equal("TEST bikes", copy.GetProperty("name").GetString());
            Assert.Equal(6, copy.GetProperty("guardrails").GetProperty("maxRounds").GetInt32());
            Assert.Equal("changed", copy.GetProperty("copiedFrom").GetProperty("state").GetString());
            Assert.Equal(0u, copy.GetProperty("copiedFrom").GetProperty("version").GetUInt32());
        }

        // Editing the copy on one listing changes neither the original nor the other two.
        var originalBefore = await StoredAsync(_factory, id);
        var edited = await EditCopyOkAsync(owner.Client, paths[0], """{"strategyBody":"Only here.","guardrails":{"maxRounds":2}}""");
        Assert.Equal("Only here.", edited.GetProperty("strategyBody").GetString());
        Assert.Equal("changed", edited.GetProperty("copiedFrom").GetProperty("state").GetString());
        var originalAfter = await StoredAsync(_factory, id);
        Assert.Equal((originalBefore!.Name, originalBefore.StrategyBody, originalBefore.Guardrails, originalBefore.Version, originalBefore.UpdatedAt),
            (originalAfter!.Name, originalAfter.StrategyBody, originalAfter.Guardrails, originalAfter.Version, originalAfter.UpdatedAt));
        var afterEdit = (await OwnRowsAsync()).Select(RowOf).ToList();
        Assert.NotEqual(rows[0], afterEdit[0]);
        Assert.Equal(rows.Skip(1), afterEdit.Skip(1));

        // The original's copies show the edit's time on the edited one only.
        var links = (await GetAsync(owner.Client, id)).GetProperty("copies").EnumerateArray().ToList();
        Assert.Equal(3, links.Count);
        Assert.Equal(edited.GetProperty("updatedAt").GetDateTimeOffset(), links.Single(l => l.GetProperty("copyId").GetGuid() == edited.GetProperty("copyId").GetGuid()).GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(2, links.Count(l => l.GetProperty("updatedAt").ValueKind == JsonValueKind.Null));
        Assert.Equal(side.Negotiation, Assert.Single(links, l => l.TryGetProperty("negotiationId", out _)).GetProperty("negotiationId").GetGuid());

        // Deleting the original: the three stay live and unchanged, and nothing of the negotiation changes.
        var snapshot = await NegotiationDealHelper.SnapshotAsync(_factory, first);
        var events = await ReadAsync(_factory, db => db.EngineEvents.CountAsync());
        using (var delete = await owner.Client.DeleteAsync($"/strategies/{id}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(afterEdit, (await OwnRowsAsync()).Select(RowOf).ToList());
        Assert.Equal(snapshot, await NegotiationDealHelper.SnapshotAsync(_factory, first));
        Assert.Equal(events, await ReadAsync(_factory, db => db.EngineEvents.CountAsync()));
        Assert.Equal("open", (await NegotiationDealHelper.StatusReadAsync(buyer.Client, side.Negotiation)).ToLowerInvariant());

        foreach (var path in paths)
        {
            var copy = CopyIn(await ReadTargetAsync(owner.Client, path));
            Assert.Equal("deleted", copy.GetProperty("copiedFrom").GetProperty("state").GetString());
        }

        // Still editable and detachable.
        Assert.Equal("Kept", (await EditCopyOkAsync(owner.Client, paths[1], """{"name":"Kept"}""")).GetProperty("name").GetString());
        using (var detach = await DetachAsync(owner.Client, paths[2]))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal([null, null, AttachedStrategy.ReasonDetached], (await OwnRowsAsync()).Select(r => r.DetachReason).ToArray());
        // T63f (2.12): the detach on the Open negotiation gave the side its default copy again;
        // the start's one stays as the attach left it.
        var defaults = (await CopyRowsAsync(_factory, owner.Sub)).Where(r => r.DefaultKind != StrategyDefaultKind.None).ToList();
        Assert.Equal(2, defaults.Count);
        Assert.Equal(startDefault, RowOf(defaults[0]));
        Assert.Equal((side.Negotiation, (string?)null), (defaults[1].TargetId, defaults[1].DetachReason));
    }

    // ---- T21-15 -------------------------------------------------------------------------------

    [Fact]
    public async Task T21_15_PatchOnAListingCopyAndANegotiationCopy_ChangesOnlyTheMembersGiven_AnswersTheEditedCopy()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var id = await CreateIdAsync(owner.Client, Full);

        foreach (var (path, target) in new[] { (OnListing(listing), listing), (OnNegotiation(negotiation), negotiation) })
        {
            var copy = await AttachOkAsync(owner.Client, path, id, FullEnd);

            JsonElement edited;
            using (var patch = await EditCopyAsync(owner.Client, path, """{"name":"Renamed here"}"""))
            {
                var answer = await JsonOfAsync(patch, HttpStatusCode.OK);
                Assert.Equal(target == listing ? ["listingId", "copy"] : ["negotiationId", "attached", "applies"], answer.EnumerateObject().Select(p => p.Name).ToArray());
                edited = CopyIn(answer);
                // T21c: on the negotiation, the edited copy is the one that applies to the owner's side.
                if (target == negotiation)
                    Assert.Equal(edited.GetProperty("copyId").GetGuid(), answer.GetProperty("applies").GetProperty("copyId").GetGuid());
            }

            Assert.Equal(copy.GetProperty("copyId").GetGuid(), edited.GetProperty("copyId").GetGuid());
            Assert.Equal("Renamed here", edited.GetProperty("name").GetString());
            Assert.Equal(copy.GetProperty("strategyBody").GetString(), edited.GetProperty("strategyBody").GetString());
            Assert.Equal(copy.GetProperty("guardrails").GetRawText(), edited.GetProperty("guardrails").GetRawText());
            Assert.Equal(copy.GetProperty("copiedFrom").GetRawText(), edited.GetProperty("copiedFrom").GetRawText());
            Assert.Equal(copy.GetProperty("attachedAt").GetDateTimeOffset(), edited.GetProperty("attachedAt").GetDateTimeOffset());
            // T63f (T63-28): on the negotiation the attach followed the start's default copy (version
            // 0, replaced), so the attach is version 1 and the edit 2.
            var version = target == listing ? 1u : 2u;
            Assert.Equal(version, edited.GetProperty("version").GetUInt32());
            Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("updatedAt").ValueKind);
            Assert.Equal(edited.GetRawText(), CopyIn(await ReadTargetAsync(owner.Client, path)).GetRawText());

            var row = Assert.Single((await SideRowsAsync(_factory, owner.Sub, target)).Where(r => r.DefaultKind == StrategyDefaultKind.None));
            Assert.Equal(("Renamed here", version, edited.GetProperty("updatedAt").GetDateTimeOffset()), (row.Name, row.Version, row.UpdatedAt!.Value));
        }

        // The original is untouched by either edit.
        var original = await StoredAsync(_factory, id);
        Assert.Equal(("TEST bikes", 0u), (original!.Name, original.Version));
    }

    [Fact]
    public async Task T21_15_TheVersion_Stale409WithTheLiveCopysVersion_Right200_Absent200()
    {
        var (owner, listing, _, _) = await CopiedAsync();
        var path = OnListing(listing);

        using (var right = await EditCopyAsync(owner.Client, path, """{"name":"v1","version":0}"""))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(right, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));
        foreach (var stale in new[] { 0, 2, 7 })
        {
            using var refused = await EditCopyAsync(owner.Client, path, $$"""{"name":"stale","version":{{stale}}}""");
            await AssertErrorAsync(refused, HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 1u);
        }

        Assert.Equal(before, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));
        Assert.Equal(2u, (await EditCopyOkAsync(owner.Client, path, """{"name":"no version"}""")).GetProperty("version").GetUInt32());
        Assert.Equal(3u, (await EditCopyOkAsync(owner.Client, path, """{"name":"v3","version":2}""")).GetProperty("version").GetUInt32());
    }

    [Fact]
    public async Task T21_15_NoLiveCopy_404NothingAttached_NeverAttachedOrDetached()
    {
        var owner = await PartyAsync();
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var path = OnListing(listing);

        using (var never = await EditCopyAsync(owner.Client, path, """{"name":"x"}"""))
            await AssertErrorAsync(never, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);

        await AttachOkAsync(owner.Client, path, await CreateIdAsync(owner.Client));
        using (var detach = await DetachAsync(owner.Client, path))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        var detached = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));

        using (var after = await EditCopyAsync(owner.Client, path, """{"name":"x","version":0}"""))
            await AssertErrorAsync(after, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
        Assert.Equal(detached, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));
    }

    [Fact]
    public async Task T21_15_OnACompletedListing_OrAnEndedNegotiation_409_AnothersListingOrANonParty_404NoBody()
    {
        var owner = await PartyAsync("strategy-seller");
        var buyer = await PartyAsync("strategy-buyer");
        var stranger = await PartyAsync("strategy-stranger");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        await AttachOkAsync(owner.Client, OnListing(listing), await CreateIdAsync(owner.Client));
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client));
        var rows = (await CopyRowsAsync(_factory, owner.Sub)).Concat(await CopyRowsAsync(_factory, buyer.Sub)).Select(RowOf).ToList();

        // Not theirs: 404 with no body, the same as for a target that does not exist.
        foreach (var (party, path) in new[] { (stranger, OnListing(listing)), (buyer, OnListing(listing)), (stranger, OnNegotiation(negotiation)) })
        {
            using var patch = await EditCopyAsync(party.Client, path, """{"name":"Not yours"}""");
            await AssertBare404Async(patch);
        }

        await ListingTestHarness.SetStatusAsync(_factory, listing, ListingStatus.Completed);
        using (var completed = await EditCopyAsync(owner.Client, OnListing(listing), """{"name":"Too late"}"""))
            await AssertErrorAsync(completed, HttpStatusCode.Conflict, StrategyCopyEndpoints.ListingCompleted);

        foreach (var status in new[] { NegotiationStatus.Agreed, NegotiationStatus.Closed, NegotiationStatus.Expired })
        {
            await NegotiationDealHelper.SetNegotiationStatusAsync(_factory, negotiation, status);
            using var ended = await EditCopyAsync(buyer.Client, OnNegotiation(negotiation), """{"name":"Too late"}""");
            await AssertErrorAsync(ended, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
        }

        Assert.Equal(rows, (await CopyRowsAsync(_factory, owner.Sub)).Concat(await CopyRowsAsync(_factory, buyer.Sub)).Select(RowOf).ToList());
    }

    [Fact]
    public async Task T21_15_OnANegotiationPastItsEndTime_409()
    {
        await using var host = new SpeedWebApplicationFactory();
        var owner = await SpeedTestSupport.RegisterAsync(host);
        var buyer = await SpeedTestSupport.RegisterAsync(host);
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, endsAt: host.Clock.GetUtcNow().AddHours(1));
        await AttachOkAsync(buyer.Client, OnNegotiation(negotiation), await CreateIdAsync(buyer.Client));

        host.Clock.Move(TimeSpan.FromHours(2));

        using (var late = await EditCopyAsync(buyer.Client, OnNegotiation(negotiation), """{"name":"Too late"}"""))
            await AssertErrorAsync(late, HttpStatusCode.Conflict, StrategyCopyEndpoints.NegotiationEnded);
        // T63f (T63-28): the attach followed the start's default copy (version 0), so it is version 1.
        var row = Assert.Single((await SideRowsAsync(host, buyer.Sub, negotiation)).Where(r => r.DetachedAt is null));
        Assert.Equal((1u, (DateTimeOffset?)null, StrategyDefaultKind.None), (row.Version, row.UpdatedAt, row.DefaultKind));
        Assert.Equal(NegotiationStatus.Open, (await host.ReadAsync(db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation))).Status);
    }

    [Fact]
    public async Task T21_15_AfterAReplace_OrADetachAndANewAttach_APatchNamingTheOldCopysVersion_Is409()
    {
        var (owner, listing, original, _) = await CopiedAsync();
        var path = OnListing(listing);
        var other = await CreateIdAsync(owner.Client);

        // Replaced: the new copy's version is 1, so a page holding the old copy's 0 is refused.
        Assert.Equal(1u, (await AttachOkAsync(owner.Client, path, other)).GetProperty("version").GetUInt32());
        using (var stale = await EditCopyAsync(owner.Client, path, """{"name":"From the old page","version":0}"""))
            await AssertErrorAsync(stale, HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 1u);

        // Detached, then attached again: version 2; a page holding 1 is refused.
        using (var detach = await DetachAsync(owner.Client, path))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(2u, (await AttachOkAsync(owner.Client, path, original)).GetProperty("version").GetUInt32());
        using (var stale = await EditCopyAsync(owner.Client, path, """{"name":"From the older page","version":1}"""))
            await AssertErrorAsync(stale, HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 2u);

        var live = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing), r => r.DetachedAt is null);
        Assert.Equal(("TEST bikes", 2u, (DateTimeOffset?)null), (live.Name, live.Version, live.UpdatedAt));
    }

    // The answer of a copy's PATCH reads the copy again after the commit: the original edited
    // after the PATCH read the copy (as "same") and before its transaction is answered "changed".
    [Fact]
    public async Task T21_14_ACopysPatchAnswer_ReadsTheOriginalsStateAfterTheCommit()
    {
        var (owner, listing, original, copy) = await CopiedAsync();
        Assert.Equal("same", copy.GetProperty("copiedFrom").GetProperty("state").GetString());
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new BeforeTransactionUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                async () =>
                {
                    using var patch = await PatchAsync(owner.Client, original, """{"name":"Original edited"}""");
                    Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
                }));
        }));
        using var client = ListingTestHarness.ClientOf(host, owner);

        var edited = await EditCopyOkAsync(client, OnListing(listing), """{"strategyBody":"Only here."}""");

        Assert.Equal("Only here.", edited.GetProperty("strategyBody").GetString());
        Assert.Equal("TEST bikes", edited.GetProperty("name").GetString());
        Assert.Equal("changed", edited.GetProperty("copiedFrom").GetProperty("state").GetString());
    }

    private sealed class BeforeTransactionUnitOfWork(IEngineUnitOfWork inner, Func<Task> beforeTransaction) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
        {
            await beforeTransaction();
            return await inner.ExecuteAsync(writeAsync, cancellationToken);
        }
    }

    // ---- T21-18, a copy's edit: the policy is asked for Write on the guardrails too ------------

    [Fact]
    public async Task T21_18_APolicyThatDeniesWritingGuardrails_RefusesTheCopyEdit_404NoBody_AttachAndDetachAskOnlyForTheAttachment()
    {
        var (owner, listing, original, _) = await CopiedAsync();
        var before = RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)));
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), FieldAction.Write, FieldClass.StrategyGuardrails));
        }));
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var patch = await EditCopyAsync(client, OnListing(listing), """{"name":"Changed"}"""))
            await AssertBare404Async(patch);
        Assert.Equal(before, RowOf(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing))));

        // Attaching and detaching ask the policy for StrategyAttachment only (task document 2.7).
        using (var detach = await DetachAsync(client, OnListing(listing)))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.Equal(1u, (await AttachOkAsync(client, OnListing(listing), original)).GetProperty("version").GetUInt32());
    }
}

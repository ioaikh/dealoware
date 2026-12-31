using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayLimitSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayStartSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

public sealed class DoorwayStartHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_start";
}

/// <summary>T67's shared steps: a start through the doorway, with or without T16's key.</summary>
internal static class DoorwayStartSupport
{
    public static object Start(Guid listing, string callerIntent = "buy") => new { artifactId = listing, callerIntent };

    public static Task<HttpResponseMessage> StartAtDoorwayAsync(HttpClient assistant, Guid listing, string callerIntent = "buy")
        => InvokeAsync(assistant, "start_negotiation", Start(listing, callerIntent));

    /// <summary>The answer of a start that took effect, checked.</summary>
    public static async Task<JsonElement> StartedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"start_negotiation: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement.Clone();
        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal("done", answer.GetProperty("outcome").GetString());
        Assert.Equal(DoorwayStarts.StartedText, answer.GetProperty("responseText").GetString());
        Assert.False(answer.TryGetProperty("negotiationId", out _));
        Assert.Equal("start_negotiation", answer.GetProperty("toolResult").GetProperty("toolName").GetString());
        Assert.Equal(0, answer.GetProperty("toolResult").GetProperty("strippedFieldCount").GetInt32());
        return answer;
    }

    /// <summary>A start through the doorway that takes effect; the negotiation's ID.</summary>
    public static async Task<Guid> StartOkAsync(HttpClient assistant, Guid listing, string callerIntent = "buy")
    {
        using var response = await StartAtDoorwayAsync(assistant, listing, callerIntent);
        return ByName(await StartedAsync(response))["negotiationId"].Value.GetGuid();
    }

    /// <summary>Makes a new original the party's own default (T63).</summary>
    public static async Task OwnDefaultAsync(DoorwayParty party, string original)
    {
        var id = await StrategyTestSupport.CreateIdAsync(party.Client, original);
        await OkAsync(StrategyTestSupport.SendAsync(party.Client, HttpMethod.Put, $"/strategies/{id}/default"));
    }
}

/// <summary>
/// T67 (E5.11; T67-01, T67-02, T67-03, T67-05): <c>start_negotiation</c> at the doorway. It stores
/// what <c>POST /negotiations</c> stores, row for row, but the assistant bot on the start's event;
/// every refusal of the route is given in the route's words; T16's key gives the first answer again
/// and one negotiation; the starter's side gets its owner's default strategy, or the platform's, and
/// the answer names what is not set; a member the tool does not take is refused by its name; a start
/// counts against the owner's daily starts, the safety limit and its side's daily calls. Runs on
/// SQLite, and in CI's PostgreSQL job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayStartTests : IClassFixture<DoorwayStartHost>
{
    private readonly DoorwayStartHost _host;

    public DoorwayStartTests(DoorwayStartHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    // ---- T67-01: what a start stores -----------------------------------------------------------

    /// <summary>Everything a start writes, each ID by its role and each time by its order.</summary>
    private Task<string> RowsOfStartAsync(Guid negotiation) => ReadAsync(_host, async db =>
    {
        var n = await db.Negotiations.AsNoTracking().SingleAsync(x => x.Id == negotiation);
        var lines = new List<string>
        {
            $"negotiation {n.PartyAParticipantId} {n.PartyBParticipantId} {n.PartyAIntent} {n.PartyBIntent} {n.Status} {n.StartsAt} {n.EndsAt} {n.UpdatedAt} "
            + $"{n.PausedAt} {n.Version} {n.StrategyCopiedAtStart} {n.StrategyDefaultsGiven} {n.PartyAContactEmail} {n.PartyBContactEmail}"
        };
        lines.AddRange((await db.AttachedStrategies.AsNoTracking().Where(a => a.TargetId == negotiation).ToListAsync())
            .OrderBy(a => a.OwnerParticipantId, StringComparer.Ordinal)
            .Select(a => $"copy {a.OwnerParticipantId} {a.TargetKind} {a.SourceStrategyId} {a.SourceVersion} {a.Name} {a.StrategyBody} {a.LowestValue} {a.HighestValue} "
                         + $"{a.Currency} {a.MaxRounds} {a.AcceptNeedsOwner} {a.AcceptedTermsJson} {a.StricterAfterDeal} {a.Version} {a.SourceCopyId is null} "
                         + $"{a.DefaultKind} {a.DefaultType} {a.NotSet} {a.AttachedAt == StrategyRules.ToStoredInstant(n.CreatedAt)}"));
        lines.AddRange((await db.NegotiationSideGoals.AsNoTracking().Where(g => g.NegotiationId == negotiation).ToListAsync())
            .Select(g => JsonSerializer.Serialize(g).Replace(negotiation.ToString(), "it", StringComparison.OrdinalIgnoreCase))
            .Select(g => System.Text.RegularExpressions.Regex.Replace(g, "\"[A-Za-z]*(At|Id)\":\"[^\"]*\"", "x"))
            .Order(StringComparer.Ordinal).Select(g => $"goal {g}"));
        lines.AddRange((await db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == negotiation).ToListAsync())
            .OrderBy(e => e.Sequence)
            .Select(e => $"event {e.Type} {e.ActorSub} {e.ActorKind} {e.Reason} {e.OfferId} {e.ArtifactId} {e.Amount} {e.EndsAt} {e.OrderGroup == $"n:{negotiation:D}"}"));
        lines.AddRange((await db.RequestReceipts.AsNoTracking().Where(r => r.NegotiationId == negotiation).ToListAsync())
            .Select(r => $"receipt {r.CallerSub} {r.OfferId}"));
        lines.Add($"offers {await db.Offers.CountAsync(o => o.NegotiationId == negotiation)} history {await db.OfferHistory.CountAsync(h => h.NegotiationId == negotiation)}");
        return string.Join("\n", lines);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T67_01_AStartAtTheDoorway_StoresTheRowsEventsAndCopiesOfTheRoutesStart_ButForTheMark(bool ownDefaults)
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        if (ownDefaults)
        {
            await OwnDefaultAsync(owner, """{"name":"TEST sell","strategyBody":"Hold.","guardrails":{"lowestValue":400,"currency":"USD"}}""");
            await OwnDefaultAsync(buyer, """{"name":"TEST buy","strategyBody":"Wait.","guardrails":{"highestValue":500,"currency":"USD"}}""");
        }

        Guid byHand;
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations") { Content = JsonContent.Create(Start(await CreateIdAsync(owner.Client))) })
        {
            request.Headers.Add("Idempotency-Key", "hand-" + TestIds.Letters(10));
            byHand = await CreatedIdAsync(buyer.Client.SendAsync(request));
        }

        Guid atDoorway;
        var listing = await CreateIdAsync(owner.Client);
        using (var response = await KeyedAsync(buyer.Assistant, "door-" + TestIds.Letters(10), "start_negotiation", Start(listing)))
            atDoorway = ByName(await StartedAsync(response))["negotiationId"].Value.GetGuid();

        var rows = await RowsOfStartAsync(atDoorway);
        Assert.Equal(await RowsOfStartAsync(byHand), rows);
        Assert.Equal(2, rows.Split('\n').Count(l => l.StartsWith("copy ", StringComparison.Ordinal)));
        Assert.Contains($"event {EngineEvent.NegotiationStarted} {buyer.Sub}", rows, StringComparison.Ordinal);

        // The marks alone differ: the assistant bot's, and the full bot's by hand.
        var started = Assert.Single(await EventsAsync(_host, atDoorway, EngineEvent.NegotiationStarted));
        Assert.Equal((buyer.BotId, (Guid?)null), (started.DoorwayBotId!.Value, started.FullBotId));
        Assert.Null(Assert.Single(await EventsAsync(_host, byHand, EngineEvent.NegotiationStarted)).DoorwayBotId);
        Assert.All((await EventTestSupport.EventsOfNegotiationAsync(_host, atDoorway)).Where(e => e.Id != started.Id), e => Assert.Null(e.DoorwayBotId));
    }

    [Fact]
    public async Task T67_01_TheRoutesOwnAnswers_AreLetterForLetterAsTheyWere()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        Guid id;
        using (var started = await buyer.Client.PostAsJsonAsync("/negotiations", Start(listing)))
        {
            var body = await PlatformTestSupport.JsonOf(started, HttpStatusCode.Created);
            id = body.GetProperty("id").GetGuid();
            Assert.Equal($"/negotiations/{id}", started.Headers.Location!.OriginalString);
            Assert.Equal(PublicStartMembers, body.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal((buyer.Sub, owner.Sub, "Open"),
                (body.GetProperty("partyAParticipantId").GetString(), body.GetProperty("partyBParticipantId").GetString(), body.GetProperty("status").GetString()));
        }

        // Each refusal, whole: the live negotiation is named, as it was.
        foreach (var (client, artifact, status, text) in new[]
                 {
                     (buyer.Client, listing, HttpStatusCode.Conflict, $$"""{"error":"You already have an open negotiation on this listing.","negotiationId":"{{id}}"}"""),
                     (owner.Client, listing, HttpStatusCode.Conflict, """{"error":"You cannot start a negotiation on your own listing."}"""),
                     (buyer.Client, Guid.NewGuid(), HttpStatusCode.NotFound, """{"error":"Artifact not found"}""")
                 })
        {
            using var refused = await client.PostAsJsonAsync("/negotiations", Start(artifact));
            Assert.Equal((status, text), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        }
    }

    /// <summary>The members of the route's 201, in order, as T12 and T62 built them.</summary>
    private static readonly string[] PublicStartMembers =
    [
        "id", "artifactId", "partyAParticipantId", "partyBParticipantId", "partyAIntent", "partyBIntent", "status", "startsAt", "endsAt", "createdAt", "identitySealed", "offers"
    ];

    // ---- T67-02: each refusal ------------------------------------------------------------------

    /// <summary>
    /// The start by hand and then at the doorway, both refused: the doorway's status and words are the
    /// route's (<c>error</c>, or the one sentence under <c>callerIntent</c>), and neither stored a thing.
    /// The doorway's answer.
    /// </summary>
    private async Task<JsonElement> AssertRefusedAlikeAsync(
        DoorwayParty caller, Guid listing, HttpStatusCode status, string text, string callerIntent = "buy", Guid? existing = null)
    {
        async Task<(int Negotiations, int Copies, int Receipts)> StoredAsync() => await ReadAsync(_host, async db => (
            await db.Negotiations.IgnoreQueryFilters().CountAsync(n => n.PartyAParticipantId == caller.Sub),
            await db.AttachedStrategies.CountAsync(a => a.OwnerParticipantId == caller.Sub),
            await db.RequestReceipts.CountAsync(r => r.CallerSub == caller.Sub)));
        var before = await StoredAsync();

        using (var byHand = await caller.Client.PostAsJsonAsync("/negotiations", Start(listing, callerIntent)))
        {
            var body = await PlatformTestSupport.JsonOf(byHand, status);
            Assert.Equal(text, body.TryGetProperty("error", out var error)
                ? error.GetString()
                : Assert.Single(body.GetProperty("errors").GetProperty("callerIntent").EnumerateArray()).GetString());
        }

        using var response = await KeyedAsync(caller.Assistant, "refused-" + TestIds.Letters(10), "start_negotiation", Start(listing, callerIntent));
        await AssertMoveRefusedAsync(response, status, text);
        var answer = await JsonAsync(response);
        Assert.Equal(existing is not null, answer.TryGetProperty("negotiationId", out var id));
        if (existing is { } live)
            Assert.Equal(live, id.GetGuid());
        Assert.Equal(before, await StoredAsync());
        return answer;
    }

    [Fact]
    public async Task T67_02_OnTheOwnersOwnListing_OrWhereThereIsALiveNegotiation_WhichIsNamed_IsRefusedInTheRoutesWords()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await AssertRefusedAlikeAsync(owner, listing, HttpStatusCode.Conflict, NegotiationEndpoints.OwnListing);

        // Open, then paused: that negotiation's ID; closed, the listing takes a new one.
        var live = await StartIdAsync(buyer.Client, listing);
        await AssertRefusedAlikeAsync(buyer, listing, HttpStatusCode.Conflict, NegotiationEndpoints.LiveNegotiationExists, existing: live);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, live, NegotiationStatus.Paused, DateTimeOffset.UtcNow);
        await AssertRefusedAlikeAsync(buyer, listing, HttpStatusCode.Conflict, NegotiationEndpoints.LiveNegotiationExists, existing: live);
        await NegotiationDealHelper.SetNegotiationStatusAsync(_host, live, NegotiationStatus.Closed);
        Assert.NotEqual(live, await StartOkAsync(buyer.Assistant, listing));
    }

    [Fact]
    public async Task T67_02_BlockedHeldPausedOrItsOwnerSuspended_IsOneAnswer_ThatDoesNotSayWhich_AndNoListingIs404()
    {
        const string NotTaking = NegotiationEndpoints.ListingNotTakingNegotiations;
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");

        var paused = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_host, paused, Dealoware.Domain.Artifacts.ListingStatus.Paused);
        var first = await AssertRefusedAlikeAsync(buyer, paused, HttpStatusCode.Conflict, NotTaking);

        var held = await CreateIdAsync(owner.Client);
        await FieldCheckTestSupport.HoldByEditAsync(_host, owner.Client, held);
        var second = await AssertRefusedAlikeAsync(buyer, held, HttpStatusCode.Conflict, NotTaking);

        var blocker = await PartyAsync(_host, "blocker");
        var ofBlocker = await CreateIdAsync(blocker.Client);
        using (var block = await blocker.Client.PostAsJsonAsync("/blocks", new { participantId = buyer.Sub }))
            Assert.Equal(HttpStatusCode.Created, block.StatusCode);
        var third = await AssertRefusedAlikeAsync(buyer, ofBlocker, HttpStatusCode.Conflict, NotTaking);

        var suspended = await PartyAsync(_host, "suspended");
        var ofSuspended = await CreateIdAsync(suspended.Client);
        await SuspensionTestSupport.SuspendAsync(_host, suspended.Sub);
        var fourth = await AssertRefusedAlikeAsync(buyer, ofSuspended, HttpStatusCode.Conflict, NotTaking);
        Assert.Single(new[] { first, second, third, fourth }.Select(a => a.GetRawText()).Distinct());

        // No such listing, or a removed one: 404 with no body, as every target the doorway does not find.
        var removed = await CreateIdAsync(owner.Client);
        await SetRemovedAsync(_host, removed);
        foreach (var gone in new[] { Guid.NewGuid(), removed })
            await DoorwayMoveSupport.AssertNotFoundAsync(StartAtDoorwayAsync(buyer.Assistant, gone));
    }

    [Fact]
    public async Task T67_02_AnIntentThatDoesNotFit_IsTooLongOrEmpty_OrIsRefusedByTheCheck_IsRefusedInTheRoutesWords()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var selling = await CreateIdAsync(owner.Client);
        string mismatch;
        using (var byHand = await buyer.Client.PostAsJsonAsync("/negotiations", Start(selling, "sell")))
            mismatch = Assert.Single((await PlatformTestSupport.JsonOf(byHand, HttpStatusCode.BadRequest)).GetProperty("errors").GetProperty("callerIntent").EnumerateArray()).GetString()!;
        await AssertRefusedAlikeAsync(buyer, selling, HttpStatusCode.BadRequest, mismatch, "sell");
        await AssertRefusedAlikeAsync(buyer, selling, HttpStatusCode.BadRequest, NegotiationEndpoints.CallerIntentTooLong, new string('x', 51));
        await AssertRefusedAlikeAsync(buyer, selling, HttpStatusCode.BadRequest, NegotiationEndpoints.CallerIntentRequired, "  ");

        var juggling = await CreateIdAsync(owner.Client, Body(intent: "juggle"));
        try
        {
            await FieldCheckTestSupport.AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "blue whale");
            await AssertRefusedAlikeAsync(buyer, juggling, HttpStatusCode.BadRequest, "callerIntent cannot contain \"blue whale\".", "a Blue-Whale");
        }
        finally
        {
            await FieldCheckTestSupport.ResetAsync(_host);
        }
    }

    [Fact]
    public async Task T67_02_WithNoCheckedEmail_IsRefused_403()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == buyer.Sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ContactEmailVerifiedAt, (DateTimeOffset?)null)));

        await AssertRefusedAlikeAsync(buyer, await CreateIdAsync(owner.Client), HttpStatusCode.Forbidden, NegotiationEndpoints.VerifiedEmailNeededToStart);
    }

    /// <summary>The limit of 100 in 24 hours, reached: the 101st start, by hand or at the doorway.</summary>
    [Fact]
    public async Task T67_02_The101stStartOfTheDay_Is429_WithRetryAfter_AndTheDoorwaysStartsAreAmongTheHundred()
    {
        await using var host = new PlatformTestHost(more: SpeedTestSupport.Limits(key: 10_000, address: 10_000, changes: 10_000, starts: 100));
        var owner = await PartyAsync(host, "owner");
        var buyer = await PartyAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartOkAsync(buyer.Assistant, listing);

        // 98 more as stored rows of ended negotiations, on this listing, and one by hand: a hundred.
        await ReadAsync(host, async db =>
        {
            for (var i = 0; i < 98; i++)
            {
                var (row, refusal) = Negotiation.StartFromListing(listing, buyer.Sub, "buy", owner.Sub, "sell", null, null);
                Assert.True(row is not null, refusal?.ToString());
                db.Negotiations.Add(row!);
                db.Entry(row!).Property(n => n.Status).CurrentValue = NegotiationStatus.Closed;
            }

            return await db.SaveChangesAsync();
        });
        await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var other = await CreateIdAsync(owner.Client);

        using (var byHand = await StartAsync(buyer.Client, other))
            Assert.Equal(HttpStatusCode.TooManyRequests, byHand.StatusCode);
        using (var refused = await StartAtDoorwayAsync(buyer.Assistant, other))
        {
            await AssertMoveRefusedAsync(refused, HttpStatusCode.TooManyRequests, Dealoware.Api.Speed.SpeedLimited.StartLimitMessage);
            Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 86_400 - 600, 86_400);
        }

        // The doorway's own start leaves the 24 hours, and one start more is taken.
        await ReadAsync(host, db => db.Negotiations.Where(n => n.Id == first)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        await StartOkAsync(buyer.Assistant, other);
        using var again = await StartAtDoorwayAsync(buyer.Assistant, await CreateIdAsync(owner.Client));
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
    }

    [Fact]
    public async Task T67_02_TheSameKeyAgain_GivesTheFirstAnswer_AndOneNegotiation_AnotherCallUnderItIsRefused()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var key = "start-" + TestIds.Letters(10);
        string first;
        using (var response = await KeyedAsync(buyer.Assistant, key, "start_negotiation", Start(listing)))
        {
            await StartedAsync(response);
            first = await response.Content.ReadAsStringAsync();
        }

        // Also when the negotiation has moved on since, and when the listing takes no start now.
        var id = ByName(JsonDocument.Parse(first).RootElement)["negotiationId"].Value.GetGuid();
        await PlaceAsync(owner.Client, id, 500m);
        await SetStatusAsync(_host, listing, Dealoware.Domain.Artifacts.ListingStatus.Paused);
        using (var again = await KeyedAsync(buyer.Assistant, key, "start_negotiation", Start(listing)))
            Assert.Equal((HttpStatusCode.OK, first), (again.StatusCode, await again.Content.ReadAsStringAsync()));
        Assert.Equal(1, await NegotiationCountAsync(_host, listing));
        Assert.Single(await EventsAsync(_host, id, EngineEvent.NegotiationStarted));

        foreach (var other in new[] { Start(listing, "purchase"), Start(await CreateIdAsync(owner.Client)) })
            await AssertMoveRefusedAsync(KeyedAsync(buyer.Assistant, key, "start_negotiation", other), HttpStatusCode.Conflict, DealIdempotency.KeyReused);
        Assert.Equal(1, await ReadAsync(_host, db => db.Negotiations.CountAsync(n => n.PartyAParticipantId == buyer.Sub)));
    }

    [Fact]
    public async Task T67_02_FourStartsAtOnce_MakeOneNegotiation_UnderOneKey_AndUnderNone()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        foreach (var key in new[] { "race-" + TestIds.Letters(10), null })
        {
            var listing = await CreateIdAsync(owner.Client);
            var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => key is null
                ? StartAtDoorwayAsync(buyer.Assistant, listing)
                : KeyedAsync(buyer.Assistant, key, "start_negotiation", Start(listing))));
            var made = Assert.Single(await ReadAsync(_host, db => db.Negotiations.Where(n => n.ArtifactId == listing).Select(n => n.Id).ToListAsync()));

            var started = answers.Where(a => a.StatusCode == HttpStatusCode.OK).ToList();
            Assert.NotEmpty(started);
            Assert.True(key is not null || started.Count == 1, "Two starts with no key both answered 200.");
            foreach (var answer in answers)
            {
                if (answer.StatusCode == HttpStatusCode.OK)
                {
                    Assert.Equal(made, ByName(await StartedAsync(answer))["negotiationId"].Value.GetGuid());
                    continue;
                }

                // A twin that lost: the live negotiation there is, or "in progress"; never a fault.
                var text = await answer.Content.ReadAsStringAsync();
                Assert.True(answer.StatusCode == HttpStatusCode.Conflict, $"{(int)answer.StatusCode} {text}");
                Assert.Equal("MOVE_REFUSED", JsonDocument.Parse(text).RootElement.GetProperty("errorCode").GetString());
                answer.Dispose();
            }
        }
    }

    // ---- T67-03: the strategy, and what a start does not take ------------------------------------

    [Fact]
    public async Task T67_03_ThePlatformsDefaultIsCopied_WithItsPricesNamedAsNotSet_AndTheAnswerIsTheReadsPlusThem()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        JsonElement answer;
        using (var response = await StartAtDoorwayAsync(buyer.Assistant, listing))
            answer = await StartedAsync(response);
        var fields = FieldsOf(answer);
        Assert.Equal(
            [
                ("negotiationId", "OfferNegotiationId"), ("status", "NegotiationStatus"), ("startsAt", "EntityCreatedAt"), ("endsAt", "NegotiationEndsAt"),
                ("listingId", "NegotiationArtifactId"), ("yourSide", "DoorwayFacts"), ("yourIntent", "ArtifactDescription"),
                ("offersMore", "DoorwayFacts"), ("assistantStopped", "DoorwayFacts"), ("finalMoveLeft", "DoorwayFacts"),
                ("guardrails.notSet.0", "StrategyGuardrails"), ("guardrails.notSet.1", "StrategyGuardrails")
            ],
            fields.Select(f => (f.Name, f.Class)).ToArray());
        var byName = ByName(answer);
        Assert.Equal((listing, "Open", "buyer", "buy"), (
            byName["listingId"].Value.GetGuid(), byName["status"].Value.GetString(), byName["yourSide"].Value.GetString(), byName["yourIntent"].Value.GetString()));
        Assert.Equal(["lowestValue", "highestValue"], fields.TakeLast(2).Select(f => f.Value.GetString()));

        // The read right after it: the same fields and values, without what is not set.
        var id = byName["negotiationId"].Value.GetGuid();
        var read = FieldsOf(await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(id)));
        Assert.Equal(read.Select(f => (f.Name, f.Class, f.Value.GetRawText())), fields.SkipLast(2).Select(f => (f.Name, f.Class, f.Value.GetRawText())));

        // The copy the answer speaks of is the caller's own side's, and get_strategy names the same.
        var copy = Assert.Single(await StrategyTestSupport.SideRowsAsync(_host, buyer.Sub, id));
        Assert.Equal((StrategyDefaultKind.Platform, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit), (copy.DefaultKind, copy.NotSet));
        var strategy = ByName(await ReadOkAsync(buyer.Assistant, "get_strategy", Target(id)));
        Assert.Equal(["lowestValue", "highestValue"], new[] { "guardrails.notSet.0", "guardrails.notSet.1" }.Select(n => strategy[n].Value.GetString()));
    }

    [Fact]
    public async Task T67_03_TheOwnersOwnDefaultIsCopied_AndOnlyWhatItLeavesOpenIsNamed()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        await OwnDefaultAsync(buyer, """{"name":"TEST mine","strategyBody":"Wait for a better one.","guardrails":{"highestValue":500,"currency":"USD"}}""");

        using var response = await StartAtDoorwayAsync(buyer.Assistant, await CreateIdAsync(owner.Client));
        var answer = await StartedAsync(response);
        var copy = Assert.Single(await StrategyTestSupport.SideRowsAsync(_host, buyer.Sub, ByName(answer)["negotiationId"].Value.GetGuid()));
        Assert.Equal((StrategyDefaultKind.Own, "TEST mine", 500m), (copy.DefaultKind, copy.Name, copy.HighestValue!.Value));
        var named = FieldsOf(answer).Where(f => f.Name.StartsWith("guardrails.", StringComparison.Ordinal)).Select(f => f.Value.GetString()!).ToArray();
        Assert.Equal(StrategyParameters.NotSetNamesOf(copy.NotSet).ToArray(), named);
        Assert.DoesNotContain("highestValue", named);
        Assert.NotEmpty(named);
        // The copy's own words are not in the start's answer.
        Assert.DoesNotContain("better one", answer.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("strategyId", "\"6f1c1f0e-7a0b-4f0e-9a55-2f3c3f1f9f10\"")]
    [InlineData("strategyParameters", "{\"lowestValue\":1}")]
    [InlineData("saveAsMyDefaults", "true")]
    [InlineData("goal", "\"Win\"")]
    [InlineData("startsAt", "\"2036-01-01T00:00:00Z\"")]
    [InlineData("endsAt", "\"2036-01-01T00:00:00Z\"")]
    [InlineData("counterpartyParticipantId", "\"someone\"")]
    [InlineData("partyBParticipantId", "\"someone\"")]
    public async Task T67_03_AStrategyAGoalATimeOrAParty_SentAlong_IsRefusedByItsName(string member, string value)
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        using (var response = await RawAsync(buyer.Assistant,
                   $$$"""{"toolName":"start_negotiation","toolParameters":{"artifactId":"{{{listing}}}","callerIntent":"buy","{{{member}}}":{{{value}}}}}"""))
            await AssertFaultsAsync(response, ($"toolParameters.{member}", "toolParameters may hold only artifactId, callerIntent."));
        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
    }

    [Fact]
    public async Task T67_03_WithoutAListingOrAnIntent_IsRefusedByTheMembersName()
    {
        var buyer = await PartyAsync(_host, "buyer");
        const string Listing = "artifactId must be the ID of a listing.";
        const string Intent = "callerIntent must be text.";
        using (var none = await InvokeAsync(buyer.Assistant, "start_negotiation"))
            await AssertFaultsAsync(none, ("toolParameters.artifactId", Listing), ("toolParameters.callerIntent", Intent));
        using (var wrong = await InvokeAsync(buyer.Assistant, "start_negotiation", new { artifactId = "x", callerIntent = 7 }))
            await AssertFaultsAsync(wrong, ("toolParameters.artifactId", Listing), ("toolParameters.callerIntent", Intent));
    }

    // ---- T67-05: the limits, and the gate --------------------------------------------------------

    [Fact]
    public async Task T67_05_BothCountAgainstTheSafetyLimit_TheStartIsItsSidesFirstCallOfTheDay_ARefusedOneCountsThereNowhere()
    {
        await AwayFromMidnightAsync(_host);
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var person = await ParticipantIdAsync(_host, buyer.Sub);

        var key = "count-" + TestIds.Letters(10);
        Guid id;
        using (var response = await KeyedAsync(buyer.Assistant, key, "start_negotiation", Start(listing)))
            id = ByName(await StartedAsync(response))["negotiationId"].Value.GetGuid();
        Assert.Equal((1, 1, 0), (await SafetyCountAsync(_host, person), await DailyCountAsync(_host, id, DoorwaySide.A), await DailyCountAsync(_host, id, DoorwaySide.B)));

        // The list names no negotiation: the safety limit alone.
        await ReadOkAsync(buyer.Assistant, "list_negotiations");
        Assert.Equal((2, 1), (await SafetyCountAsync(_host, person), await DailyCountAsync(_host, id, DoorwaySide.A)));

        // The start's repeat from its receipt, and a refused start: the safety limit alone.
        using (var again = await KeyedAsync(buyer.Assistant, key, "start_negotiation", Start(listing)))
            await StartedAsync(again);
        using (var refused = await StartAtDoorwayAsync(buyer.Assistant, listing))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal((4, 1), (await SafetyCountAsync(_host, person), await DailyCountAsync(_host, id, DoorwaySide.A)));
        await ReadOkAsync(buyer.Assistant, "get_negotiation", Target(id));
        Assert.Equal(2, await DailyCountAsync(_host, id, DoorwaySide.A));
    }

    [Fact]
    public async Task T67_05_PastTheSafetyLimit_BothAre429_AndNothingIsStarted()
    {
        await AwayFromMidnightAsync(_host);
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await SetLimitsAsync(_host, daily: 1, safety: 2);
        try
        {
            // The first of its side's one call of the day is the start: the read after it is past it.
            var id = await StartOkAsync(buyer.Assistant, listing);
            using (var read = await InvokeAsync(buyer.Assistant, "get_negotiation", Target(id)))
                await AssertDailyLimitedAsync(_host, read);

            var other = await CreateIdAsync(owner.Client);
            using (var start = await StartAtDoorwayAsync(buyer.Assistant, other))
                await AssertSafetyLimitedAsync(_host, start);
            using (var list = await InvokeAsync(buyer.Assistant, "list_negotiations"))
                await AssertSafetyLimitedAsync(_host, list);
            Assert.Equal(0, await NegotiationCountAsync(_host, other));
        }
        finally
        {
            await SetLimitsAsync(_host, daily: 100, safety: 1_000);
        }
    }

    [Fact]
    public async Task T67_05_TheSpeedLimitsAreAsBuilt_TheListIsNoSearch_AndPostNegotiationsStillRefusesAnAssistantKey()
    {
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        // The smallest search limit a setting takes; the test host lifts it for every other test.
        await SetSearchLimitAsync(_host, 5);
        try
        {
            await SpeedTestSupport.AwayFromWindowEdgeAsync(_host, secondsLeft: 40);
            for (var i = 0; i < 7; i++)
                await ReadOkAsync(buyer.Assistant, "list_negotiations");
            for (var i = 0; i < 5; i++)
                await ReadOkAsync(buyer.Assistant, "list_artifacts", new { q = "listed" });
            using var sixth = await InvokeAsync(buyer.Assistant, "list_artifacts", new { q = "listed" });
            Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        }
        finally
        {
            await SetSearchLimitAsync(_host, Dealoware.Domain.Speed.SpeedLimit.Max);
        }

        using (var direct = await buyer.Assistant.PostAsJsonAsync("/negotiations", Start(listing)))
            Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        using (var direct = await buyer.Assistant.GetAsync("/negotiations"))
            Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_host, listing));

        // And the doorway's two are an assistant key's alone.
        foreach (var tool in StartAndList)
        {
            using var person = await InvokeAsync(buyer.Client, tool, tool == "start_negotiation" ? Start(listing) : null);
            await AssertErrorAsync(person, HttpStatusCode.Forbidden, OnlyAnAssistantKey);
        }

        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
    }
}

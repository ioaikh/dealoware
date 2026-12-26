using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §3.5 rows 8, 9 and 10, and §6 (T12-05 to T12-07): a listing that is not Active; the
/// caller's own listing; and an owner who is not active or is removed, which answers exactly
/// as a listing that is not Active does.
/// <para>
/// T62b (task document 2.4, 3.3, 3.4, T62-06): the start's <c>strategyId</c> refused: not a GUID
/// (400, listed with the start's other body faults); unknown, deleted or another participant's
/// (404 <c>Strategy not found.</c>); each storing nothing; and the order of the checks around it.
/// On both databases (the PostgreSQL CI job runs the <c>NegotiationStart</c> classes by name).
/// </para>
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartRefusalTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartRefusalTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T12-05: row 8 ----

    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T12_05_AListingThatIsNotActive_Is409Row8_AndNothingIsStored(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, listing, status);

        using var response = await StartAsync(buyer.Client, listing, "buy");

        var text = await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        Assert.DoesNotContain(status.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_05_AfterTheOwnersResume_TheBuyersStartIs201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, listing);
        using (var refused = await StartAsync(buyer.Client, listing, "buy"))
            await AssertErrorAsync(refused, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);

        await ResumeOkAsync(owner.Client, listing);

        await StartIdAsync(buyer.Client, listing, "buy");
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // ---- T12-06: row 9 ----

    [Theory]
    [InlineData("buy")]
    [InlineData("sell")]
    [InlineData("lend")]
    [InlineData("barter")]
    public async Task T12_06_TheOwnerOnTheirOwnActiveListing_Is409Row9_WithAnyIntent_AndNothingIsStored(string callerIntent)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var listing = await CreateIdAsync(owner.Client);

        using var response = await StartAsync(owner.Client, listing, callerIntent);

        await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.OwnListing);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // The claim comes first (spec §8.1): on their own Paused listing the owner meets row 8.
    [Fact]
    public async Task T12_06_TheOwnerOnTheirOwnPausedListing_Is409Row8()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, listing);

        using var response = await StartAsync(owner.Client, listing, "buy");

        await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // ---- T12-07: row 10, the stand-in for suspended until T24 ----

    [Fact]
    public async Task T12_07_TheOwnerDeactivated_Is409_ByteIdenticalToRow8_AndAfterReactivation201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var row8 = await Row8BodyAsync(buyer);

        await SetOwnerActiveAsync(owner.Sub, false);
        using (var refused = await StartAsync(buyer.Client, listing, "buy"))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(row8.ContentType, refused.Content.Headers.ContentType?.ToString());
            Assert.Equal(row8.Body, await refused.Content.ReadAsByteArrayAsync());
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));

        await SetOwnerActiveAsync(owner.Sub, true);
        await StartIdAsync(buyer.Client, listing, "buy");
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // Removed by the operator: the admin delete sets DeletedAt on the participant (and the
    // AdminDeleteApiTests engine case runs that delete itself, against an unknown owner).
    [Fact]
    public async Task T12_07_TheOwnerRemoved_Is409_ByteIdenticalToRow8()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var row8 = await Row8BodyAsync(buyer);

        await ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == owner.Sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

        using var refused = await StartAsync(buyer.Client, listing, "buy");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(row8.ContentType, refused.Content.Headers.ContentType?.ToString());
        Assert.Equal(row8.Body, await refused.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // Row 10 comes before row 9's factory, but a caller who owns the listing is active, so row
    // 10 never hides row 9; and before row 11: an inactive owner's listing gives row 10's
    // words to any intent, not the intents' refusal.
    [Fact]
    public async Task T12_07_TheOwnerInactive_ComesBeforeTheIntents()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        await SetOwnerActiveAsync(owner.Sub, false);

        using var response = await StartAsync(buyer.Client, listing, "lend");

        await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);
    }

    // ---- T62-06: the start's strategyId refused (T62b) ----

    /// <summary>"No limit" for each parameter: an original with no defaults needs nothing more.</summary>
    private static readonly object NoLimits = new { noLimit = new[] { "endTime", "lowestValue", "highestValue" } };

    // A strategyId that is not a GUID is a body fault, listed with the start's other body faults
    // under its own key; the parameters' faults of form under strategyParameters; the two members
    // sent without strategyId are a fault of their own. Nothing is read, nothing stored.
    [Fact]
    public async Task T62_06_AStrategyIdThatIsNotAGuid_400_ListedWithTheStartsOtherBodyFaults_NothingStored()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);

        using (var response = await PostJsonAsync(buyer.Client, "/negotiations",
                   $$$"""{"artifactId":"{{{listing}}}","callerIntent":"","strategyId":"not-an-id","strategyParameters":{"endsAfterMinutes":0}}"""))
            await AssertValidationAsync(response,
                (NegotiationEndpoints.CallerIntentField, [NegotiationEndpoints.CallerIntentRequired]),
                (NegotiationEndpoints.StrategyIdField, [StrategyCopyEndpoints.StrategyIdFault]),
                (NegotiationEndpoints.StrategyParametersField, [StrategyRules.EndsAfterMinutesOutOfRange]));

        foreach (var text in new[] { "", "  ", "12345" })
        {
            using var response = await StartWithStrategyAsync(buyer.Client, listing, text);
            await AssertValidationAsync(response, (NegotiationEndpoints.StrategyIdField, [StrategyCopyEndpoints.StrategyIdFault]));
        }

        // strategyParameters or saveAsMyDefaults (even false) without strategyId; JSON null counts as not sent.
        foreach (var body in new[]
                 {
                     $$$"""{"artifactId":"{{{listing}}}","callerIntent":"buy","strategyParameters":{"endsAfterMinutes":60}}""",
                     $$"""{"artifactId":"{{listing}}","callerIntent":"buy","saveAsMyDefaults":false}""",
                     $$"""{"artifactId":"{{listing}}","callerIntent":"buy","strategyId":null,"saveAsMyDefaults":true}"""
                 })
        {
            using var response = await PostJsonAsync(buyer.Client, "/negotiations", body);
            await AssertValidationAsync(response, (NegotiationEndpoints.StrategyIdField, [NegotiationEndpoints.StrategyMembersNeedId]));
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
    }

    // Unknown, deleted, another participant's (the seller's, attached to this very listing): the
    // same 404, and nothing stored: no negotiation, no copy (the seller's start copy included), no
    // event, no receipt; the buyer's starts of the last 24 hours (T18's count) none.
    [Fact]
    public async Task T62_06_AStrategyIdUnknownDeletedOrAnothers_404StrategyNotFound_NothingStored()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var sellers = await StrategyTestSupport.CreateIdAsync(owner.Client, """{"name":"TEST seller's"}""");
        await StrategyTestSupport.AttachOkAsync(owner.Client, StrategyTestSupport.OnListing(listing), sellers);
        var deleted = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST deleted"}""");
        using (var delete = await buyer.Client.DeleteAsync($"/strategies/{deleted}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        var mark = await EventTestSupport.MarkAsync(_factory);

        foreach (var strategyId in new[] { Guid.NewGuid(), deleted, sellers })
        {
            var key = "key-" + TestIds.Letters();
            using var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { artifactId = listing, callerIntent = "buy", strategyId, strategyParameters = NoLimits }),
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.TryAddWithoutValidation(DealIdempotency.HeaderName, key);
            using var response = await buyer.Client.SendAsync(request);
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
            Assert.Equal(0, await ReadAsync(_factory, db => db.RequestReceipts.CountAsync(r => r.CallerSub == buyer.Sub && r.Key == key)));
        }

        Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
        Assert.Equal(0, await ReadAsync(_factory, db => db.Negotiations.CountAsync(n => n.PartyAParticipantId == buyer.Sub)));
        Assert.Equal(1, await ReadAsync(_factory, db => db.AttachedStrategies.CountAsync(a => a.OwnerParticipantId == owner.Sub || a.OwnerParticipantId == buyer.Sub)));
        Assert.Empty(await EventTestSupport.EventsOfListingAsync(_factory, listing, mark));
    }

    // The order of 3.4: a removed listing is 404 "Artifact not found" first (checked before the
    // transaction); the original comes before the listing's claim, so a listing not taking
    // negotiations, or the caller's own, answers after it.
    [Fact]
    public async Task T62_06_TheOrder_ARemovedListingFirst_ThenTheOriginal_ThenTheListingsOwnRefusals()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var mine = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST mine"}""");
        var unknown = Guid.NewGuid();

        var removed = await CreateIdAsync(owner.Client);
        await SetRemovedAsync(_factory, removed);
        using (var response = await StartWithStrategyAsync(buyer.Client, removed, unknown, NoLimits))
            await AssertErrorAsync(response, HttpStatusCode.NotFound, NegotiationEndpoints.ArtifactNotFound);

        var paused = await CreateIdAsync(owner.Client);
        await PauseOkAsync(owner.Client, paused);
        using (var response = await StartWithStrategyAsync(buyer.Client, paused, unknown, NoLimits))
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
        using (var response = await StartWithStrategyAsync(buyer.Client, paused, mine, NoLimits))
            await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);

        var own = await CreateIdAsync(buyer.Client);
        using (var response = await StartWithStrategyAsync(buyer.Client, own, unknown, NoLimits, callerIntent: "sell"))
            await AssertErrorAsync(response, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
        using (var response = await StartWithStrategyAsync(buyer.Client, own, mine, NoLimits, callerIntent: "sell"))
            await AssertErrorAsync(response, HttpStatusCode.Conflict, NegotiationEndpoints.OwnListing);

        Assert.Empty(await StrategyTestSupport.CopyRowsAsync(_factory, buyer.Sub));
        Assert.Equal(0, await NegotiationCountAsync(_factory, paused) + await NegotiationCountAsync(_factory, own));
    }

    // ---- Support ----

    /// <summary>Row 8's answer, as bytes and content type, from a Paused listing of a fresh owner.</summary>
    private async Task<(byte[] Body, string? ContentType)> Row8BodyAsync(ListingParty caller)
    {
        var other = await RegisterAsync(_factory, "paused-owner");
        var paused = await CreateIdAsync(other.Client);
        await PauseOkAsync(other.Client, paused);
        using var response = await StartAsync(caller.Client, paused, "buy");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        return (await response.Content.ReadAsByteArrayAsync(), response.Content.Headers.ContentType?.ToString());
    }

    /// <summary>Suspended with a reason, as the console leaves it (T24), or active again.</summary>
    private Task SetOwnerActiveAsync(string sub, bool active)
        => ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.IsActive, active)
                .SetProperty(p => p.SuspensionReason, active ? null : "TEST reason.")
                .SetProperty(p => p.SuspendedAt, active ? null : DateTimeOffset.UtcNow)));
}

using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §3.5 rows 8, 9 and 10, and §6 (T12-05 to T12-07): a listing that is not Active; the
/// caller's own listing; and an owner who is not active or is removed, which answers exactly
/// as a listing that is not Active does.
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

    private Task SetOwnerActiveAsync(string sub, bool active)
        => ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, active)));
}

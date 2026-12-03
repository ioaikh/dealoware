using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10 spec §6.4 and §11.3 (E1.3): a negotiation starts only on an Active
/// listing. T10-18, apart from the resume, which comes with T10c; the other
/// statuses are set directly in the database.
/// </summary>
[Collection("WebAppTests")]
public class ListingStartTests
{
    private const string Refusal = "This listing is not taking new negotiations.";

    private readonly IsolatedWebApplicationFactory _factory;

    public ListingStartTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void T10_18_TheRefusal_IsTheSpecsSentence()
        => Assert.Equal(Refusal, NegotiationEndpoints.ListingNotTakingNegotiations);

    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Held)]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_18_AStartOnAListingThatIsNotActive_Is409WithTheReason_AndNoNegotiationIsStored(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, status);

        using var response = await StartAsync(buyer.Client, id);

        await AssertNotTakingNegotiationsAsync(response, status);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
        await AssertListingRowUntouchedAsync(id, status);
    }

    // The caller is often not the owner: the reason is the same, and says nothing of the status.
    [Theory]
    [InlineData(ListingStatus.Paused)]
    [InlineData(ListingStatus.Completed)]
    public async Task T10_18_AStartByAnotherParticipant_OnAListingThatIsNotActive_Is409WithTheSameReason(ListingStatus status)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, status);

        using var response = await StartAsync(buyer.Client, id);

        await AssertNotTakingNegotiationsAsync(response, status);
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    [Fact]
    public async Task T10_18_AStartOnAnActiveListing_Is201_AndTheListingRowIsNotChanged()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);

        using var response = await StartAsync(buyer.Client, id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var negotiationId = (await JsonAsync(response)).GetProperty("id").GetGuid();
        var negotiation = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.ArtifactId == id));
        Assert.Equal(negotiationId, negotiation.Id);
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);

        // The claim held the row and changed nothing on it: an admin edit token taken before still matches.
        await AssertListingRowUntouchedAsync(id, ListingStatus.Active);
    }

    [Fact]
    public async Task T10_18_AStartOnARemovedListing_Is404AsToday()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, ListingStatus.Paused);
        await SetRemovedAsync(_factory, id);

        using var response = await StartAsync(buyer.Client, id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("Artifact not found", (await JsonAsync(response)).GetProperty("error").GetString());
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    [Fact]
    public async Task T10_18_BackToActive_AStartIs201Again()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, ListingStatus.Paused);
        using (var refused = await StartAsync(buyer.Client, id))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        // The resume of T10c, set here in the database.
        await SetStatusAsync(_factory, id, ListingStatus.Active);

        using var response = await StartAsync(buyer.Client, id);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await NegotiationCountAsync(_factory, id));
    }

    // The start's existing checks come first, as they did: a refused body is still its 400.
    // T12 (spec §12, rule 9): the owner on their own Paused listing is now 409 (row 8), so the
    // body fault is a blank callerIntent, sent by the buyer: row 3, before the listing's status.
    [Fact]
    public async Task T10_18_TheExistingChecks_StillComeFirst()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client);
        await SetStatusAsync(_factory, id, ListingStatus.Paused);

        using var blankIntent = await NegotiationStartHelper.StartAsync(buyer.Client, id, callerIntent: " ");

        var text = await blankIntent.Content.ReadAsStringAsync();
        Assert.True(blankIntent.StatusCode == HttpStatusCode.BadRequest, $"{(int)blankIntent.StatusCode}: {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors");
        Assert.Equal(
            NegotiationEndpoints.CallerIntentRequired,
            Assert.Single(errors.GetProperty(NegotiationEndpoints.CallerIntentField).EnumerateArray()).GetString());
        Assert.Equal(0, await NegotiationCountAsync(_factory, id));
    }

    private static async Task AssertNotTakingNegotiationsAsync(HttpResponseMessage response, ListingStatus status)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(Refusal, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
        Assert.DoesNotContain(status.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    private async Task AssertListingRowUntouchedAsync(Guid id, ListingStatus status)
    {
        var row = await ListingAsync(_factory, id);
        Assert.Equal(status, row.StoredStatus);
        Assert.Equal(0u, row.Version);
        Assert.Null(row.UpdatedAt);
        Assert.Null(row.DeletedAt);
    }
}

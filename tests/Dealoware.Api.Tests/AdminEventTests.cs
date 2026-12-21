using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17 (E7.1), the operator's paths (T17-02): the close and the expiry of a negotiation and the
/// cancel of one offer write their events, by <c>operator</c>, in the action's transaction; a
/// change of the end time alone, a refused action and the deletes (an offer, a negotiation, a
/// participant, a listing) write none (task document 2.2, 5.4).
/// </summary>
[Collection("WebAppTests")]
public class AdminEventTests
{
    private const string Operator = EngineEvent.ActorOperator;

    private readonly IsolatedWebApplicationFactory _factory;

    public AdminEventTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("Closed")]
    [InlineData("Expired")]
    public async Task T17_02_TheOperatorsCloseAndExpiry_WriteTheirEvents(string status)
    {
        var deal = await DealAsync(_factory);
        var buyersOwn = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 450m));
        var session = await AdminSessionAsync(_factory);
        var mark = await MarkAsync(_factory);

        using (var reply = await AdminNegotiationStatusAsync(_factory, session, deal.Negotiation, status))
            Assert.True(reply.StatusCode == HttpStatusCode.OK, $"{(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync()}");

        AssertEvents(
            await EventsOfListingAsync(_factory, deal.Listing, mark),
            status == "Closed"
                ? new Ev(EngineEvent.NegotiationClosed, deal.Negotiation, null, null, EngineEvent.ReasonOperator, Operator)
                : new Ev(EngineEvent.NegotiationExpired, deal.Negotiation, null, null, null, Operator),
            new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonOperator, Operator, 500m, "USD"),
            new Ev(EngineEvent.OfferCancelled, deal.Negotiation, buyersOwn, null, EngineEvent.ReasonOperator, Operator, 450m, "USD"));
    }

    [Fact]
    public async Task T17_02_TheOperatorsCancelOfAnOffer_WritesItsEvent()
    {
        var deal = await DealAsync(_factory);
        var session = await AdminSessionAsync(_factory);
        var mark = await MarkAsync(_factory);

        using (var reply = await CancelOfferAsync(session, deal.Offer))
            Assert.True(reply.StatusCode == HttpStatusCode.OK, $"{(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync()}");

        AssertEvents(
            await EventsOfListingAsync(_factory, deal.Listing, mark),
            new Ev(EngineEvent.OfferCancelled, deal.Negotiation, deal.Offer, null, EngineEvent.ReasonOperator, Operator, 500m, "USD"));
    }

    [Fact]
    public async Task T17_02_AnEndTimeChange_ARefusedAction_AndTheDeletes_WriteNoEvent()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var session = await AdminSessionAsync(_factory);
        var mark = await MarkAsync(_factory);

        // The end time alone.
        var etag = await AdminNegotiationETagAsync(_factory, session, deal.Negotiation);
        using (var moved = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/negotiations/{deal.Negotiation}", session,
                   JsonSerializer.Serialize(new { endsAt = DateTimeOffset.UtcNow.AddDays(9) }), etag))
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        // A refused close: a stale edit token.
        using (var stale = await AdminNegotiationStatusAsync(_factory, session, deal.Negotiation, "Closed", etag))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // The deletes: an offer, a negotiation with its open offer, a participant, then the listing.
        await DeleteOkAsync(session, "offers", deal.Offer);
        await DeleteOkAsync(session, "negotiations", other.Negotiation);
        await DeleteOkAsync(session, "negotiations", deal.Negotiation);
        var buyerId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == other.Buyer.Sub).Select(p => p.Id).SingleAsync());
        await DeleteOkAsync(session, "participants", buyerId);
        await DeleteOkAsync(session, "artifacts", deal.Listing);

        Assert.Empty(await EventsOfListingAsync(_factory, deal.Listing, mark));
    }

    private async Task<HttpResponseMessage> CancelOfferAsync(Guid session, Guid offer)
        => await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/offers/{offer}", session,
            JsonSerializer.Serialize(new { status = "Cancelled" }),
            await AdminETagOfAsync(_factory, session, $"/admin/api/offers/{offer}"));

    private async Task DeleteOkAsync(Guid session, string type, Guid id)
    {
        using var intent = await AdminSendAsync(_factory, HttpMethod.Post, $"/admin/api/{type}/{id}/delete-intent", session);
        var text = await intent.Content.ReadAsStringAsync();
        Assert.True(intent.StatusCode == HttpStatusCode.OK, $"{type} intent: {(int)intent.StatusCode} {text}");
        var token = JsonDocument.Parse(text).RootElement.GetProperty("confirmToken").GetString()!;
        using var deleted = await AdminSendAsync(_factory, HttpMethod.Delete, $"/admin/api/{type}/{id}", session,
            headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });
        Assert.True(deleted.StatusCode == HttpStatusCode.OK, $"{type} delete: {(int)deleted.StatusCode} {await deleted.Content.ReadAsStringAsync()}");
    }
}

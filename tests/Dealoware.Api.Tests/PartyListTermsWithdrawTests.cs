using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Negotiations;
using Dealoware.Application.Negotiations.Dtos;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T15 (task document, section 4): the checks on offer terms (E3.12), withdraw (E3.3), the
/// lists in pages and the end-time task (E3.9, E3.10), and the open-offer slot (E3.8): the
/// operator's cancel releases it (question Q1), a slot the previous release left held does not
/// block the party, and one faulting negotiation does not stop the end-time pass.
/// </summary>
[Collection("WebAppTests")]
public class PartyListTermsWithdrawTests
{
    private const string PlaceTaken = "You already have an open offer in this negotiation";

    private readonly IsolatedWebApplicationFactory _factory;

    public PartyListTermsWithdrawTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Terms_OverTheLengthOrWithContact_AreRefused_AndOrdinaryTermsAreKept()
    {
        var deal = await DealAsync(_factory);
        var tooLong = new string('a', OfferTerms.MaxLength + 1);

        foreach (var (terms, refusal) in new[]
                 {
                     (tooLong, OfferTerms.TooLong),
                     ("write me at seller@contact.example", OfferTerms.ContactDetails),
                     ("see https://example.com/deal", OfferTerms.ContactDetails),
                     ("call 555-123-4567", OfferTerms.ContactDetails)
                 })
        {
            using var refused = await deal.Buyer.Client.PostAsJsonAsync($"/negotiations/{deal.Negotiation}/offers",
                new CreateOfferRequest { Amount = 10m, Currency = "USD", Terms = terms });
            await AssertValidationAsync(refused, refusal);
        }

        using var kept = await deal.Buyer.Client.PostAsJsonAsync($"/negotiations/{deal.Negotiation}/offers",
            new CreateOfferRequest { Amount = 10m, Currency = "USD", Terms = "Net 30, inspection on delivery" });
        Assert.Equal(HttpStatusCode.Created, kept.StatusCode);
        var offer = await kept.Content.ReadFromJsonAsync<OfferResponse>();
        Assert.Equal("Net 30, inspection on delivery", offer!.Terms);

        using var again = await deal.Buyer.Client.PostAsJsonAsync($"/negotiations/{deal.Negotiation}/offers",
            new CreateOfferRequest { Amount = 11m, Currency = "USD" });
        await AssertValidationAsync(again, PlaceTaken);
    }

    [Fact]
    public async Task Withdraw_IsTheMakers_AndFreesThePlaceForAnotherOffer()
    {
        var deal = await DealAsync(_factory);

        using (var receiverWithdraw = await WithdrawAsync(deal.Buyer.Client, deal.Offer))
            Assert.Equal(HttpStatusCode.NotFound, receiverWithdraw.StatusCode);

        using (var withdrawn = await WithdrawAsync(deal.Owner.Client, deal.Offer))
        {
            Assert.Equal(HttpStatusCode.OK, withdrawn.StatusCode);
            Assert.Equal("Withdrawn", (await withdrawn.Content.ReadFromJsonAsync<OfferResponse>())!.Status);
        }

        using (var again = await WithdrawAsync(deal.Owner.Client, deal.Offer))
            await NegotiationStartHelper.AssertErrorAsync(again, HttpStatusCode.Conflict, "Offer is Withdrawn, cannot withdraw");

        var next = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 41m));
        Assert.Equal([next], await HoldingSlotsAsync(deal.Negotiation, deal.Owner.Sub));
    }

    [Fact]
    public async Task Lists_ArePages_FilteredByStatus_AndAReadDoesNotExpire()
    {
        var deal = await DealAsync(_factory);
        var buyer = deal.Buyer.Client;

        var openPage = await buyer.GetFromJsonAsync<PartyListResponse<NegotiationResponse>>("/negotiations?status=Open&limit=10");
        Assert.Contains(openPage!.Items, n => n.Id == deal.Negotiation);
        Assert.Null(openPage.NextCursor);

        var agreedPage = await buyer.GetFromJsonAsync<PartyListResponse<NegotiationResponse>>("/negotiations?status=Agreed");
        Assert.DoesNotContain(agreedPage!.Items, n => n.Id == deal.Negotiation);

        using (var bad = await buyer.GetAsync("/negotiations?status=nope"))
            await NegotiationStartHelper.AssertErrorAsync(bad, HttpStatusCode.BadRequest, "status is not a negotiation status.");
        // Two statuses would parse as their OR (Closed|Expired = Paused): refused, as is a repeated status=.
        using (var commaList = await buyer.GetAsync("/negotiations?status=Closed,Expired"))
            await NegotiationStartHelper.AssertErrorAsync(commaList, HttpStatusCode.BadRequest, "status is not a negotiation status.");
        using (var repeated = await buyer.GetAsync("/negotiations?status=Closed&status=Expired"))
            await NegotiationStartHelper.AssertErrorAsync(repeated, HttpStatusCode.BadRequest, "status is not a negotiation status.");
        using (var offerCommaList = await buyer.GetAsync("/offers?status=Accepted,Declined"))
            await NegotiationStartHelper.AssertErrorAsync(offerCommaList, HttpStatusCode.BadRequest, "status is not an offer status.");
        using (var badCursor = await buyer.GetAsync("/negotiations?cursor=not-a-cursor"))
            await NegotiationStartHelper.AssertErrorAsync(badCursor, HttpStatusCode.BadRequest, "The cursor is not valid.");

        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddMinutes(-2));
        var before = (await NegotiationAsync(_factory, deal.Negotiation)).Version;
        using (var list = await buyer.GetAsync("/negotiations"))
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(before, (await NegotiationAsync(_factory, deal.Negotiation)).Version);

        var ended = await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        Assert.True(ended >= 1);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
    }

    // Question Q1 of the task document: the operator's cancel of one offer releases its slot,
    // so its maker can place a new offer in the negotiation, which stays Open.
    [Fact]
    public async Task OperatorsCancelOfAnOffer_ReleasesItsSlot_AndTheMakerMayPlaceAgain()
    {
        var deal = await DealAsync(_factory);
        var session = await AdminSessionAsync(_factory);

        using var read = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/offers/{deal.Offer}", session);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var etag = Assert.Single(read.Headers.GetValues("ETag"));
        using var cancel = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/offers/{deal.Offer}", session,
            JsonSerializer.Serialize(new { status = "Cancelled" }), etag);
        var text = await cancel.Content.ReadAsStringAsync();
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, $"{(int)cancel.StatusCode}: {text}");

        Assert.Equal(OfferStatus.Cancelled, (await OfferAsync(_factory, deal.Offer)).Status);
        Assert.Empty(await HoldingSlotsAsync(deal.Negotiation, deal.Owner.Sub));
        var next = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 520m));
        Assert.Equal([next], await HoldingSlotsAsync(deal.Negotiation, deal.Owner.Sub));
    }

    // The previous release writes offers without their slots: during a deploy, or after a roll
    // back, an offer can leave Open while its slot stays held. The next place frees that slot.
    [Fact]
    public async Task ASlotLeftHeldForAnOfferNoLongerOpen_DoesNotBlockThePartysNextOffer()
    {
        var deal = await DealAsync(_factory);
        var stale = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 300m));
        await ReadAsync(_factory, db => db.Offers.Where(o => o.Id == stale)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OfferStatus.Declined)));
        Assert.Equal([stale], await HoldingSlotsAsync(deal.Negotiation, deal.Buyer.Sub));

        var next = await CreatedIdAsync(PlaceAsync(deal.Buyer.Client, deal.Negotiation, 310m));

        Assert.Equal([next], await HoldingSlotsAsync(deal.Negotiation, deal.Buyer.Sub));
        Assert.NotNull(await ReadAsync(_factory, db => db.OfferOpenSlots.AsNoTracking()
            .Where(s => s.OfferId == stale).Select(s => s.ReleasedAt).SingleAsync()));
        // The owner's open offer keeps its slot.
        Assert.Equal([deal.Offer], await HoldingSlotsAsync(deal.Negotiation, deal.Owner.Sub));
    }

    // One negotiation whose write faults does not stop the pass: the next one still expires.
    [Fact]
    public async Task ExpiryPass_ANegotiationThatFaults_TheNextOneStillExpires()
    {
        var now = DateTimeOffset.UtcNow;
        var first = await DealAsync(_factory);
        var second = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, first.Negotiation, now.AddMinutes(-1));
        await SetEndsAtAsync(_factory, second.Negotiation, now.AddMinutes(-1));
        var pair = new[] { first.Negotiation, second.Negotiation };
        // The pass reads in order of ID: the one it reads first is made to fault.
        var ordered = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking()
            .Where(n => pair.Contains(n.Id)).OrderBy(n => n.Id).Select(n => n.Id).ToListAsync());
        var faulty = ordered[0];
        var good = ordered[1];

        var faults = new List<Exception>();
        await using var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<DealowareDbContext>(o => o.AddInterceptors(new FaultOnNegotiationWrite(faulty)))));
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            Assert.True(await NegotiationExpiryPass.RunAsync(db, now, faults.Add) >= 1);
        }

        Assert.IsType<InvalidOperationException>(Assert.Single(faults));
        Assert.Equal(NegotiationStatus.Open, (await NegotiationAsync(_factory, faulty)).Status);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, good)).Status);

        // With the fault gone, the next pass ends it.
        Assert.True(await ReadAsync(_factory, db => NegotiationExpiryPass.RunAsync(db, now)) >= 1);
        Assert.Equal(NegotiationStatus.Expired, (await NegotiationAsync(_factory, faulty)).Status);
    }

    // ---- Support ----

    private static Task<HttpResponseMessage> WithdrawAsync(HttpClient party, Guid offerId)
        => party.PostAsync($"/offers/{offerId}/withdraw", null);

    /// <summary>A 400 <c>ValidationProblem</c> whose <c>errors.errors</c> holds <paramref name="message"/>.</summary>
    private static async Task AssertValidationAsync(HttpResponseMessage response, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors").GetProperty("errors");
        Assert.Contains(message, errors.EnumerateArray().Select(e => e.GetString()));
    }

    /// <summary>The offers of one party holding a slot in the negotiation.</summary>
    private Task<List<Guid>> HoldingSlotsAsync(Guid negotiation, string party)
        => ReadAsync(_factory, db => db.OfferOpenSlots.AsNoTracking()
            .Where(s => s.NegotiationId == negotiation && s.FromParticipantId == party && s.ReleasedAt == null)
            .Select(s => s.OfferId)
            .ToListAsync());

    /// <summary>Makes every write to the negotiation row of <paramref name="id"/> fail.</summary>
    private sealed class FaultOnNegotiationWrite(Guid id) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE \"Negotiations\"", StringComparison.Ordinal)
                && command.Parameters.Cast<DbParameter>().Any(p => Names(p.Value)))
            {
                throw new InvalidOperationException("The test made the write fail.");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private bool Names(object? value)
            => value is Guid g ? g == id : value is string s && string.Equals(s, id.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}

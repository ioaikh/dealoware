using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Profile.Dtos;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-26 (E4.4, task document 2.8): the signed deal. Stored at the accept, in its transaction,
/// one per negotiation, with its signature and key ID; both parties' contact emails by T14's
/// rule, from the grants the accept has just made; a grantor deleted before the accept gives
/// that party a null email; the listing as it stood, the offer, both subs and who owns the
/// listing; never a callback address, a login email or a display name. Run on both databases
/// (the PostgreSQL job's filter names the class). Its delivery to both parties' proved
/// addresses is in <c>EventEndToEndTests</c>. T20-27: each party's <c>contactEmailVerified</c>,
/// false with no Platform identity; true under the rule in <c>VerifiedEmailRuleTests</c>.
/// </summary>
[Collection("WebAppTests")]
public class DealRecordTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public DealRecordTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_26_TheAccept_StoresOneSignedDeal_WithBothEmails_TheOfferAndTheListing()
    {
        var deal = await DealAsync(_factory);
        var tag = TestIds.Letters(12);
        var ownerEmail = $"owner-{tag}@contact.example";
        var buyerEmail = $"buyer-{tag}@contact.example";
        await SetContactAsync(deal.Owner.Client, ownerEmail, $"owner-{tag}@login.example");
        await SetContactAsync(deal.Buyer.Client, buyerEmail, $"buyer-{tag}@login.example");

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        var record = Assert.Single(await RecordsAsync(deal.Negotiation));
        Assert.Equal(deal.Offer, record.OfferId);
        var signer = _factory.Services.GetRequiredService<EventSigner>();
        Assert.Equal(signer.KeyId, record.KeyId);
        Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(record.Body), record.Signature, signer.Keys.Published[0].PublicKey));

        var body = JsonDocument.Parse(record.Body).RootElement;
        Assert.Equal(DealRecord.Kind, body.GetProperty("kind").GetString());
        Assert.Equal(1, body.GetProperty("formatVersion").GetInt32());
        Assert.Equal(deal.Negotiation, body.GetProperty("negotiationId").GetGuid());
        Assert.Equal(deal.Offer, body.GetProperty("offerId").GetGuid());
        Assert.Equal(500m, body.GetProperty("amount").GetDecimal());
        Assert.Equal("USD", body.GetProperty("currency").GetString());
        Assert.Equal(TermsAsSent, body.GetProperty("terms").GetString());
        Assert.True(body.TryGetProperty("agreedAt", out _));

        // The buyer started the negotiation: party A. The owner is party B and owns the listing.
        var a = body.GetProperty("partyA");
        var b = body.GetProperty("partyB");
        Assert.Equal(deal.Buyer.Sub, a.GetProperty("sub").GetString());
        Assert.Equal(buyerEmail, a.GetProperty("contactEmail").GetString());
        Assert.False(a.GetProperty("ownsListing").GetBoolean());
        Assert.Equal(deal.Owner.Sub, b.GetProperty("sub").GetString());
        Assert.Equal(ownerEmail, b.GetProperty("contactEmail").GetString());
        Assert.True(b.GetProperty("ownsListing").GetBoolean());

        // T20-27: each party's verified member; with no Platform identity no email is verified,
        // and the format version stays 1.
        Assert.False(a.GetProperty("contactEmailVerified").GetBoolean());
        Assert.False(b.GetProperty("contactEmailVerified").GetBoolean());

        var listing = body.GetProperty("listing");
        Assert.Equal(deal.Listing, listing.GetProperty("id").GetGuid());
        Assert.Equal("sell", listing.GetProperty("intent").GetString());
        Assert.Equal("Listing item", listing.GetProperty("entities")[0].GetProperty("name").GetString());

        // Never a login email or a display name.
        Assert.DoesNotContain("login.example", record.Body, StringComparison.OrdinalIgnoreCase);
        var names = await ReadAsync(_factory, db => db.Participants.AsNoTracking()
            .Where(p => p.Sub == deal.Owner.Sub || p.Sub == deal.Buyer.Sub)
            .Select(p => p.DisplayName)
            .ToListAsync());
        Assert.Equal(2, names.Count);
        Assert.All(names, n => Assert.DoesNotContain(n!, record.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("displayName", record.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("callback", record.Body, StringComparison.OrdinalIgnoreCase);

        // The deal event, after the accept's other events.
        var events = await ReadAsync(_factory, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == deal.Negotiation).OrderBy(e => e.Sequence).ToListAsync());
        Assert.Equal(EngineEvent.Deal, events[^1].Type);
        Assert.Equal(deal.Offer, events[^1].OfferId);
        Assert.Equal(deal.Buyer.Sub, events[^1].ActorSub);
    }

    [Fact]
    public async Task T17_26_AGrantorDeletedBeforeTheAccept_HasANullEmail()
    {
        var deal = await DealAsync(_factory);
        var tag = TestIds.Letters(12);
        await SetContactAsync(deal.Owner.Client, $"owner-{tag}@contact.example", $"owner-{tag}@login.example");
        var buyerEmail = $"buyer-{tag}@contact.example";
        await SetContactAsync(deal.Buyer.Client, buyerEmail, $"buyer-{tag}@login.example");
        await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == deal.Owner.Sub)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

        using var accept = await AcceptAsync(deal.Buyer.Client, deal.Offer);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        var body = JsonDocument.Parse(Assert.Single(await RecordsAsync(deal.Negotiation)).Body).RootElement;
        Assert.Equal(JsonValueKind.Null, body.GetProperty("partyB").GetProperty("contactEmail").ValueKind);
        Assert.Equal(buyerEmail, body.GetProperty("partyA").GetProperty("contactEmail").GetString());
        Assert.False(body.GetProperty("partyB").GetProperty("contactEmailVerified").GetBoolean());
    }

    [Fact]
    public async Task T17_26_ARefusedAccept_StoresNoDeal_AndARepeatStoresNoSecond()
    {
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        using (var again = await AcceptAsync(deal.Buyer.Client, deal.Offer))
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        using (var refused = await AcceptAsync(other.Buyer.Client, other.Offer))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        Assert.Single(await RecordsAsync(deal.Negotiation));
        Assert.Empty(await RecordsAsync(other.Negotiation));
    }

    private Task<List<DealRecord>> RecordsAsync(Guid negotiation)
        => ReadAsync(_factory, db => db.DealRecords.AsNoTracking().Where(d => d.NegotiationId == negotiation).ToListAsync());

    private static async Task SetContactAsync(HttpClient client, string contactEmail, string loginEmail)
    {
        using var response = await client.PatchAsJsonAsync("/profile", new UpdateProfileRequest
        {
            ContactEmail = contactEmail,
            LoginEmail = loginEmail
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

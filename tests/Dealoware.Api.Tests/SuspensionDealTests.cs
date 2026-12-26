using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-12 to T24-15 (E3.1, E4.1, E4.3, E4.4, E6.7, task document 3.4, 3.5): what the other side meets
/// while a party is suspended. No contact email of theirs, in a read, in an accept's answer or its
/// replay, or in a deal signed meanwhile, and all of it back after the reinstatement but the signed
/// deal, which is never rewritten. Their negotiations and offers stay as they are, and the other side
/// can still move. A new start is refused in the words of a paused listing.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionDealTests : IClassFixture<SuspensionDealTests.Host>
{
    /// <summary>One host for the class: every test has its own parties and listings.</summary>
    public sealed class Host : IAsyncDisposable, IDisposable
    {
        public PlatformTestHost Engine { get; } = new();

        public ValueTask DisposeAsync() => Engine.DisposeAsync();

        public void Dispose() => Engine.Dispose();
    }

    private readonly PlatformTestHost _host;

    public SuspensionDealTests(Host host)
    {
        _host = host.Engine;
    }

    /// <summary>An owner and a buyer with verified emails, a listing, the buyer's negotiation and the owner's open offer.</summary>
    private sealed record Parties(ListingParty Owner, string OwnerEmail, ListingParty Buyer, string BuyerEmail, Guid Listing, Side Side);

    private async Task<Parties> PartiesAsync()
    {
        var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());
        var owner = await PlatformPartyAsync(_host, ownerEmail);
        var buyer = await PlatformPartyAsync(_host, buyerEmail);
        var listing = await CreateIdAsync(owner.Client);
        return new Parties(owner, ownerEmail, buyer, buyerEmail, listing, await SideAsync(owner, buyer, listing));
    }

    private static async Task<JsonElement> AcceptWithKeyAsync(HttpClient client, Guid offer, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/offers/{offer}/accept");
        request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request);
        return await JsonOf(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return await JsonOf(response, HttpStatusCode.OK);
    }

    private static void AssertEmail(JsonElement answer, string email)
    {
        Assert.Equal(email, answer.GetProperty("counterpartyContactEmail").GetString());
        Assert.True(answer.GetProperty("counterpartyContactEmailVerified").GetBoolean());
    }

    /// <summary>The form T20 uses for an email that is not verified: no email, and "not verified".</summary>
    private static void AssertNoEmail(JsonElement answer, string email)
    {
        Assert.True(!answer.TryGetProperty("counterpartyContactEmail", out var shown) || shown.ValueKind == JsonValueKind.Null, answer.ToString());
        Assert.False(answer.GetProperty("counterpartyContactEmailVerified").GetBoolean());
        Assert.DoesNotContain(email, answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
        // Nothing says why.
        Assert.DoesNotContain("suspend", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    // ---- T24-12: the contact reads, the accept's answer and its replay --------------------------

    [Fact]
    public async Task T24_12_WhileSuspended_BothContactReads_AndTheAcceptsReplay_ShowNoEmail_AndShowItAgainAfter()
    {
        var p = await PartiesAsync();
        var key = "accept-" + TestIds.Letters(10);
        AssertEmail(await AcceptWithKeyAsync(p.Buyer.Client, p.Side.Offer, key), p.OwnerEmail);

        async Task<JsonElement[]> AnswersAsync() =>
        [
            await GetAsync(p.Buyer.Client, $"/negotiations/{p.Side.Negotiation}"),
            await GetAsync(p.Buyer.Client, $"/offers/{p.Side.Offer}"),
            await AcceptWithKeyAsync(p.Buyer.Client, p.Side.Offer, key),
        ];

        Assert.All(await AnswersAsync(), a => AssertEmail(a, p.OwnerEmail));

        await SuspendAsync(_host, p.Owner.Sub);
        Assert.All(await AnswersAsync(), a => AssertNoEmail(a, p.OwnerEmail));

        await ReinstateAsync(_host, p.Owner.Sub);
        Assert.All(await AnswersAsync(), a => AssertEmail(a, p.OwnerEmail));
        // And the other way, all along: the owner reads the buyer's.
        AssertEmail(await GetAsync(p.Owner.Client, $"/negotiations/{p.Side.Negotiation}"), p.BuyerEmail);
    }

    [Fact]
    public async Task T24_12_AnAcceptMadeDuringTheSuspension_AnswersNoEmail_AndItsReplayShowsItAfter()
    {
        var p = await PartiesAsync();
        await SuspendAsync(_host, p.Owner.Sub);
        var key = "accept-" + TestIds.Letters(10);

        var accepted = await AcceptWithKeyAsync(p.Buyer.Client, p.Side.Offer, key);
        Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
        Assert.True(accepted.GetProperty("includesContactEmail").GetBoolean());
        AssertNoEmail(accepted, p.OwnerEmail);
        AssertNoEmail(await AcceptWithKeyAsync(p.Buyer.Client, p.Side.Offer, key), p.OwnerEmail);

        await ReinstateAsync(_host, p.Owner.Sub);
        AssertEmail(await AcceptWithKeyAsync(p.Buyer.Client, p.Side.Offer, key), p.OwnerEmail);
        AssertEmail(await GetAsync(p.Buyer.Client, $"/negotiations/{p.Side.Negotiation}"), p.OwnerEmail);
        AssertEmail(await GetAsync(p.Buyer.Client, $"/offers/{p.Side.Offer}"), p.OwnerEmail);
    }

    // ---- T24-13: the signed deal ----------------------------------------------------------------

    /// <summary>The deal's stored body, as text, with its signature checked against the engine's published key.</summary>
    private async Task<string> SignedDealAsync(Guid negotiation)
    {
        var record = await ReadAsync(_host, db => db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation));
        var signer = _host.Services.GetRequiredService<EventSigner>();
        Assert.Equal(signer.KeyId, record.KeyId);
        Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(record.Body), record.Signature, signer.Keys.Published[0].PublicKey));
        return record.Body;
    }

    private static void AssertDealParty(string deal, string party, string sub, string? email)
    {
        var side = JsonDocument.Parse(deal).RootElement.GetProperty(party);
        Assert.Equal(sub, side.GetProperty("sub").GetString());
        Assert.Equal(email, side.GetProperty("contactEmail").GetString());
        Assert.Equal(email is not null, side.GetProperty("contactEmailVerified").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T24_13_ADealSignedDuringTheSuspension_HoldsNoEmailOfThatParty_IsSigned_AndIsNeverRewritten(bool ownerSuspended)
    {
        var p = await PartiesAsync();
        var (suspended, mover) = ownerSuspended ? (p.Owner, p.Buyer) : (p.Buyer, p.Owner);
        // The offer to accept is the suspended party's own, made before the suspension.
        var offer = ownerSuspended ? p.Side.Offer : await CreatedIdAsync(CounterAsync(p.Buyer.Client, p.Side.Offer, 450m));
        await SuspendAsync(_host, suspended.Sub);

        await OkAsync(AcceptAsync(mover.Client, offer));

        // The buyer started the negotiation: party A.
        var deal = await SignedDealAsync(p.Side.Negotiation);
        AssertDealParty(deal, "partyA", p.Buyer.Sub, ownerSuspended ? p.BuyerEmail : null);
        AssertDealParty(deal, "partyB", p.Owner.Sub, ownerSuspended ? null : p.OwnerEmail);
        Assert.DoesNotContain("suspend", deal, StringComparison.OrdinalIgnoreCase);

        // The reinstatement gives the email back in the read, not in the deal.
        await ReinstateAsync(_host, suspended.Sub);
        AssertEmail(await GetAsync(mover.Client, $"/negotiations/{p.Side.Negotiation}"), ownerSuspended ? p.OwnerEmail : p.BuyerEmail);
        Assert.Equal(deal, await SignedDealAsync(p.Side.Negotiation));
    }

    [Fact]
    public async Task T24_13_ADealSignedBeforeTheSuspension_IsUnchanged()
    {
        var p = await PartiesAsync();
        await OkAsync(AcceptAsync(p.Buyer.Client, p.Side.Offer));
        var deal = await SignedDealAsync(p.Side.Negotiation);
        AssertDealParty(deal, "partyB", p.Owner.Sub, p.OwnerEmail);

        await SuspendAsync(_host, p.Owner.Sub);
        Assert.Equal(deal, await SignedDealAsync(p.Side.Negotiation));
        await ReinstateAsync(_host, p.Owner.Sub);
        Assert.Equal(deal, await SignedDealAsync(p.Side.Negotiation));
    }

    // ---- T24-14: negotiations and offers --------------------------------------------------------

    [Fact]
    public async Task T24_14_ASuspension_AndAReinstatement_ChangeNoListingNegotiationOrOffer()
    {
        var p = await PartiesAsync();
        var another = await PlatformPartyAsync(_host);
        await SideAsync(p.Owner, another, p.Listing);
        var before = await SnapshotAsync(_host, p.Listing);

        foreach (var sub in new[] { p.Owner.Sub, p.Buyer.Sub })
        {
            await SuspendAsync(_host, sub);
            Assert.Equal(before, await SnapshotAsync(_host, p.Listing));
        }

        foreach (var sub in new[] { p.Owner.Sub, p.Buyer.Sub })
        {
            await ReinstateAsync(_host, sub);
            Assert.Equal(before, await SnapshotAsync(_host, p.Listing));
        }
    }

    [Theory]
    [InlineData("accept", NegotiationStatus.Agreed, OfferStatus.Accepted)]
    [InlineData("counter", NegotiationStatus.Open, OfferStatus.Superseded)]
    [InlineData("decline", NegotiationStatus.Open, OfferStatus.Declined)]
    [InlineData("close", NegotiationStatus.Closed, OfferStatus.Cancelled)]
    public async Task T24_14_TheOtherParty_CanStillAccept_Counter_Decline_AndClose(string move, NegotiationStatus negotiation, OfferStatus offer)
    {
        var p = await PartiesAsync();
        await SuspendAsync(_host, p.Owner.Sub);

        switch (move)
        {
            case "accept":
                await OkAsync(AcceptAsync(p.Buyer.Client, p.Side.Offer));
                break;
            case "counter":
                await CreatedIdAsync(CounterAsync(p.Buyer.Client, p.Side.Offer, 450m));
                break;
            case "decline":
                await OkAsync(DeclineAsync(p.Buyer.Client, p.Side.Offer));
                break;
            default:
                await OkAsync(CloseAsync(p.Buyer.Client, p.Side.Negotiation));
                break;
        }

        Assert.Equal(negotiation, await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == p.Side.Negotiation).Select(n => n.Status).SingleAsync()));
        Assert.Equal(offer, (await OfferAsync(_host, p.Side.Offer)).Status);
        // The suspended party moves nothing.
        await AssertSuspendedAsync(CloseAsync(p.Owner.Client, p.Side.Negotiation));
    }

    // ---- T24-15: the start ----------------------------------------------------------------------

    [Fact]
    public async Task T24_15_AStartAgainstASuspendedOwner_Is409_ByteForByteAsAPausedListing_AndAfterTheReinstatement201()
    {
        var owner = await PlatformPartyAsync(_host);
        var pausedOwner = await PlatformPartyAsync(_host);
        var buyer = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        var paused = await CreateIdAsync(pausedOwner.Client);
        await SetStatusAsync(_host, paused, ListingStatus.Paused);

        await SuspendAsync(_host, owner.Sub);
        using (var refused = await StartAsync(buyer.Client, listing))
        using (var row8 = await StartAsync(buyer.Client, paused))
        {
            Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (refused.StatusCode, row8.StatusCode));
            Assert.Equal(await row8.Content.ReadAsByteArrayAsync(), await refused.Content.ReadAsByteArrayAsync());
            Assert.Equal(row8.Content.Headers.ContentType?.ToString(), refused.Content.Headers.ContentType?.ToString());
            Assert.Equal(row8.Headers.Select(h => h.Key).Order(), refused.Headers.Select(h => h.Key).Order());
        }

        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
        await ReinstateAsync(_host, owner.Sub);
        await StartIdAsync(buyer.Client, listing);
        Assert.Equal(1, await NegotiationCountAsync(_host, listing));
    }
}

using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13's shared steps for the <c>NegotiationDeal...</c> classes: the refusals of spec §12 word
/// for word, a listing with its owner and its buyers, and the rows a deal writes, as stored.
/// </summary>
internal static partial class NegotiationDealHelper
{
    /// <summary>Spec §12, row 3: place, counter, accept or decline in a Paused negotiation.</summary>
    public const string PausedRefusal =
        "This negotiation is paused: the item was agreed in another negotiation. It can only be closed, until the owner reopens the listing.";

    /// <summary>Spec §12, row 4: place, counter, accept, decline or close in an Agreed negotiation.</summary>
    public const string AgreedRefusal =
        "This negotiation is Agreed: the deal is made. Nothing more can be offered, accepted, declined, countered or closed in it.";

    /// <summary>Spec §12, row 5: the item was just agreed in another negotiation.</summary>
    public const string AgreedElsewhere = "This item has just been agreed in another negotiation.";

    /// <summary>Spec §12, row 6: a single deal on a listing that cannot be reserved now.</summary>
    public const string CannotReserve = "This listing cannot be reserved now, so the offer cannot be accepted.";

    /// <summary>Spec §11.3, item 1: the owner move of a Reserved listing.</summary>
    public const string OwnerMoveReserved =
        "This listing is reserved by a deal. It cannot be moved to another owner until its owner completes or reopens it.";

    /// <summary>Spec §11.3, item 2, for one negotiation.</summary>
    public const string OwnerMoveOneLive = "This listing has 1 open or paused negotiation. Close it first, then move the listing.";

    /// <summary>Spec §11.3, item 2, for <paramref name="n"/> negotiations.</summary>
    public static string OwnerMoveLive(int n) => $"This listing has {n} open or paused negotiations. Close them first, then move the listing.";

    /// <summary>The 409 of a refusal: <c>{ "error": message }</c> and nothing else.</summary>
    public static Task<string> AssertRefusedAsync(HttpResponseMessage response, string message)
        => NegotiationStartHelper.AssertErrorAsync(response, HttpStatusCode.Conflict, message);

    /// <summary>
    /// A listing of <paramref name="owner"/>'s (single unless <paramref name="repeatable"/>), a
    /// negotiation started on it by <paramref name="buyer"/>, and an open offer in it from the
    /// owner to the buyer, which the buyer may accept.
    /// </summary>
    public static async Task<Side> SideAsync(ListingParty owner, ListingParty buyer, Guid listing, decimal amount = 500m)
    {
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, amount));
        return new Side(buyer, negotiation, offer);
    }

    /// <summary>An owner, a listing of theirs, and one buyer's negotiation with an offer to accept.</summary>
    public static async Task<Deal> DealAsync(WebApplicationFactory<Program> host, bool repeatable = false)
    {
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client, repeatable ? RepeatableBody() : Body());
        var side = await SideAsync(owner, buyer, listing);
        return new Deal(owner, listing, side);
    }

    /// <summary>Another buyer on the deal's listing, with an open offer from the owner.</summary>
    public static async Task<Side> AnotherSideAsync(WebApplicationFactory<Program> host, Deal deal, decimal amount = 480m)
        => await SideAsync(deal.Owner, await RegisterAsync(host, "another"), deal.Listing, amount);

    public static Task<List<ListingReservation>> ReservationsAsync(WebApplicationFactory<Program> host, Guid listing)
        => ReadAsync(host, db => db.ListingReservations.AsNoTracking()
            .Where(r => r.ArtifactId == listing)
            .OrderBy(r => r.ReservedAt).ThenBy(r => r.Id)
            .ToListAsync());

    public static Task<int> GrantCountOfNegotiationAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.AcceptGrants.CountAsync(g => g.NegotiationId == negotiation));

    public static Task<List<Offer>> OffersOfNegotiationAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.Offers.AsNoTracking()
            .Where(o => o.NegotiationId == negotiation)
            .OrderBy(o => o.CreatedAt).ThenBy(o => o.Id)
            .ToListAsync());

    /// <summary>
    /// Everything a deal can write on a listing, as one string: the listing row's status,
    /// version, mark and time of change, every negotiation row and every offer row (status,
    /// version, time of change, <c>PausedAt</c>), the reservations and the contact grants of
    /// every offer. Two equal snapshots mean nothing was written.
    /// </summary>
    public static async Task<string> SnapshotAsync(WebApplicationFactory<Program> host, Guid listing)
    {
        var artifact = await ListingAsync(host, listing);
        var negotiations = await NegotiationsOfListingAsync(host, listing);
        var offers = await OffersOfListingAsync(host, listing);
        var reservations = await ReservationsAsync(host, listing);
        var offerIds = offers.Select(o => o.Id).ToList();
        var grants = await ReadAsync(host, db => db.AcceptGrants.AsNoTracking()
            .Where(g => offerIds.Contains(g.OfferId))
            .Select(g => g.Id)
            .ToListAsync());
        return string.Join(
            "\n",
            new[] { $"listing {artifact.StoredStatus} v{artifact.Version} mark{artifact.SearchTextVersion} {artifact.UpdatedAt?.UtcTicks}" }
                .Concat(negotiations.Select(n => $"n {n.Id} {n.Status} v{n.Version} {n.UpdatedAt?.UtcTicks} p{n.PausedAt?.UtcTicks} d{n.DeletedAt?.UtcTicks}"))
                .Concat(offers.Select(o => $"o {o.Id} {o.Status} v{o.Version} {o.UpdatedAt?.UtcTicks}"))
                .Concat(reservations.Select(r => $"r {r.Id} {r.NegotiationId} {r.OfferId} {r.Reason} {r.ReleasedAt?.UtcTicks}"))
                .Append($"grants {string.Join(",", grants.Order())}"));
    }

    /// <summary>A negotiation's status as a party reads it, through <c>GET /negotiations/{id}</c>.</summary>
    public static async Task<string> StatusReadAsync(HttpClient party, Guid negotiation)
    {
        using var read = await party.GetAsync($"/negotiations/{negotiation}");
        var text = await read.Content.ReadAsStringAsync();
        Assert.True(read.StatusCode == HttpStatusCode.OK, $"read: {(int)read.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("status").GetString()!;
    }

    /// <summary>Sets a negotiation's status in the database, as no call of T13a reaches it (a seeded row).</summary>
    public static Task SetNegotiationStatusAsync(
        WebApplicationFactory<Program> host, Guid negotiation, NegotiationStatus status, DateTimeOffset? pausedAt = null)
        => ReadAsync(host, db => db.Negotiations
            .Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, status)
                .SetProperty(n => n.PausedAt, pausedAt)));

    /// <summary>The operator's owner move of a listing (E5), with the listing's edit token read first.</summary>
    public static async Task<HttpResponseMessage> OwnerMoveAsync(
        WebApplicationFactory<Program> host, Guid listing, string newOwner, Guid session)
        => await AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
            JsonSerializer.Serialize(new { ownerParticipantId = newOwner }), await AdminETagAsync(host, session, listing));

    /// <summary>
    /// The owner move's refusal of spec §11.3: 400, the console's <c>BadRequest</c>, and a
    /// <c>fields</c> map holding only <c>ownerParticipantId</c> with the message.
    /// </summary>
    public static async Task AssertOwnerMoveRefusedAsync(HttpResponseMessage response, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("BadRequest", body.GetProperty("error").GetString());
        var only = Assert.Single(body.GetProperty("fields").EnumerateObject());
        Assert.Equal("ownerParticipantId", only.Name);
        Assert.Equal(message, only.Value.GetString());
    }

    /// <summary>One side of a deal: a buyer, their negotiation, and the owner's open offer in it to the buyer.</summary>
    public sealed record Side(ListingParty Buyer, Guid Negotiation, Guid Offer);

    /// <summary>An owner, their listing, and the first buyer's side.</summary>
    public sealed record Deal(ListingParty Owner, Guid Listing, Side First)
    {
        public ListingParty Buyer => First.Buyer;
        public Guid Negotiation => First.Negotiation;
        public Guid Offer => First.Offer;
    }
}

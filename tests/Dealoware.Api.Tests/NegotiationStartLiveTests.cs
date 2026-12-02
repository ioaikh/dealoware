using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §7 (T12-11): a caller's second live negotiation on one listing is refused, row 12,
/// naming the live one created first. Live: Open, not removed, and its end time null or later
/// than now, whichever side the caller is on, with no regard to its start time.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartLiveTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartLiveTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T12_11_ASecondStartBySameCaller_Is409Row12_WithTheFirstsId_AndNothingIsStored()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartIdAsync(buyer.Client, listing);

        using var second = await StartAsync(buyer.Client, listing);

        await AssertRow12Async(second, first);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_11_AfterTheFirstIsClosed_TheStartIs201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartIdAsync(buyer.Client, listing);
        await OkAsync(buyer.Client.PostAsync($"/negotiations/{first}/close", null));

        var second = await StartIdAsync(buyer.Client, listing);

        Assert.NotEqual(first, second);
        Assert.Equal(2, await NegotiationCountAsync(_factory, listing));
    }

    [Fact]
    public async Task T12_11_AfterTheFirstsEndTimeHasPassed_TheStartIs201_AndTheFirstRowIsNotChanged()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartIdAsync(buyer.Client, listing, "buy", endsAt: DateTimeOffset.UtcNow.AddDays(1));
        var ended = DateTimeOffset.UtcNow.AddMinutes(-1);
        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == first)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, ended)));
        var before = await NegotiationRowAsync(first);
        Assert.Equal(NegotiationStatus.Open, before.Status);

        var second = await StartIdAsync(buyer.Client, listing);

        Assert.NotEqual(first, second);
        var after = await NegotiationRowAsync(first);
        Assert.Equal(NegotiationStatus.Open, after.Status);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(before.EndsAt, after.EndsAt);
    }

    [Fact]
    public async Task T12_11_ADifferentParticipantOnTheSameListing_Is201()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var other = await RegisterAsync(_factory, "other");
        var listing = await CreateIdAsync(owner.Client);
        await StartIdAsync(buyer.Client, listing);

        await StartIdAsync(other.Client, listing);

        Assert.Equal(2, await NegotiationCountAsync(_factory, listing));
    }

    // Spec §7.3: a negotiation of the old call's shape, the caller party B and the owner not a
    // party, counts for the caller like any other.
    [Fact]
    public async Task T12_11_AnOldShapeNegotiation_WithTheCallerAsPartyB_IsCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        var listing = await CreateIdAsync(owner.Client);
        var seeded = await SeedAsync(listing, third.Sub, buyer.Sub, "sell", "buy");

        using var response = await StartAsync(buyer.Client, listing);

        await AssertRow12Async(response, seeded);
        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
    }

    // ... and one in which the caller is not a party does not count.
    [Fact]
    public async Task T12_11_AnOldShapeNegotiation_WithoutTheCaller_IsNotCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        var fourth = await RegisterAsync(_factory, "fourth");
        var listing = await CreateIdAsync(owner.Client);
        await SeedAsync(listing, third.Sub, fourth.Sub, "sell", "buy");

        await StartIdAsync(buyer.Client, listing);
    }

    [Fact]
    public async Task T12_11_ASoftDeletedLiveNegotiation_IsNotCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var first = await StartIdAsync(buyer.Client, listing);
        await ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == first)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));

        var second = await StartIdAsync(buyer.Client, listing);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task T12_11_ALiveNegotiationOnAnotherListing_IsNotCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var another = await CreateIdAsync(owner.Client);
        await StartIdAsync(buyer.Client, another);

        await StartIdAsync(buyer.Client, listing);

        Assert.Equal(1, await NegotiationCountAsync(_factory, listing));
        Assert.Equal(1, await NegotiationCountAsync(_factory, another));
    }

    [Fact]
    public async Task T12_11_ALiveNegotiationWhoseStartIsInTheFuture_IsCounted()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var future = await StartIdAsync(
            buyer.Client, listing, "buy", DateTimeOffset.UtcNow.AddDays(10), DateTimeOffset.UtcNow.AddDays(20));

        using var response = await StartAsync(buyer.Client, listing);

        await AssertRow12Async(response, future);
    }

    // With two live ones (only possible through old rows or seeds), the one created first is
    // named: by CreatedAt, and then by ID.
    [Fact]
    public async Task T12_11_WithTwoLiveOnes_TheOneCreatedFirstIsNamed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var third = await RegisterAsync(_factory, "third");
        var listing = await CreateIdAsync(owner.Client);
        var a = await SeedAsync(listing, third.Sub, buyer.Sub, "sell", "buy");
        var b = await SeedAsync(listing, buyer.Sub, owner.Sub, "buy", "sell");
        var earlier = DateTimeOffset.UtcNow.AddHours(-2);

        // The ID the database orders later is the one created first, so the order by CreatedAt
        // is seen.
        var first = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking()
            .Where(n => n.Id == a || n.Id == b)
            .OrderByDescending(n => n.Id)
            .Select(n => n.Id)
            .FirstAsync());
        var second = first == a ? b : a;
        await SetCreatedAtAsync(first, earlier);
        await SetCreatedAtAsync(second, earlier.AddHours(1));

        using (var response = await StartAsync(buyer.Client, listing))
            await AssertRow12Async(response, first);

        // Created at the same time: the smaller ID, as the database orders it.
        await SetCreatedAtAsync(second, earlier);
        var expected = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking()
            .Where(n => n.Id == first || n.Id == second)
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .FirstAsync());
        using (var response = await StartAsync(buyer.Client, listing))
            await AssertRow12Async(response, expected);
    }

    // ---- Support ----

    private static async Task AssertRow12Async(HttpResponseMessage response, Guid live)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["error", "negotiationId"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(NegotiationEndpoints.LiveNegotiationExists, body.GetProperty("error").GetString());
        Assert.Equal(live, body.GetProperty("negotiationId").GetGuid());
    }

    private Task<Negotiation> NegotiationRowAsync(Guid id)
        => ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));

    /// <summary>A negotiation stored directly, as the old call or an admin seed made them.</summary>
    private Task<Guid> SeedAsync(Guid listing, string partyA, string partyB, string intentA, string intentB)
        => ReadAsync(_factory, async db =>
        {
            var (negotiation, errors) = Negotiation.Create(listing, partyA, partyB, intentA, intentB);
            Assert.True(negotiation is not null, string.Join("; ", errors));
            db.Negotiations.Add(negotiation);
            await db.SaveChangesAsync();
            return negotiation.Id;
        });

    private Task SetCreatedAtAsync(Guid id, DateTimeOffset at)
        => ReadAsync(_factory, db => db.Negotiations
            .Where(n => n.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.CreatedAt, at)));
}

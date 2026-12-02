using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §5 (T12-09, T12-10): the intent rule over HTTP. Every word of the table with each
/// of its partners, and with one that is not; the worked examples of §5.5; and listing
/// intents that are not in the table, up to 256 characters, stored whole (on PostgreSQL in
/// the widened column, in CI's PostgreSQL job).
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartIntentTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationStartIntentTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<string> TableWords()
    {
        var data = new TheoryData<string>();
        foreach (var word in IntentComplement.GetAllIntents().Order(StringComparer.Ordinal))
            data.Add(word);
        return data;
    }

    // ---- T12-09 ----

    [Theory]
    [MemberData(nameof(TableWords))]
    public async Task T12_09_EachWordAsTheListingsIntent_TakesEachPartner_AndRefusesAnotherIntentWithRow11(string word)
    {
        Assert.Equal(44, IntentComplement.GetAllIntents().Count);
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var partners = IntentComplement.PartnersOf(word);
        Assert.InRange(partners.Count, 1, 2);

        foreach (var partner in partners)
        {
            var listing = await CreateIdAsync(owner.Client, Body(intent: word));
            var id = await StartIdAsync(buyer.Client, listing, partner);
            var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));
            Assert.Equal(partner, row.PartyAIntent);
            Assert.Equal(word, row.PartyBIntent);
            Assert.Equal(buyer.Sub, row.PartyAParticipantId);
            Assert.Equal(owner.Sub, row.PartyBParticipantId);
        }

        // One intent that is not a partner: the word itself, or, for a word that is its own
        // partner, the other word that is (exchange and swap are not partners of each other).
        var notAPartner = word switch
        {
            "exchange" => "swap",
            "swap" => "exchange",
            _ => word
        };
        Assert.DoesNotContain(notAPartner, partners);
        var refusedListing = await CreateIdAsync(owner.Client, Body(intent: word));

        using var refused = await StartAsync(buyer.Client, refusedListing, notAPartner);

        var named = string.Join(" or ", partners.Select(p => $"\"{p}\""));
        await AssertValidationAsync(
            refused,
            (NegotiationEndpoints.CallerIntentField,
                [$"Intents are not complementary. This listing's intent is \"{word}\"; send callerIntent {named}."]));
        Assert.Equal(0, await NegotiationCountAsync(_factory, refusedListing));
    }

    [Fact]
    public async Task T12_09_TheNormalForm_AppliesToBothIntents()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body(intent: "  Rent Out "));

        var id = await StartIdAsync(buyer.Client, listing, " RENT IN ");

        var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));
        Assert.Equal("rent in", row.PartyAIntent);
        Assert.Equal("rent out", row.PartyBIntent);
    }

    /// <summary>Spec §5.5: the listing's intent as stored, the caller's as sent, and the result.</summary>
    public static TheoryData<string, string, string?, string?, string?> WorkedExamples => new()
    {
        { "sell", "buy", "buy", "sell", null },
        { "Sell", " BUY ", "buy", "sell", null },
        { "sell", "sell", null, null, "Intents are not complementary. This listing's intent is \"sell\"; send callerIntent \"buy\"." },
        { "Rent Out", "rent in", "rent in", "rent out", null },
        { "rent out", "rent", "rent", "rent out", null },
        { "rent out", "lease", null, null, "Intents are not complementary. This listing's intent is \"rent out\"; send callerIntent \"rent\" or \"rent in\"." },
        { "rent in", "rent", null, null, "Intents are not complementary. This listing's intent is \"rent in\"; send callerIntent \"rent out\"." },
        { "exchange", "exchange", "exchange", "exchange", null },
        { "exchange", "swap", null, null, "Intents are not complementary. This listing's intent is \"exchange\"; send callerIntent \"exchange\"." },
        { "barter", "buy", "buy", "barter", null },
        { "rent  out", "sell", "sell", "rent  out", null },
        { "Exchange my bike for a laptop", "trade", "trade", "exchange my bike for a laptop", null },
    };

    [Theory]
    [MemberData(nameof(WorkedExamples))]
    public async Task T12_09_TheWorkedExamplesOfSection5_5(
        string listingIntent, string callerIntent, string? partyAIntent, string? partyBIntent, string? refusal)
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var listing = await CreateIdAsync(owner.Client, Body(intent: listingIntent));

        using var response = await StartAsync(buyer.Client, listing, callerIntent);

        if (refusal is not null)
        {
            await AssertValidationAsync(response, (NegotiationEndpoints.CallerIntentField, [refusal]));
            Assert.Equal(0, await NegotiationCountAsync(_factory, listing));
            return;
        }

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(partyAIntent, body.GetProperty("partyAIntent").GetString());
        Assert.Equal(partyBIntent, body.GetProperty("partyBIntent").GetString());
        var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.ArtifactId == listing));
        Assert.Equal(partyAIntent, row.PartyAIntent);
        Assert.Equal(partyBIntent, row.PartyBIntent);
    }

    // ---- T12-10: listing intents not in the table (decision 80) ----

    /// <summary>A listing intent of exactly 256 characters, the listing's limit, with capitals and inner spaces.</summary>
    private static readonly string Long256 = BuildLong256();

    private static string BuildLong256()
    {
        var text = "Swap My Old Road Bike For ";
        while (text.Length < 256)
            text += "A Laptop And ";
        text = text[..256];
        if (char.IsWhiteSpace(text[^1]))
            text = text[..255] + "X";
        return text;
    }

    public static TheoryData<string> IntentsNotInTheTable => new()
    {
        "barter",
        "rent  out",
        "Exchange my bike for a laptop",
        Long256,
    };

    [Theory]
    [MemberData(nameof(IntentsNotInTheTable))]
    public async Task T12_10_AListingIntentNotInTheTable_TakesTheCallersOwnIntent_AndStoresTheWholeListingIntent(string listingIntent)
    {
        Assert.Equal(256, Long256.Length);
        Assert.False(IntentComplement.IsInTable(listingIntent));
        var owner = await RegisterAsync(_factory, "owner");
        var listing = await CreateIdAsync(owner.Client, Body(intent: listingIntent));
        var expectedB = IntentComplement.Normalize(listingIntent);

        foreach (var callerIntent in new[] { "sell", "buy", "barter", new string('t', 50) })
        {
            var buyer = await RegisterAsync(_factory, "buyer");

            using var response = await StartAsync(buyer.Client, listing, callerIntent);

            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{callerIntent}: {(int)response.StatusCode}: {text}");
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal(callerIntent, body.GetProperty("partyAIntent").GetString());
            Assert.Equal(expectedB, body.GetProperty("partyBIntent").GetString());

            var id = body.GetProperty("id").GetGuid();
            var row = await ReadAsync(_factory, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));
            Assert.Equal(callerIntent, row.PartyAIntent);
            Assert.Equal(expectedB, row.PartyBIntent);
            Assert.Equal(listingIntent.Trim().Length, row.PartyBIntent.Length);

            // And read back through the engine.
            using var read = await owner.Client.GetAsync($"/negotiations/{id}");
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal(expectedB, (await JsonAsync(read)).GetProperty("partyBIntent").GetString());
        }

        Assert.Equal(4, await NegotiationCountAsync(_factory, listing));
    }
}

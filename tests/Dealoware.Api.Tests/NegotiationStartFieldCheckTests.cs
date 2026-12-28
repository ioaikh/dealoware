using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationStartHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-10 and T61-13 (E3.1, E3.12, task document 2.4, 2.5, 3.2): the check of the intent of a
/// negotiation's start. Refused and not sure are both a 400 under <c>callerIntent</c> with nothing
/// stored, since a negotiation is never held; an unknown but sensible intent passes with the starting
/// setup, and the 44 words of the intents table pass whatever the end rule says; a retry key's replay
/// is answered before the check. Runs on SQLite, and in the PostgreSQL CI job, which runs this class
/// by its name.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationStartFieldCheckTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private const string Field = NegotiationEndpoints.CallerIntentField;

    private readonly FieldCheckHost _host;

    public NegotiationStartFieldCheckTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private async Task<(ListingParty Owner, ListingParty Buyer, Guid Listing)> SetUpAsync(string intent = "sell")
    {
        var owner = await RegisterAsync(_host, "owner");
        var buyer = await RegisterAsync(_host, "buyer");
        return (owner, buyer, await CreateIdAsync(owner.Client, Body(intent: intent)));
    }

    /// <summary>A 400 under <c>callerIntent</c> with this one sentence, and no row and no event of a start.</summary>
    private async Task AssertRefusedAsync(HttpResponseMessage response, Guid listing, string sentence)
    {
        using (response)
            await AssertInvalidAsync(response, Field, sentence);
        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
        Assert.Empty(await EventTestSupport.EventsOfListingAsync(_host, listing));
    }

    // ---- T61-13 --------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_13_ARefusal_StoresNothing()
    {
        var (_, buyer, listing) = await SetUpAsync("juggle");
        await AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "blue whale");
        await AssertRefusedAsync(await NegotiationStartHelper.StartAsync(buyer.Client, listing, "a Blue-Whale"), listing,
            "callerIntent cannot contain \"blue whale\".");
    }

    /// <summary>T23-80: an intent may hold contact details. One outside the table pairs with any other word (E3.1), so the start is stored.</summary>
    [Theory]
    [InlineData("me@example.com")]
    [InlineData("buy, call 202-555-0143")]
    [InlineData("www.example.org")]
    public async Task T23_80_AnIntentWithAContactDetail_IsStoredAndAnsweredAsWritten(string intent)
    {
        var (owner, buyer, listing) = await SetUpAsync("juggle");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, intent);
        Assert.Equal(intent, await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == negotiation).Select(n => n.PartyAIntent).SingleAsync()));
        foreach (var party in new[] { owner, buyer })
        {
            using var read = await party.Client.GetAsync($"/negotiations/{negotiation}");
            Assert.Contains($"\"{intent}\"", (await PlatformTestSupport.JsonOf(read, HttpStatusCode.OK)).GetRawText(), StringComparison.Ordinal);
        }
    }

    /// <summary>An intent with U+FFFE, which Unicode's normal forms do not take, is checked like any other and stored as sent.</summary>
    [Fact]
    public async Task T61_13_AnIntentWithANoncharacter_IsCheckedLikeAnyOther()
    {
        var (_, buyer, listing) = await SetUpAsync("juggle");
        await AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "blue whale");
        await AssertRefusedAsync(await NegotiationStartHelper.StartAsync(buyer.Client, listing, "blue wh\uFFFEale"), listing,
            "callerIntent cannot contain \"blue whale\".");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, "adopt\uFFFE");
        Assert.Equal("adopt\uFFFE", await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == negotiation).Select(n => n.PartyAIntent).SingleAsync()));
    }

    [Fact]
    public async Task T61_13_ARefusedWord_IsRefused_AndTheListAlsoReadsTheTablesWords()
    {
        var (_, buyer, listing) = await SetUpAsync();
        await AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "buy");
        await AssertRefusedAsync(await NegotiationStartHelper.StartAsync(buyer.Client, listing, "Buy"), listing, "callerIntent cannot contain \"buy\".");
    }

    [Theory]
    [InlineData("hold")]
    [InlineData("refuse")]
    public async Task T61_13_AnIntentNoStepIsSureOf_IsRefused_NeverHeld(string endRule)
    {
        var (_, buyer, listing) = await SetUpAsync("juggle");
        await SetChainAsync(_host, FieldKinds.Intent, endRule);
        await AssertRefusedAsync(await NegotiationStartHelper.StartAsync(buyer.Client, listing, "adopt"), listing,
            "callerIntent was not accepted. Write it another way.");
        Assert.Empty(await HoldsAsync(_host, listing));
        Assert.Equal(ListingStatus.Active, (await ListingAsync(_host, listing)).Status);
    }

    /// <summary>The body's faults, a retired field and a listing that is not there come first, as built.</summary>
    [Fact]
    public async Task T61_13_TheBuiltRefusals_ComeFirst()
    {
        var (_, buyer, listing) = await SetUpAsync();
        await AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "blue whale");
        using (var tooLong = await NegotiationStartHelper.StartAsync(buyer.Client, listing, "blue whale " + new string('x', 54)))
            await AssertInvalidAsync(tooLong, Field, NegotiationEndpoints.CallerIntentTooLong);
        using (var none = await NegotiationStartHelper.StartAsync(buyer.Client, Guid.NewGuid(), "blue whale"))
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal(0, await NegotiationCountAsync(_host, listing));
    }

    /// <summary>
    /// A retry key's second send is answered from its receipt, before the check: a rule changed in
    /// between does not turn a start that is stored into a refusal. The same body without the key is
    /// checked by the new rule.
    /// </summary>
    [Fact]
    public async Task T61_13_ARetryKeysReplay_IsAnsweredBeforeTheCheck()
    {
        var (_, buyer, listing) = await SetUpAsync("juggle");
        var key = Guid.NewGuid().ToString("N");
        Task<HttpResponseMessage> SendAsync(string? withKey)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { artifactId = listing, callerIntent = "adopt" }), System.Text.Encoding.UTF8, "application/json")
            };
            if (withKey is not null)
                request.Headers.Add("Idempotency-Key", withKey);
            return buyer.Client.SendAsync(request);
        }

        string first;
        using (var response = await SendAsync(key))
        {
            first = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode} {first}");
        }

        await AddTermAsync(_host, FieldKinds.Intent, FieldTermLists.Refuse, "adopt");
        using (var replay = await SendAsync(key))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal(first, await replay.Content.ReadAsStringAsync());
        }

        using (var fresh = await SendAsync(null))
            await AssertInvalidAsync(fresh, Field, "callerIntent cannot contain \"adopt\".");
        Assert.Equal(1, await NegotiationCountAsync(_host, listing));
    }

    // ---- T61-10 --------------------------------------------------------------------------------------

    /// <summary>The starting setup refuses no sensible word it does not know (PRD's rule of intents).</summary>
    [Theory]
    [InlineData("juggle", "adopt")]
    [InlineData("tauschen", "m\u00F6chte tauschen")]
    public async Task T61_10_AnUnknownButSensibleIntent_Passes_WithTheStartingSetup(string listingIntent, string callerIntent)
    {
        var (_, buyer, listing) = await SetUpAsync(listingIntent);
        await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, callerIntent);
    }

    /// <summary>
    /// The words of the intents table are accepted by the code: they pass on a listing and at a start
    /// when the end rule refuses whatever no list accepts.
    /// </summary>
    [Fact]
    public async Task T61_10_TheTablesWords_PassAStrictChain()
    {
        await SetChainAsync(_host, FieldKinds.Intent, FieldCheckEndRules.Refuse);
        var (owner, buyer, listing) = await SetUpAsync("Sell");
        await NegotiationStartHelper.StartIdAsync(buyer.Client, listing, "BUY");
        using var unknown = await PostJsonAsync(owner.Client, "/artifacts", Body(intent: "juggle"));
        await AssertInvalidAsync(unknown, "errors", "Intent was not accepted. Write it another way.");
    }
}

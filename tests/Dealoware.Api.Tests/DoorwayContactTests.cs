using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationContactEmailTests;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayContactHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_contact";
}

/// <summary>
/// T67 (E5.6; T67-43, the engine's half): the contact email of a deal for a connected assistant.
/// <c>get_negotiation</c> with <c>includeContact</c> answers <c>dealContactEmail</c>, the address the
/// other party gave in that negotiation, exactly when the person's own read would have it, and only on
/// a call the Platform signed, to an assistant bot that made a move there or asked to accept there. No
/// other answer, error or log line at the doorway ever holds it, and an answer without it says nothing
/// of why. Runs on SQLite, and in CI's PostgreSQL job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class DoorwayContactTests : IClassFixture<DoorwayContactHost>, IAsyncLifetime
{
    private const string Field = "dealContactEmail";

    private readonly DoorwayContactHost _host;

    public DoorwayContactTests(DoorwayContactHost host)
    {
        _host = host;
        ResetSearch(_host);
    }

    public Task InitializeAsync() => SetEveryAcceptWaitsAsync(_host, on: true);

    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>A doorway call as the Platform sends it: signed, with the assistant key as <c>Authorization</c>.</summary>
    private Task<HttpResponseMessage> SignedInvokeAsync(string assistantKey, string toolName, object? parameters)
        => SignedAsync(_host, HttpMethod.Post, "/assistant/invoke", new { toolName, toolParameters = parameters }, $"ApiKey {assistantKey}");

    private static object WithContact(Guid negotiation) => new { negotiationId = negotiation, includeContact = true };

    /// <summary>The address a signed read with <c>includeContact</c> answers, its last field; null when it has none.</summary>
    private async Task<string?> ContactAsync(string assistantKey, Guid negotiation)
    {
        using var response = await SignedInvokeAsync(assistantKey, "get_negotiation", WithContact(negotiation));
        var fields = FieldsOf(await JsonOf(response, HttpStatusCode.OK));
        if (fields.All(f => f.Name != Field))
            return null;
        Assert.Equal((Field, "DealContactEmail"), (fields[^1].Name, fields[^1].Class));
        return fields[^1].Value.GetString();
    }

    /// <summary>A deal in which both assistants moved: the buyer's offer, the owner's counter, the buyer's accept by hand.</summary>
    private async Task<Deal> AgreedAsync(bool contactsOfItsOwn = false)
    {
        var deal = await DealAsync(_host);
        var counter = await CounterOkAsync(deal.Owner, await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m), 450m);
        if (contactsOfItsOwn)
        {
            await SetOkAsync(_host, deal.Owner.Sub, deal.Negotiation, NewEmail());
            await SetOkAsync(_host, deal.Buyer.Sub, deal.Negotiation, NewEmail());
        }

        await OkAsync(ListingTestHarness.AcceptAsync(deal.Buyer.Client, counter));
        return deal;
    }

    private Task<Negotiation> RowAsync(Guid negotiation) => ReadAsync(_host, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == negotiation));

    [Fact]
    public async Task T67_43_AfterTheDeal_EachSidesAssistantGetsThatNegotiationsAddressOfTheOther_AndBeforeItNone()
    {
        var deal = await DealAsync(_host);
        var counter = await CounterOkAsync(deal.Owner, await PlaceOkAsync(deal.Buyer, deal.Negotiation, 400m), 450m);
        var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());
        await SetOkAsync(_host, deal.Owner.Sub, deal.Negotiation, ownerEmail);
        await SetOkAsync(_host, deal.Buyer.Sub, deal.Negotiation, buyerEmail);

        // Before: none, and the answer is the one without the question, byte for byte.
        foreach (var party in new[] { deal.Owner, deal.Buyer })
        {
            using var asked = await SignedInvokeAsync(party.AssistantKey, "get_negotiation", WithContact(deal.Negotiation));
            using var plain = await SignedInvokeAsync(party.AssistantKey, "get_negotiation", Target(deal.Negotiation));
            var text = await asked.Content.ReadAsStringAsync();
            Assert.Equal(await plain.Content.ReadAsStringAsync(), text);
            Assert.DoesNotContain("mail", text, StringComparison.OrdinalIgnoreCase);
        }

        await OkAsync(ListingTestHarness.AcceptAsync(deal.Buyer.Client, counter));

        // After: the address given there, which is not the sign-up one, and what the person reads.
        foreach (var (party, theirs, other) in new[] { (deal.Owner, buyerEmail, deal.Buyer), (deal.Buyer, ownerEmail, deal.Owner) })
        {
            Assert.NotEqual(other.ContactEmail, theirs);
            Assert.Equal(theirs, await ContactAsync(party.AssistantKey, deal.Negotiation));
            using var person = await party.Client.GetAsync($"/negotiations/{deal.Negotiation}");
            Assert.Equal(theirs, (await JsonOf(person, HttpStatusCode.OK)).GetProperty("counterpartyContactEmail").GetString());

            // Not asked for, or asked with false: none.
            foreach (var parameters in new object[] { Target(deal.Negotiation), new { negotiationId = deal.Negotiation, includeContact = false } })
            {
                using var response = await SignedInvokeAsync(party.AssistantKey, "get_negotiation", parameters);
                Assert.DoesNotContain("mail", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            }

            using var wrong = await SignedInvokeAsync(party.AssistantKey, "get_negotiation", new { negotiationId = deal.Negotiation, includeContact = "true" });
            await AssertFaultsAsync(wrong, ("toolParameters.includeContact", DoorwayParameterReader.IncludeContactMustBeFlag));
        }

        // Changed after the deal by the person: the new one, as the person's own read.
        var changed = NewEmail();
        await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == deal.Negotiation).ExecuteUpdateAsync(s => s.SetProperty(n => n.PartyBContactEmail, changed)));
        Assert.Equal(changed, await ContactAsync(deal.Buyer.AssistantKey, deal.Negotiation));
    }

    [Fact]
    public async Task T67_43_WithNoOtherAddress_ItIsTheSignUpOne_ThereAndNowhereElse()
    {
        var deal = await AgreedAsync();
        // The start gave the negotiation the sign-up address, "the address used last".
        var row = await RowAsync(deal.Negotiation);
        Assert.Equal((deal.Buyer.ContactEmail, deal.Owner.ContactEmail), (row.PartyAContactEmail, row.PartyBContactEmail));
        Assert.Equal(deal.Owner.ContactEmail, await ContactAsync(deal.Buyer.AssistantKey, deal.Negotiation));
        Assert.Equal(deal.Buyer.ContactEmail, await ContactAsync(deal.Owner.AssistantKey, deal.Negotiation));

        // A second negotiation of the same two, with no deal: none there.
        var second = await StartIdAsync(deal.Buyer.Client, await CreateIdAsync(deal.Owner.Client));
        await CopyAsync(deal.Buyer, second, NeutralOriginal);
        await PlaceOkAsync(deal.Buyer, second, 100m);
        Assert.Null(await ContactAsync(deal.Buyer.AssistantKey, second));
    }

    [Fact]
    public async Task T67_43_OnlyAnAssistantThatMovedThereOrAskedToAccept_GetsIt_AStartAloneIsNoPart()
    {
        // The buyer's assistant started, and a second one of the same person asked to accept.
        var owner = await PartyAsync(_host, "owner");
        var buyer = await PartyAsync(_host, "buyer");
        var id = await DoorwayStartSupport.StartOkAsync(buyer.Assistant, await CreateIdAsync(owner.Client));
        var asked = await CreateBotAsync(_host, buyer.Sub, "assistant", name: "It asked");
        var idle = await CreateBotAsync(_host, buyer.Sub, "assistant", name: "It read");
        var offer = await OfferByHandAsync(owner, id, 500m);
        using (var asking = KeyClient(_host, asked.ApiKey))
            await OkAsync(ApproveAsync(buyer.Client, await WaitsOkAsync(asking, offer)));

        Assert.Equal(owner.ContactEmail, await ContactAsync(asked.ApiKey, id));
        Assert.Null(await ContactAsync(idle.ApiKey, id));
        Assert.Null(await ContactAsync(buyer.AssistantKey, id));
        Assert.Null(await ContactAsync(owner.AssistantKey, id));

        // A person who is no party gets a 404, asked for or not.
        var stranger = await PartyAsync(_host, "stranger");
        using var hidden = await SignedInvokeAsync(stranger.AssistantKey, "get_negotiation", WithContact(id));
        await DoorwayTestSupport.AssertNotFoundAsync(hidden);
    }

    [Theory]
    [InlineData("suspended")]
    [InlineData("deleted")]
    [InlineData("unchecked")]
    public async Task T67_43_WhereThePersonsOwnReadHasNoCheckedAddress_TheAssistantHasNone_AndNoWordWhy(string how)
    {
        var deal = await AgreedAsync();
        Assert.NotNull(await ContactAsync(deal.Buyer.AssistantKey, deal.Negotiation));
        switch (how)
        {
            case "suspended":
                await SuspensionTestSupport.SuspendAsync(_host, deal.Owner.Sub);
                break;
            case "deleted":
                await DeliveryTestSupport.DeleteParticipantAsync(_host, deal.Owner.Sub);
                break;
            default:
                await ReadAsync(_host, db => db.Negotiations.Where(n => n.Id == deal.Negotiation).ExecuteUpdateAsync(s => s
                    .SetProperty(n => n.PartyBContactEmail, (string?)null).SetProperty(n => n.PartyBContactEmailVerifiedAt, (DateTimeOffset?)null)));
                await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == deal.Owner.Sub)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.ContactEmailVerifiedAt, (DateTimeOffset?)null)));
                break;
        }

        using var asked = await SignedInvokeAsync(deal.Buyer.AssistantKey, "get_negotiation", WithContact(deal.Negotiation));
        using var plain = await SignedInvokeAsync(deal.Buyer.AssistantKey, "get_negotiation", Target(deal.Negotiation));
        var text = await asked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        Assert.Equal(await plain.Content.ReadAsStringAsync(), text);
        Assert.DoesNotContain(deal.Owner.ContactEmail, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T67_43_AnUnsignedCall_NeverGetsIt_WithTheKeyOrATokenOfIt_NorOneWhoseSignatureIsWrong()
    {
        var deal = await AgreedAsync();
        using var byToken = SpeedTestSupport.Bearer(_host, await SpeedTestSupport.TokenAsync(_host, deal.Buyer.AssistantKey));
        foreach (var client in new[] { deal.Buyer.Assistant, byToken })
        {
            var text = (await ReadOkAsync(client, "get_negotiation", WithContact(deal.Negotiation))).GetRawText();
            Assert.DoesNotContain("mail", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(deal.Owner.ContactEmail, text, StringComparison.OrdinalIgnoreCase);
        }

        // A header that does not check is refused before the doorway, with no address.
        var good = Sign(_host, HttpMethod.Post, "/assistant/invoke",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { toolName = "get_negotiation", toolParameters = WithContact(deal.Negotiation) })), $"ApiKey {deal.Buyer.AssistantKey}");
        using var forged = await SendAsync(_host, good with { Header = good.Header[..^4] + "AAAA" });
        Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        Assert.DoesNotContain("@", await forged.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T67_43_NoListMoveErrorOrLogLine_EverHoldsIt_AndTheLogSaysThatItWasGiven()
    {
        var deal = await AgreedAsync(contactsOfItsOwn: true);
        var row = await RowAsync(deal.Negotiation);
        string[] addresses = [row.PartyAContactEmail!, row.PartyBContactEmail!, deal.Owner.ContactEmail, deal.Buyer.ContactEmail];
        var offer = await ReadAsync(_host, db => db.Offers.Where(o => o.NegotiationId == deal.Negotiation).OrderByDescending(o => o.CreatedAt).Select(o => o.Id).FirstAsync());
        var given = $"{LogCategory}Information|Doorway: the contact of a deal given to assistant bot {deal.Buyer.BotId}, negotiation {deal.Negotiation}||";
        int Given() => _host.LogCollector.Lines.Count(l => l == given);
        Assert.Equal(0, Given());

        // Every tool, signed, by each side's assistant that took part, after the deal: reads, moves refused now, faults.
        foreach (var party in new[] { deal.Owner, deal.Buyer })
        {
            foreach (var tool in AllTools)
            {
                object? parameters = tool switch
                {
                    "get_profile" or "list_negotiations" or "read_knowledge" => null,
                    "list_artifacts" => new { q = "listed" },
                    "get_listing" => new { artifactId = deal.Listing },
                    "start_negotiation" => DoorwayStartSupport.Start(deal.Listing),
                    "create_offer" => Place(deal.Negotiation, 10m),
                    "counter_offer" => Counter(offer, 10m),
                    "accept_offer" or "decline_offer" or "withdraw_offer" => Offer(offer),
                    "suggest_knowledge" => new { target = "participant", audience = "private", text = "Pays on collection.", negotiationId = deal.Negotiation },
                    _ => Target(deal.Negotiation)
                };
                using var response = await SignedInvokeAsync(party.AssistantKey, tool, parameters);
                AssertHoldsNone(tool, await response.Content.ReadAsStringAsync());

                // The question itself is a member of get_negotiation alone.
                var asked = JsonSerializer.SerializeToNode(parameters ?? new { })!.AsObject();
                asked["includeContact"] = true;
                if (tool == "get_negotiation")
                    continue;
                using var refused = await SignedInvokeAsync(party.AssistantKey, tool, asked);
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                AssertHoldsNone(tool, await refused.Content.ReadAsStringAsync());
            }
        }

        Assert.Equal(0, Given());
        Assert.Equal(row.PartyBContactEmail, await ContactAsync(deal.Buyer.AssistantKey, deal.Negotiation));
        Assert.Equal(1, Given());
        Assert.DoesNotContain(_host.LogCollector.Lines, l => addresses.Any(a => l.Contains(a, StringComparison.OrdinalIgnoreCase)));

        void AssertHoldsNone(string tool, string text)
        {
            Assert.DoesNotContain(Field, text, StringComparison.OrdinalIgnoreCase);
            foreach (var address in addresses)
                Assert.False(text.Contains(address, StringComparison.OrdinalIgnoreCase), $"{tool} answered a contact email.");
        }
    }
}

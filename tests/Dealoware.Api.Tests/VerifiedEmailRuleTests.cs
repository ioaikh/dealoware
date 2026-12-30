using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Events;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-17 to T20-19, T20-21, T20-27 (E3.1, E4.1, questions 1 and 2 (a), task document 2.7, 3.5,
/// 4.5): the verified-email rule. Off with no Platform identity: everything as today, every
/// released email marked not verified. On: a start needs the caller's mark, and an owner with no
/// mark is answered as a listing that takes no negotiations; an accept needs both marks; the
/// releases and the signed deal carry only verified emails, with their verified members.
/// </summary>
public class VerifiedEmailRuleTests
{
    // ---- T20-17: the rule off ----

    [Fact]
    public async Task T20_17_TheRuleOff_StartsAcceptsAndReleasesAsToday_EveryEmailNotVerified()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var ownerEmail = NewEmail();
        var buyerEmail = NewEmail();
        await SetContactAsync(owner.Client, ownerEmail);
        await SetContactAsync(buyer.Client, buyerEmail);
        var listing = await CreateIdAsync(owner.Client);
        var side = await SideAsync(owner, buyer, listing);

        using var accept = await AcceptAsync(buyer.Client, side.Offer);
        var answer = await JsonOf(accept, HttpStatusCode.OK);

        Assert.Equal(ownerEmail, answer.GetProperty("counterpartyContactEmail").GetString());
        Assert.False(answer.GetProperty("counterpartyContactEmailVerified").GetBoolean());
        foreach (var path in new[] { $"/negotiations/{side.Negotiation}", $"/offers/{side.Offer}" })
        {
            using var read = await buyer.Client.GetAsync(path);
            var body = await JsonOf(read, HttpStatusCode.OK);
            Assert.Equal(ownerEmail, body.GetProperty("counterpartyContactEmail").GetString());
            Assert.False(body.GetProperty("counterpartyContactEmailVerified").GetBoolean());
        }

        var deal = await DealBodyAsync(host, side.Negotiation);
        Assert.Equal(1, deal.GetProperty("formatVersion").GetInt32());
        Assert.Equal(buyerEmail, deal.GetProperty("partyA").GetProperty("contactEmail").GetString());
        Assert.False(deal.GetProperty("partyA").GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(ownerEmail, deal.GetProperty("partyB").GetProperty("contactEmail").GetString());
        Assert.False(deal.GetProperty("partyB").GetProperty("contactEmailVerified").GetBoolean());
    }

    // ---- T20-18: the start under the rule ----

    [Fact]
    public async Task T20_18_TheCallerWithoutAMark_Is403AtTheStart_AndNothingIsStored()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await UnmarkedPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);

        using var response = await StartAsync(buyer.Client, listing);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{NegotiationEndpoints.VerifiedEmailNeededToStart}\"}}", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await NegotiationCountAsync(host, listing));
        Assert.Equal(0, await StartsCountedAsync(host, buyer.Sub));
    }

    [Fact]
    public async Task T20_18_AnOwnerWithoutAMark_GetsT12s409_ByteForByteAsRow8()
    {
        await using var host = new PlatformTestHost();
        var unmarkedOwner = await UnmarkedPartyAsync(host);
        var markedOwner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(unmarkedOwner.Client);
        var paused = await CreateIdAsync(markedOwner.Client);
        await SetStatusAsync(host, paused, ListingStatus.Paused);

        using var ownerUnmarked = await StartAsync(buyer.Client, listing);
        using var row8 = await StartAsync(buyer.Client, paused);

        Assert.Equal(HttpStatusCode.Conflict, ownerUnmarked.StatusCode);
        Assert.Equal(row8.StatusCode, ownerUnmarked.StatusCode);
        var text = await ownerUnmarked.Content.ReadAsStringAsync();
        Assert.Equal(await row8.Content.ReadAsStringAsync(), text);
        Assert.Equal(row8.Content.Headers.ContentType?.ToString(), ownerUnmarked.Content.Headers.ContentType?.ToString());
        Assert.Equal($"{{\"error\":\"{NegotiationEndpoints.ListingNotTakingNegotiations}\"}}", text);
        Assert.Equal(0, await NegotiationCountAsync(host, listing));
        Assert.Equal(0, await StartsCountedAsync(host, buyer.Sub));
    }

    [Fact]
    public async Task T20_18_WithBothMarks_TheStartPasses()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);

        await StartIdAsync(buyer.Client, listing);

        Assert.Equal(1, await NegotiationCountAsync(host, listing));
    }

    // ---- T20-19: the accept under the rule (question 2 (a)) ----

    [Fact]
    public async Task T20_19_AnAccept_ByACallerWithoutAMark_Is403_BeforeAnyReceipt()
    {
        await using var host = new PlatformTestHost();
        var (owner, buyer, side) = await AgreedBeforeTheRuleAsync(host);
        await ClearMarkAsync(host, buyer.Sub);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/offers/{side.Offer}/accept");
        request.Headers.Add("Idempotency-Key", "accept-" + TestIds.Letters(10));
        using var response = await buyer.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{OfferEndpoints.VerifiedEmailNeededToAccept}\"}}", await response.Content.ReadAsStringAsync());
        await NothingAcceptedAsync(host, buyer.Sub, side);
    }

    [Fact]
    public async Task T20_19_AnAccept_OfAnOfferWhoseMakerHasNoMark_Is409_BeforeAnyReceipt()
    {
        await using var host = new PlatformTestHost();
        var (owner, buyer, side) = await AgreedBeforeTheRuleAsync(host);
        await ClearMarkAsync(host, owner.Sub);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/offers/{side.Offer}/accept");
        request.Headers.Add("Idempotency-Key", "accept-" + TestIds.Letters(10));
        using var response = await buyer.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"{{\"error\":\"{OfferEndpoints.CannotBeAcceptedNow}\"}}", await response.Content.ReadAsStringAsync());
        await NothingAcceptedAsync(host, buyer.Sub, side);
    }

    [Fact]
    public async Task T20_19_WithBothMarks_TheAccept_TheReReads_AndTheDeal_CarryBothEmails_Verified()
    {
        await using var host = new PlatformTestHost();
        var ownerEmail = NewEmail();
        var buyerEmail = NewEmail();
        var owner = await PlatformPartyAsync(host, ownerEmail);
        var buyer = await PlatformPartyAsync(host, buyerEmail);
        var listing = await CreateIdAsync(owner.Client);
        var side = await SideAsync(owner, buyer, listing);

        // T20-27: before the accept, no verified member and no email in the answers. T28: but the
        // caller's own, once, as myContactEmail of the negotiation it reads.
        foreach (var (client, path) in new[] { (buyer.Client, $"/negotiations/{side.Negotiation}"), (owner.Client, $"/offers/{side.Offer}") })
        {
            using var before = await client.GetAsync(path);
            var text = await before.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
            if (path.StartsWith("/negotiations/", StringComparison.Ordinal))
            {
                var own = $",\"myContactEmail\":\"{buyerEmail}\"";
                Assert.Contains(own, text);
                text = text.Remove(text.IndexOf(own, StringComparison.Ordinal), own.Length);
            }

            Assert.DoesNotContain("myContactEmail", text);
            Assert.DoesNotContain("counterpartyContactEmailVerified", text);
            Assert.DoesNotContain(ownerEmail, text);
            Assert.DoesNotContain(buyerEmail, text);
        }

        using var accept = await AcceptAsync(buyer.Client, side.Offer);
        var answer = await JsonOf(accept, HttpStatusCode.OK);
        Assert.True(answer.GetProperty("includesContactEmail").GetBoolean());
        Assert.Equal(ownerEmail, answer.GetProperty("counterpartyContactEmail").GetString());
        Assert.True(answer.GetProperty("counterpartyContactEmailVerified").GetBoolean());

        foreach (var (client, path, email) in new[]
                 {
                     (buyer.Client, $"/negotiations/{side.Negotiation}", ownerEmail),
                     (owner.Client, $"/negotiations/{side.Negotiation}", buyerEmail),
                     (buyer.Client, $"/offers/{side.Offer}", ownerEmail),
                     (owner.Client, $"/offers/{side.Offer}", buyerEmail),
                 })
        {
            using var read = await client.GetAsync(path);
            var body = await JsonOf(read, HttpStatusCode.OK);
            Assert.Equal(email, body.GetProperty("counterpartyContactEmail").GetString());
            Assert.True(body.GetProperty("counterpartyContactEmailVerified").GetBoolean());
        }

        var deal = await DealBodyAsync(host, side.Negotiation);
        Assert.Equal(1, deal.GetProperty("formatVersion").GetInt32());
        Assert.Equal(buyerEmail, deal.GetProperty("partyA").GetProperty("contactEmail").GetString());
        Assert.True(deal.GetProperty("partyA").GetProperty("contactEmailVerified").GetBoolean());
        Assert.Equal(ownerEmail, deal.GetProperty("partyB").GetProperty("contactEmail").GetString());
        Assert.True(deal.GetProperty("partyB").GetProperty("contactEmailVerified").GetBoolean());
    }

    [Fact]
    public async Task T20_19_UnderTheRule_AnEmailWithNoMark_IsNotReleased()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var side = await SideAsync(owner, buyer, listing);
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));
        // Only a negotiation agreed before the rule can reach this: the owner has no mark.
        await ClearMarkAsync(host, owner.Sub);

        using var read = await buyer.Client.GetAsync($"/negotiations/{side.Negotiation}");
        var body = await JsonOf(read, HttpStatusCode.OK);

        // A null email is left out of the answer, as T14 writes it.
        Assert.True(!body.TryGetProperty("counterpartyContactEmail", out var email) || email.ValueKind == JsonValueKind.Null, body.ToString());
        Assert.False(body.GetProperty("counterpartyContactEmailVerified").GetBoolean());
    }

    // ---- T20-21: S7, nothing of the mark, a bot or a pass before an accept ----

    [Fact]
    public async Task T20_21_NoAnswerBeforeAnAccept_NoEventAndNoLogLine_HoldsTheMarkABotOrAPass()
    {
        await using var host = new PlatformTestHost();
        var (ownerSub, _) = await CreateParticipantAsync(host);
        var ownerBot = await CreateBotAsync(host, ownerSub);
        var (buyerSub, _) = await CreateParticipantAsync(host);
        var buyerBot = await CreateBotAsync(host, buyerSub);
        var buyerPass = await IssuePassAsync(host, buyerSub, NewSession());
        using var owner = KeyClient(host, ownerBot.ApiKey);
        var listing = await CreateIdAsync(owner);

        // The buyer starts with a pass, the owner offers with a bot key.
        using var start = await SignedAsync(host, HttpMethod.Post, "/negotiations",
            new { artifactId = listing, callerIntent = "buy" }, authorization: $"Bearer {buyerPass}");
        var negotiation = (await JsonOf(start, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var offer = await CreatedIdAsync(PlaceAsync(owner, negotiation, 500m));

        var texts = new List<string> { await start.Content.ReadAsStringAsync() };
        using (var fromBuyer = await WithPassAsync(host, buyerPass, HttpMethod.Get, $"/negotiations/{negotiation}"))
            texts.Add(await fromBuyer.Content.ReadAsStringAsync());
        using (var fromOwner = await owner.GetAsync($"/offers/{offer}"))
            texts.Add(await fromOwner.Content.ReadAsStringAsync());
        using (var list = await owner.GetAsync("/negotiations"))
            texts.Add(await list.Content.ReadAsStringAsync());

        var events = await host.ReadAsync(db => db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == negotiation).ToListAsync());
        // T30: the offer was the owner's, through its full bot: its row names that bot, once, and so
        // does the owner's own copy of its message. The buyer's copies, and the rest of both, are read whole.
        var placed = Assert.Single(events, e => e.FullBotId is not null);
        Assert.Equal((EngineEvent.OfferPlaced, ownerSub, (Guid?)ownerBot.BotId), (placed.Type, placed.ActorSub, placed.FullBotId));
        texts.Add(WithoutOnce(JsonSerializer.Serialize(events), $"\"FullBotId\":\"{ownerBot.BotId:D}\""));
        foreach (var engineEvent in events)
        {
            texts.Add(EventMessages.Build(Guid.NewGuid(), engineEvent, buyerSub, ownerSub, null));
            var owners = EventMessages.Build(Guid.NewGuid(), engineEvent, ownerSub, buyerSub, null);
            texts.Add(engineEvent == placed ? WithoutOnce(owners, $"\"fullBotId\":\"{ownerBot.BotId:D}\"") : owners);
        }

        // EF Core's own lines carry its SQL text (column names such as ContactEmailVerifiedAt),
        // never a value: sensitive data logging is off. Every other line is read whole.
        texts.Add(string.Join('\n', host.LogCollector.Lines.Where(l => !l.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))));
        var jti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(buyerPass).Id;

        foreach (var text in texts)
        {
            Assert.DoesNotContain("contactEmailVerified", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(ownerBot.BotId.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(buyerBot.BotId.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(jti, text, StringComparison.Ordinal);
            Assert.DoesNotContain(buyerPass, text, StringComparison.Ordinal);
        }
    }

    // ---- helpers ----

    /// <summary>The text without the one place where the part may stand; it must be there.</summary>
    private static string WithoutOnce(string text, string part)
    {
        Assert.Contains(part, text, StringComparison.Ordinal);
        return text.Remove(text.IndexOf(part, StringComparison.Ordinal), part.Length);
    }

    private static async Task SetContactAsync(HttpClient client, string email)
    {
        using var response = await client.PatchAsJsonAsync("/profile", new { contactEmail = email });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Both parties marked, a negotiation started and an offer from the owner open to the buyer.</summary>
    private static async Task<(ListingParty Owner, ListingParty Buyer, Side Side)> AgreedBeforeTheRuleAsync(PlatformTestHost host)
    {
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        return (owner, buyer, await SideAsync(owner, buyer, listing));
    }

    /// <summary>T18's start limit counts the caller's stored starts (removed ones too): a refusal adds none.</summary>
    private static Task<int> StartsCountedAsync(SpeedWebApplicationFactory host, string callerSub)
        => host.ReadAsync(db => db.Negotiations.IgnoreQueryFilters().CountAsync(n => n.PartyAParticipantId == callerSub));

    private static Task ClearMarkAsync(SpeedWebApplicationFactory host, string sub)
        => host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ContactEmailVerifiedAt, (DateTimeOffset?)null)));

    private static async Task NothingAcceptedAsync(PlatformTestHost host, string callerSub, Side side)
    {
        Assert.Equal(OfferStatus.Open, (await OfferAsync(host, side.Offer)).Status);
        Assert.Equal(0, await AcceptGrantCountAsync(host, side.Offer));
        Assert.Equal(0, await host.ReadAsync(db => db.RequestReceipts.CountAsync(r => r.CallerSub == callerSub)));
        Assert.Equal(0, await host.ReadAsync(db => db.DealRecords.CountAsync(d => d.NegotiationId == side.Negotiation)));
    }

    internal static async Task<JsonElement> DealBodyAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, Guid negotiation)
    {
        var record = await ReadAsync(host, db => db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation));
        return JsonDocument.Parse(record.Body).RootElement.Clone();
    }
}

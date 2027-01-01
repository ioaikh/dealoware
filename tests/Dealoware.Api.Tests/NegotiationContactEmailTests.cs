using System.Net;
using System.Reflection;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Moves;
using Dealoware.Api.Platform;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// CE-02 to CE-10, CE-12 and CE-13, and the engine's half of CE-26 (E4.1, E4.3, E4.4, E6.1): the
/// contact email of each negotiation. A start fills both sides with what is stored at that moment;
/// the Platform's route changes one side while the negotiation is open or paused, and the address the
/// next negotiations start with; the accept fixes both, and everything that gives a contact email
/// after a deal gives those. The other side sees no change before the deal, no log line holds an
/// address, and an engine with no Platform identity does as it did. The races are
/// <see cref="NegotiationContactEmailPostgresTests"/>'. Runs on both databases (the PostgreSQL CI job
/// runs it by name).
/// </summary>
public class NegotiationContactEmailTests
{
    // ---- CE-02, CE-03: the start ----

    [Fact]
    public async Task CE_02_AStart_FillsBothSides_FromWhatIsStoredNow_AndTheAnswerAndItsReceiptHoldNeither()
    {
        await using var host = new StaleStartHost();
        var owner = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var (buyerSub, _) = await CreateParticipantAsync(host);
        var bot = await CreateBotAsync(host, buyerSub);
        using var byBot = KeyClient(host, bot.ApiKey);
        var pass = await IssuePassAsync(host, buyerSub, NewSession());
        using var byPass = host.CreateDefaultClient(new PassSigner(host, pass));

        foreach (var buyer in new[] { byBot, byPass })
        {
            // Both addresses change when the request's own copies of the two people are loaded already.
            var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());
            host.WhenBothAreLoaded = [owner.Sub, buyerSub];
            host.Then = async () =>
            {
                await SetOwnAsync(host, owner.Sub, ownerEmail);
                await SetOwnAsync(host, buyerSub, buyerEmail);
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "/negotiations")
            {
                Content = new ByteArrayContent(Json(new { artifactId = listing, callerIntent = "buy" })) { Headers = { ContentType = new("application/json") } }
            };
            request.Headers.Add("Idempotency-Key", "start-" + TestIds.Letters(10));
            using var response = await buyer.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Created, text);
            Assert.Null(host.Then);

            var id = JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
            var row = await NegotiationAsync(host, id);
            var marks = await host.ReadAsync(db => db.Participants.AsNoTracking()
                .Where(p => p.Sub == owner.Sub || p.Sub == buyerSub).ToDictionaryAsync(p => p.Sub, p => p.ContactEmailVerifiedAt));
            Assert.Equal((buyerEmail, marks[buyerSub]), (row.PartyAContactEmail, row.PartyAContactEmailVerifiedAt));
            Assert.Equal((ownerEmail, marks[owner.Sub]), (row.PartyBContactEmail, row.PartyBContactEmailVerifiedAt));

            var receipt = await host.ReadAsync(db => db.RequestReceipts.AsNoTracking().SingleAsync(r => r.NegotiationId == id));
            foreach (var held in new[] { text, receipt.Body })
            {
                Assert.DoesNotContain(ownerEmail, held, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(buyerEmail, held, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("myContactEmail", held, StringComparison.OrdinalIgnoreCase);
            }

            await OkAsync(CloseAsync(buyer, id));
        }
    }

    [Fact]
    public async Task CE_03_WithNoPlatformIdentity_NoSideIsFilled_NoOwnAddressIsShown_AndTheRouteIsNotThere()
    {
        await using var host = PlatformTestHost.WithoutIdentity();
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        // Even an address with a mark: the rule is off.
        var (ownerEmail, later) = (NewEmail(), NewEmail());
        await MarkVerifiedAsync(host, owner.Sub, ownerEmail);
        await MarkVerifiedAsync(host, buyer.Sub);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));

        async Task AssertNothingAsync()
        {
            Assert.Equal(new NegotiationContacts(buyer.Sub, owner.Sub, null, null), (await NegotiationAsync(host, side.Negotiation)).Contacts());
            foreach (var party in new[] { owner, buyer })
                Assert.DoesNotContain("myContactEmail", await TextAsync(party.Client, $"/negotiations/{side.Negotiation}"), StringComparison.OrdinalIgnoreCase);
        }

        await AssertNothingAsync();
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));
        await AssertNothingAsync();

        // As today: the owner's email is the participant's own, also one set after the deal.
        Assert.Equal(ownerEmail, await TheirsAsync(buyer.Client, $"/negotiations/{side.Negotiation}"));
        await MarkVerifiedAsync(host, owner.Sub, later);
        Assert.Equal(later, await TheirsAsync(buyer.Client, $"/negotiations/{side.Negotiation}"));

        using var client = host.ClientFrom();
        using var response = await client.PutAsync(RouteOf(owner.Sub, side.Negotiation), new ByteArrayContent(Json(new { contactEmail = later })));
        Assert.Equal((HttpStatusCode.NotFound, string.Empty), (response.StatusCode, await response.Content.ReadAsStringAsync()));
    }

    // ---- CE-04 to CE-07: the route ----

    [Fact]
    public async Task CE_04_TheRoute_SetsTheSide_AndTheAddressUsedLast_WhichTheNextNegotiationsStartWith()
    {
        await using var host = new PlatformTestHost();
        var (ownerFirst, buyerFirst) = (NewEmail(), NewEmail());
        var owner = await PlatformPartyAsync(host, ownerFirst);
        var buyer = await PlatformPartyAsync(host, buyerFirst);
        var other = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var changed = await StartIdAsync(buyer.Client, listing);
        var kept = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var before = await NegotiationAsync(host, changed);
        var person = await SuspensionTestSupport.RowAsync(host, owner.Sub);

        var chosen = NewEmail();
        var answer = await SetOkAsync(host, owner.Sub, changed, chosen);

        Assert.Equal(
            ["participant", "negotiationId", "contactEmail", "contactEmailVerified", "contactEmailVerifiedAt", "repeat"],
            answer.EnumerateObject().Select(p => p.Name));
        Assert.Equal((owner.Sub, changed, chosen, true, false), (
            answer.GetProperty("participant").GetString(), answer.GetProperty("negotiationId").GetGuid(), answer.GetProperty("contactEmail").GetString(),
            answer.GetProperty("contactEmailVerified").GetBoolean(), answer.GetProperty("repeat").GetBoolean()));
        var at = answer.GetProperty("contactEmailVerifiedAt").GetDateTimeOffset();

        // The side, its mark and the time of change; nothing else on the row, the version included.
        var after = await NegotiationAsync(host, changed);
        Assert.Equal((chosen, at, at), (after.PartyBContactEmail, after.PartyBContactEmailVerifiedAt, after.UpdatedAt));
        Assert.Equal((before.PartyAContactEmail, before.PartyAContactEmailVerifiedAt, before.Version, before.Status), (after.PartyAContactEmail, after.PartyAContactEmailVerifiedAt, after.Version, after.Status));

        // The address used last, on the participant; the negotiation beside it keeps its own.
        var used = await SuspensionTestSupport.RowAsync(host, owner.Sub);
        Assert.Equal((chosen, at, at, person.Version + 1), (used.ContactEmail, used.ContactEmailVerifiedAt, used.UpdatedAt, used.Version));
        Assert.Equal((buyerFirst, ownerFirst), EmailsOf(await NegotiationAsync(host, kept)));

        // A start on the person's listing, and a start of the person's own.
        var onTheirs = await StartIdAsync(other.Client, listing);
        var theirOwn = await StartIdAsync(owner.Client, await CreateIdAsync(other.Client));
        Assert.Equal(chosen, (await NegotiationAsync(host, onTheirs)).PartyBContactEmail);
        Assert.Equal(chosen, (await NegotiationAsync(host, theirOwn)).PartyAContactEmail);

        // Party A's side by the same route; the older route changes the participant alone.
        var second = NewEmail();
        await SetOkAsync(host, buyer.Sub, changed, second);
        await SetOwnAsync(host, buyer.Sub, NewEmail());
        Assert.Equal((second, chosen), EmailsOf(await NegotiationAsync(host, changed)));
    }

    [Fact]
    public async Task CE_05_EachRefusal_HasItsStatus_The404sAreOne_AndEachUseLeavesOneRecordWithoutTheAddress()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var stranger = await PlatformPartyAsync(host);
        var unmade = await UnmarkedPartyAsync(host);
        var deleted = await PlatformPartyAsync(host);
        var suspended = await PlatformPartyAsync(host);
        var negotiation = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var removed = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var ofDeleted = await StartIdAsync(deleted.Client, await CreateIdAsync(owner.Client));
        var ofSuspended = await StartIdAsync(suspended.Client, await CreateIdAsync(owner.Client));
        await SoftDeleteNegotiationAsync(host, removed);
        await DeliveryTestSupport.DeleteParticipantAsync(host, deleted.Sub);
        await SuspensionTestSupport.SuspendAsync(host, suspended.Sub);
        var rows = await RowsAsync(host, owner.Sub, buyer.Sub, stranger.Sub, unmade.Sub, deleted.Sub, suspended.Sub);
        var email = NewEmail();
        var uses = (await UseRowsAsync(host)).Select(u => u.Id).ToHashSet();

        async Task<PlatformUse?> NewUseAsync()
        {
            var row = (await UseRowsAsync(host)).SingleOrDefault(u => uses.Add(u.Id));
            if (row is not null)
            {
                Assert.Equal((PlatformUse.NegotiationContactSet, PlatformTestHost.KeyId), (row.Power, row.PlatformKeyId));
                Assert.DoesNotContain(email, JsonSerializer.Serialize(row), StringComparison.OrdinalIgnoreCase);
            }

            return row;
        }

        // 404: one answer for all.
        var unknown = Guid.NewGuid();
        foreach (var (sub, id, named) in new[]
                 {
                     ("participant:" + Guid.NewGuid(), negotiation.ToString(), (Guid?)negotiation),
                     (unmade.Sub, negotiation.ToString(), negotiation),
                     (deleted.Sub, ofDeleted.ToString(), ofDeleted),
                     (owner.Sub, "not-an-id", null),
                     (owner.Sub, unknown.ToString(), unknown),
                     (owner.Sub, removed.ToString(), removed),
                     (stranger.Sub, negotiation.ToString(), negotiation),
                 })
        {
            using var response = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/negotiations/{id}/contact", new { contactEmail = email });
            Assert.Equal((HttpStatusCode.NotFound, string.Empty, (string?)null), (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.ToString()));
            var use = await NewUseAsync();
            Assert.Equal((PlatformUse.NotFound, named), (use!.Outcome, use.NegotiationId));
        }

        // 409: suspended.
        using (var refused = await SetAsync(host, suspended.Sub, ofSuspended, email))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal($$"""{"error":"{{PlatformEndpoints.ParticipantNotActive}}"}""", await refused.Content.ReadAsStringAsync());
            var use = await NewUseAsync();
            Assert.Equal((PlatformUse.Refused, ofSuspended), (use!.Outcome, use.NegotiationId));
            Assert.NotNull(use.ParticipantId);
        }

        // 400, as PUT .../contact answers it, and no record.
        foreach (var body in new[] { "[]", "", "{}", """{"contactEmail":null}""", """{"contactEmail":"no at sign"}""", $$"""{"contactEmail":"{{new string('a', 250)}}@example.com"}""" })
        {
            using var here = await SignedAsync(host, HttpMethod.Put, RouteOf(owner.Sub, negotiation), System.Text.Encoding.UTF8.GetBytes(body));
            using var there = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{owner.Sub}/contact", System.Text.Encoding.UTF8.GetBytes(body));
            Assert.Equal(HttpStatusCode.BadRequest, here.StatusCode);
            Assert.Equal(WithoutTrace(await there.Content.ReadAsStringAsync()), WithoutTrace(await here.Content.ReadAsStringAsync()));
            Assert.Null(await NewUseAsync());
        }

        // 401: no signature, a wrong one, an Authorization beside it, a nonce used before.
        var pass = await IssuePassAsync(host, owner.Sub, NewSession());
        var call = Sign(host, HttpMethod.Put, RouteOf(owner.Sub, negotiation), new { contactEmail = email });
        uses.UnionWith((await UseRowsAsync(host)).Select(u => u.Id));
        using (var client = host.ClientFrom())
        using (var unsigned = await client.PutAsync(RouteOf(owner.Sub, negotiation), new ByteArrayContent(Json(new { contactEmail = email }))))
            Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        using (var changed = await SendAsync(host, call with { Body = Json(new { contactEmail = NewEmail() }) }))
            Assert.Equal(HttpStatusCode.Unauthorized, changed.StatusCode);
        using (var withPass = await WithPassAsync(host, pass, HttpMethod.Put, RouteOf(owner.Sub, negotiation), new { contactEmail = email }))
            Assert.Equal(HttpStatusCode.Unauthorized, withPass.StatusCode);
        Assert.Null(await NewUseAsync());
        Assert.Equal(rows, await RowsAsync(host, owner.Sub, buyer.Sub, stranger.Sub, unmade.Sub, deleted.Sub, suspended.Sub));

        using (var first = await SendAsync(host, call))
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var done = await NewUseAsync();
        Assert.Equal((PlatformUse.Done, negotiation), (done!.Outcome, done.NegotiationId));
        using (var again = await SendAsync(host, call))
            Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Null(await NewUseAsync());

        // The operator reads which negotiation, and no address.
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        using var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, $"/admin/api/platform-uses?participant={Uri.EscapeDataString(owner.Sub)}", session);
        var text = await read.Content.ReadAsStringAsync();
        var item = JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().First(i => i.GetProperty("outcome").GetString() == PlatformUse.Done && i.GetProperty("power").GetString() == PlatformUse.NegotiationContactSet);
        Assert.Equal(negotiation, item.GetProperty("negotiationId").GetGuid());
        Assert.DoesNotContain(email, text, StringComparison.OrdinalIgnoreCase);
        AssertNoLogLineHolds(host, email);
    }

    [Fact]
    public async Task CE_05_ThePlatformsWrite_IsAskedOfTheFieldPolicy_AndItsRefusalIs403()
    {
        await using var host = new RefusingPolicyHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var negotiation = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var rows = await RowsAsync(host, owner.Sub, buyer.Sub);
        host.Refuses = true;

        using var response = await SetAsync(host, owner.Sub, negotiation, NewEmail());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal($$"""{"error":"{{PlatformEndpoints.NotThePlatformsField}}"}""", await response.Content.ReadAsStringAsync());
        Assert.Equal(rows, await RowsAsync(host, owner.Sub, buyer.Sub));
    }

    [Fact]
    public async Task CE_06_TheSameAddressAgain_IsARepeat_AndWritesNothing_AlsoAfterTheDealAndAfterANewerChoiceElsewhere()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var elsewhere = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        var email = NewEmail();
        var first = await SetOkAsync(host, owner.Sub, side.Negotiation, email);

        async Task AssertRepeatAsync()
        {
            var rows = await RowsAsync(host, owner.Sub, buyer.Sub);
            host.Clock.Move(TimeSpan.FromMinutes(1));
            var again = await SetOkAsync(host, owner.Sub, side.Negotiation, email);
            Assert.True(again.GetProperty("repeat").GetBoolean());
            Assert.Equal(first.GetProperty("contactEmailVerifiedAt").GetDateTimeOffset(), again.GetProperty("contactEmailVerifiedAt").GetDateTimeOffset());
            Assert.Equal(rows, await RowsAsync(host, owner.Sub, buyer.Sub));
            Assert.Equal(PlatformUse.Repeat, (await UseRowsAsync(host)).Where(u => u.NegotiationId == side.Negotiation).MaxBy(u => u.At)!.Outcome);
        }

        await AssertRepeatAsync();
        var newer = NewEmail();
        await SetOkAsync(host, owner.Sub, elsewhere, newer);
        await AssertRepeatAsync();
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));
        await AssertRepeatAsync();
        Assert.Equal(newer, (await SuspensionTestSupport.RowAsync(host, owner.Sub)).ContactEmail);

        // Another case is another address: compared exactly.
        using var otherCase = await SetAsync(host, owner.Sub, side.Negotiation, email.ToUpperInvariant());
        Assert.Equal(HttpStatusCode.Conflict, otherCase.StatusCode);
    }

    [Fact]
    public async Task CE_07_OnlyAnOpenOrPausedNegotiation_WhoseEndHasNotPassed_TakesAChange()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        foreach (var (status, ended, refused) in new (NegotiationStatus, bool, string?)[]
                 {
                     (NegotiationStatus.Open, false, null), (NegotiationStatus.Paused, false, null),
                     (NegotiationStatus.Agreed, false, "Agreed"), (NegotiationStatus.Closed, false, "Closed"), (NegotiationStatus.Expired, false, "Expired"),
                     (NegotiationStatus.Open, true, "Expired"), (NegotiationStatus.Paused, true, "Expired"), (NegotiationStatus.Agreed, true, "Agreed"),
                 })
        {
            var negotiation = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
            await SetNegotiationStatusAsync(host, negotiation, status);
            await SetEndsAtAsync(host, negotiation, DateTimeOffset.UtcNow.AddMinutes(ended ? -1 : 60));
            var rows = await RowsAsync(host, owner.Sub, buyer.Sub);

            using var response = await SetAsync(host, buyer.Sub, negotiation, NewEmail());
            var text = await response.Content.ReadAsStringAsync();

            if (refused is null)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, $"{status} {ended}: {text}");
                continue;
            }

            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{status} {ended}: {text}");
            Assert.Equal($$"""{"error":"{{PlatformEndpoints.ContactCanNoLongerChange}}","status":"{{refused}}"}""", text);
            Assert.Equal(rows, await RowsAsync(host, owner.Sub, buyer.Sub));
        }
    }

    // ---- CE-08, CE-09: after a deal ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CE_08_AfterADeal_EveryRead_TheAnswerItsRepeatAndTheSignedDeal_GiveTheSides_WhateverIsUsedElsewhereLater(bool byApproval)
    {
        await using var host = new PlatformTestHost();
        var deal = await DoorwayMoveSupport.DealAsync(host);
        var elsewhere = await StartIdAsync(deal.Buyer.Client, await CreateIdAsync(deal.Owner.Client));
        var offer = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());
        await SetOkAsync(host, deal.Owner.Sub, deal.Negotiation, ownerEmail);
        await SetOkAsync(host, deal.Buyer.Sub, deal.Negotiation, buyerEmail);
        // A newer choice of both elsewhere, before the deal.
        await SetOkAsync(host, deal.Owner.Sub, elsewhere, NewEmail());
        await SetOkAsync(host, deal.Buyer.Sub, elsewhere, NewEmail());

        var path = byApproval ? $"/waiting-accepts/{await DoorwayMoveSupport.WaitsOkAsync(deal.Buyer.Assistant, offer)}/approve" : $"/offers/{offer}/accept";
        var key = "accept-" + TestIds.Letters(10);
        async Task<string> AcceptKeyedAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Headers.Add("Idempotency-Key", key);
            using var response = await deal.Buyer.Client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, text);
            return text;
        }

        var answer = await AcceptKeyedAsync();
        AssertTheirs(ownerEmail, answer);

        async Task AssertReadsAsync()
        {
            foreach (var (client, email) in new[] { (deal.Buyer.Client, ownerEmail), (deal.Owner.Client, buyerEmail) })
            {
                var negotiation = await TextAsync(client, $"/negotiations/{deal.Negotiation}");
                AssertTheirs(email, negotiation);
                AssertTheirs(email, JsonDocument.Parse(negotiation).RootElement.GetProperty("offers").EnumerateArray()
                    .Single(o => o.GetProperty("status").GetString() == "Accepted").GetRawText());
                AssertTheirs(email, await TextAsync(client, $"/offers/{offer}"));
            }
        }

        await AssertReadsAsync();
        var stored = await host.ReadAsync(db => db.RequestReceipts.AsNoTracking().SingleAsync(r => r.CallerSub == deal.Buyer.Sub && r.OfferId == offer));
        Assert.DoesNotContain(ownerEmail, stored.Body, StringComparison.OrdinalIgnoreCase);
        var signed = await VerifiedEmailRuleTests.DealBodyAsync(host, deal.Negotiation);
        foreach (var (party, email) in new[] { ("partyA", buyerEmail), ("partyB", ownerEmail) })
        {
            Assert.Equal(email, signed.GetProperty(party).GetProperty("contactEmail").GetString());
            Assert.True(signed.GetProperty(party).GetProperty("contactEmailVerified").GetBoolean());
        }

        // Changed elsewhere after the deal, by both routes: nothing of this one moves.
        foreach (var sub in new[] { deal.Owner.Sub, deal.Buyer.Sub })
        {
            await SetOwnAsync(host, sub, NewEmail());
            await SetOkAsync(host, sub, elsewhere, NewEmail());
        }

        await AssertReadsAsync();
        Assert.Equal(answer, await AcceptKeyedAsync());
        AssertNoLogLineHolds(host, ownerEmail, buyerEmail);
    }

    [Fact]
    public async Task CE_09_AnOldRowWithEmptySides_IsFixedByTheAccept_FromWhatIsStoredThen_AndAnAgreedOneReadsAsItDid()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        await EmptySidesAsync(host, side.Negotiation);
        var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());

        // The request has loaded both people, as its sign-in does, when their addresses change.
        using (var scope = host.Services.CreateScope())
        {
            var loaded = scope.ServiceProvider.GetRequiredService<IParticipantRepository>();
            foreach (var sub in new[] { owner.Sub, buyer.Sub })
                Assert.NotEqual(sub == owner.Sub ? ownerEmail : buyerEmail, (await loaded.GetBySubAsync(sub))!.ContactEmail);
            var origin = MoveOrigin.ByHand(null) with
            {
                AfterReplay = async (_, _) =>
                {
                    await SetOwnAsync(host, owner.Sub, ownerEmail);
                    await SetOwnAsync(host, buyer.Sub, buyerEmail);
                    return null;
                }
            };
            var result = await scope.ServiceProvider.GetRequiredService<DealMoves>().AcceptAsync(origin, buyer.Sub, side.Offer, default);
            Assert.Equal(200, result.StatusCode);
            AssertTheirs(ownerEmail, JsonSerializer.Serialize(result.Answer, Web));
        }

        Assert.Equal((buyerEmail, ownerEmail), EmailsOf(await NegotiationAsync(host, side.Negotiation)));
        var signed = await VerifiedEmailRuleTests.DealBodyAsync(host, side.Negotiation);
        Assert.Equal((buyerEmail, ownerEmail), (signed.GetProperty("partyA").GetProperty("contactEmail").GetString(), signed.GetProperty("partyB").GetProperty("contactEmail").GetString()));
        await SetOwnAsync(host, owner.Sub, NewEmail());
        Assert.Equal(ownerEmail, await TheirsAsync(buyer.Client, $"/negotiations/{side.Negotiation}"));

        // Agreed before the columns were there: the participant's own, as before.
        await EmptySidesAsync(host, side.Negotiation);
        var own = NewEmail();
        await SetOwnAsync(host, owner.Sub, own);
        Assert.Equal(own, await TheirsAsync(buyer.Client, $"/negotiations/{side.Negotiation}"));
        Assert.Equal(own, await TheirsAsync(buyer.Client, $"/offers/{side.Offer}"));
        Assert.Equal(own, await MineAsync(owner.Client, side.Negotiation));
    }

    [Fact]
    public async Task CE_09_ANegotiationMarkedDeleted_StillGivesItsSides_AndNoNegotiationGivesNoAddress()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var email = NewEmail();
        await SetOkAsync(host, owner.Sub, side.Negotiation, email);
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));
        await SetOwnAsync(host, owner.Sub, NewEmail());
        await SoftDeleteNegotiationAsync(host, side.Negotiation);

        async Task<ContactRelease.Released> ReleaseAsync(Guid negotiation, Guid offer)
        {
            using var scope = host.Services.CreateScope();
            var services = scope.ServiceProvider;
            var (grants, negotiations, participants, policy) = (
                services.GetRequiredService<IAcceptGrantRepository>(), services.GetRequiredService<INegotiationRepository>(),
                services.GetRequiredService<IParticipantRepository>(), services.GetRequiredService<IFieldPolicy>());
            var byNegotiation = await ContactRelease.ForNegotiationAsync(grants, negotiations, participants, policy, negotiation, buyer.Sub, true, default);
            Assert.Equal(byNegotiation, await ContactRelease.ForAcceptedOfferAsync(grants, negotiations, participants, policy, offer, buyer.Sub, true, default));
            return byNegotiation;
        }

        Assert.Equal(new ContactRelease.Released(true, email, true), await ReleaseAsync(side.Negotiation, side.Offer));

        // A grant that names no negotiation there is.
        var (missing, itsOffer) = (Guid.NewGuid(), Guid.NewGuid());
        await host.ReadAsync(db =>
        {
            var (first, second) = AcceptGrant.CreatePair(itsOffer, missing, buyer.Sub, owner.Sub);
            db.AcceptGrants.AddRange(first, second);
            return db.SaveChangesAsync();
        });
        Assert.Equal(new ContactRelease.Released(true, null, false), await ReleaseAsync(missing, itsOffer));
    }

    // ---- CE-10: the other side is not told ----

    [Fact]
    public async Task CE_10_AChange_ShowsTheOtherSideNothing_AndStagesNoEventAndNoEntry()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        async Task<string> SeenAsync()
        {
            var seen = new List<string>();
            foreach (var path in new[] { $"/negotiations/{side.Negotiation}", "/negotiations", $"/negotiations/{side.Negotiation}/history", $"/offers/{side.Offer}", "/offers" })
                seen.Add(await TextAsync(buyer.Client, path));
            seen.Add(await host.ReadAsync(async db =>
                $"{await db.EngineEvents.CountAsync(e => e.NegotiationId == side.Negotiation)} {await db.OfferHistory.CountAsync(h => h.NegotiationId == side.Negotiation)}"));
            return string.Join('\n', seen);
        }

        var before = await SeenAsync();
        var email = NewEmail();
        await SetOkAsync(host, owner.Sub, side.Negotiation, email);

        var after = await SeenAsync();
        Assert.Equal(before, after);
        Assert.DoesNotContain(email, after, StringComparison.OrdinalIgnoreCase);
        AssertNoLogLineHolds(host, email);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CE_10_TheOtherSidesAccept_AndItsClose_WithTheVersionReadBeforeTheChange_Succeed(bool accept)
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var email = NewEmail();
        var changed = false;
        // The hook runs after the move has read the negotiation and before it holds anything.
        var origin = MoveOrigin.ByHand(null) with
        {
            AfterReplay = async (_, _) =>
            {
                await SetOkAsync(host, owner.Sub, side.Negotiation, email);
                changed = true;
                return null;
            }
        };

        using var scope = host.Services.CreateScope();
        var moves = scope.ServiceProvider.GetRequiredService<DealMoves>();
        var result = accept
            ? await moves.AcceptAsync(origin, buyer.Sub, side.Offer, default)
            : await moves.CloseAsync(origin, buyer.Sub, side.Negotiation, default);

        Assert.True(changed);
        Assert.Equal((200, true), (result.StatusCode, result.TookEffect));
        var text = JsonSerializer.Serialize(result.Answer, Web);
        if (accept)
            AssertTheirs(email, text);
        else
            Assert.DoesNotContain(email, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(email, (await NegotiationAsync(host, side.Negotiation)).PartyBContactEmail);
    }

    // ---- CE-12: the person's own address ----

    [Fact]
    public async Task CE_12_TheOwnRead_ShowsTheOwnAddress_AndNoOtherAnswerDoes()
    {
        await using var host = new PlatformTestHost();
        var deal = await DoorwayMoveSupport.DealAsync(host);
        var offer = await CreatedIdAsync(PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        var (ownerEmail, buyerEmail) = (NewEmail(), NewEmail());
        await SetOkAsync(host, deal.Owner.Sub, deal.Negotiation, ownerEmail);
        await SetOkAsync(host, deal.Buyer.Sub, deal.Negotiation, buyerEmail);

        // A pass counts as the person, as its full bot's key does.
        using var byPass = host.CreateDefaultClient(new PassSigner(host, await IssuePassAsync(host, deal.Buyer.Sub, NewSession())));
        foreach (var (client, mine, theirs) in new[] { (deal.Owner.Client, ownerEmail, buyerEmail), (deal.Buyer.Client, buyerEmail, ownerEmail), (byPass, buyerEmail, ownerEmail) })
        {
            var own = await TextAsync(client, $"/negotiations/{deal.Negotiation}");
            Assert.Equal(mine, JsonDocument.Parse(own).RootElement.GetProperty("myContactEmail").GetString());
            Assert.DoesNotContain(theirs, own, StringComparison.OrdinalIgnoreCase);
        }

        // Everything else either side, or its assistant at any tool, can read.
        var others = new List<string>();
        foreach (var party in new[] { deal.Owner, deal.Buyer })
        {
            foreach (var path in new[] { "/negotiations", $"/negotiations/{deal.Negotiation}/history", $"/offers/{offer}", "/offers", $"/negotiations/{deal.Negotiation}/strategy", $"/search/artifacts/{deal.Listing}" })
            {
                using var response = await party.Client.GetAsync(path);
                others.Add(await response.Content.ReadAsStringAsync());
            }

            foreach (var tool in DoorwayTestSupport.Reads.Append("read_knowledge").Append("list_negotiations"))
            {
                object? parameters = tool switch
                {
                    "get_listing" => new { artifactId = deal.Listing },
                    "get_negotiation" or "get_strategy" => new { negotiationId = deal.Negotiation },
                    _ => null,
                };
                using var response = await DoorwayTestSupport.InvokeAsync(party.Assistant, tool, parameters);
                others.Add(await response.Content.ReadAsStringAsync());
            }

            using var direct = await party.Assistant.GetAsync($"/negotiations/{deal.Negotiation}");
            Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        }

        var placed = await DoorwayMoveSupport.MoveOkAsync(deal.Buyer.Assistant, "counter_offer", DoorwayMoveSupport.Counter(offer, 450m));
        others.Add(placed.GetRawText());
        using (var close = await CloseAsync(deal.Buyer.Client, deal.Negotiation))
            others.Add(await close.Content.ReadAsStringAsync());
        Assert.All(others, text =>
        {
            Assert.DoesNotContain("myContactEmail", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(ownerEmail, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(buyerEmail, text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task CE_12_WithAnEmptySide_TheOwnReadShowsTheParticipantsAddress_OnlyWhenItHasAMark()
    {
        await using var host = new PlatformTestHost();
        var (ownerEmail, unmarked) = (NewEmail(), NewEmail());
        var owner = await PlatformPartyAsync(host, ownerEmail);
        var buyer = await PlatformPartyAsync(host);
        var negotiation = await StartIdAsync(buyer.Client, await CreateIdAsync(owner.Client));
        await EmptySidesAsync(host, negotiation);
        Assert.Equal(ownerEmail, await MineAsync(owner.Client, negotiation));

        await host.ReadAsync(db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.ContactEmail, unmarked).SetProperty(p => p.ContactEmailVerifiedAt, (DateTimeOffset?)null)));
        var text = await TextAsync(owner.Client, $"/negotiations/{negotiation}");
        Assert.DoesNotContain("myContactEmail", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(unmarked, text, StringComparison.OrdinalIgnoreCase);
    }

    // ---- CE-13: suspended, deleted ----

    [Fact]
    public async Task CE_13_ASuspendedSide_IsHeldBack_AndComesBackAsItWas_ADeletedOneGivesNothing()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
        var email = NewEmail();
        await SetOkAsync(host, owner.Sub, side.Negotiation, email);
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));
        await SetOwnAsync(host, owner.Sub, NewEmail());
        string[] paths = [$"/negotiations/{side.Negotiation}", $"/offers/{side.Offer}"];

        await SuspensionTestSupport.SuspendAsync(host, owner.Sub);
        foreach (var path in paths)
        {
            var body = JsonDocument.Parse(await TextAsync(buyer.Client, path)).RootElement;
            Assert.True(body.GetProperty("includesContactEmail").GetBoolean());
            Assert.False(body.TryGetProperty("counterpartyContactEmail", out var held) && held.ValueKind != JsonValueKind.Null);
        }

        // The repeat of a suspended one is refused too: its row is not to be held.
        using (var refused = await SetAsync(host, owner.Sub, side.Negotiation, email))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        await SuspensionTestSupport.ReinstateAsync(host, owner.Sub);
        foreach (var path in paths)
            Assert.Equal(email, await TheirsAsync(buyer.Client, path));

        await DeliveryTestSupport.DeleteParticipantAsync(host, owner.Sub);
        foreach (var path in paths)
        {
            var text = await TextAsync(buyer.Client, path);
            Assert.DoesNotContain(email, text, StringComparison.OrdinalIgnoreCase);
            Assert.True(JsonDocument.Parse(text).RootElement.GetProperty("identitySealed").GetBoolean());
        }

        using var gone = await SetAsync(host, owner.Sub, side.Negotiation, email);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    // ---- helpers ----

    internal static string RouteOf(string sub, Guid negotiation) => $"/platform/participants/{sub}/negotiations/{negotiation}/contact";

    internal static Task<HttpResponseMessage> SetAsync(PlatformTestHost host, string sub, Guid negotiation, string email)
        => SignedAsync(host, HttpMethod.Put, RouteOf(sub, negotiation), new { contactEmail = email });

    internal static async Task<JsonElement> SetOkAsync(PlatformTestHost host, string sub, Guid negotiation, string email)
    {
        using var response = await SetAsync(host, sub, negotiation, email);
        return await JsonOf(response, HttpStatusCode.OK);
    }

    /// <summary>The older route: the participant's own contact email alone.</summary>
    private static async Task SetOwnAsync(PlatformTestHost host, string sub, string email)
    {
        using var response = await SignedAsync(host, HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = email });
        await JsonOf(response, HttpStatusCode.OK);
    }

    private static async Task<string> TextAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    private static async Task<string?> TheirsAsync(HttpClient client, string path)
        => JsonDocument.Parse(await TextAsync(client, path)).RootElement.GetProperty("counterpartyContactEmail").GetString();

    private static async Task<string?> MineAsync(HttpClient client, Guid negotiation)
        => JsonDocument.Parse(await TextAsync(client, $"/negotiations/{negotiation}")).RootElement.GetProperty("myContactEmail").GetString();

    private static void AssertTheirs(string email, string answer)
    {
        var body = JsonDocument.Parse(answer).RootElement;
        Assert.Equal(email, body.GetProperty("counterpartyContactEmail").GetString());
        Assert.True(body.GetProperty("counterpartyContactEmailVerified").GetBoolean());
    }

    private static (string? A, string? B) EmailsOf(Negotiation row) => (row.PartyAContactEmail, row.PartyBContactEmail);

    /// <summary>A negotiation as the release before T28 made it: neither side has an address of its own.</summary>
    private static Task EmptySidesAsync(PlatformTestHost host, Guid negotiation)
        => host.ReadAsync(db => db.Negotiations.Where(n => n.Id == negotiation).ExecuteUpdateAsync(s => s
            .SetProperty(n => n.PartyAContactEmail, (string?)null).SetProperty(n => n.PartyAContactEmailVerifiedAt, (DateTimeOffset?)null)
            .SetProperty(n => n.PartyBContactEmail, (string?)null).SetProperty(n => n.PartyBContactEmailVerifiedAt, (DateTimeOffset?)null)));

    /// <summary>These people and their negotiations as stored: two equal texts mean nothing was written.</summary>
    private static Task<string> RowsAsync(PlatformTestHost host, params string[] subs)
        => host.ReadAsync(async db => JsonSerializer.Serialize(new
        {
            participants = await db.Participants.AsNoTracking().Where(p => subs.Contains(p.Sub)).OrderBy(p => p.Id).ToListAsync(),
            negotiations = await db.Negotiations.AsNoTracking()
                .Where(n => subs.Contains(n.PartyAParticipantId) || subs.Contains(n.PartyBParticipantId)).OrderBy(n => n.Id).ToListAsync()
        }));

    private static string WithoutTrace(string problem)
        => System.Text.RegularExpressions.Regex.Replace(problem, "\"traceId\":\"[^\"]*\"", string.Empty);

    /// <summary>CE-26: no line of the engine's log, EF Core's own included, holds an address.</summary>
    private static void AssertNoLogLineHolds(PlatformTestHost host, params string[] emails)
        => Assert.DoesNotContain(host.LogCollector.Lines, l => emails.Any(e => l.Contains(e, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// A host whose start waits once, after its request has loaded the named people and before its
    /// transaction: what <see cref="Then"/> commits meanwhile is newer than the request's own copies.
    /// </summary>
    private sealed class StaleStartHost : PlatformTestHost
    {
        public IReadOnlyList<string> WhenBothAreLoaded { get; set; } = [];

        public Func<Task>? Then { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddScoped(provider => BeforeTheStart.Wrap(
                ActivatorUtilities.CreateInstance<ArtifactRepository>(provider),
                async () =>
                {
                    if (Then is not { } then)
                        return;
                    Then = null;
                    var people = provider.GetRequiredService<IParticipantRepository>();
                    foreach (var sub in WhenBothAreLoaded)
                        Assert.NotNull(await people.GetBySubAsync(sub));
                    await then();
                })));
        }
    }

    /// <summary>The start's check that the listing is there, which is its last read before its transaction but the field check's.</summary>
    public class BeforeTheStart : DispatchProxy
    {
        private IArtifactRepository _target = null!;
        private Func<Task> _first = null!;

        public static IArtifactRepository Wrap(IArtifactRepository target, Func<Task> first)
        {
            var proxy = Create<IArtifactRepository, BeforeTheStart>();
            var made = (BeforeTheStart)(object)proxy;
            made._target = target;
            made._first = first;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            return targetMethod.Name == nameof(IArtifactRepository.ExistsAsync)
                ? ExistsAsync((Guid)args![0]!, (CancellationToken)args[1]!)
                : targetMethod.Invoke(_target, args);
        }

        private async Task<bool> ExistsAsync(Guid id, CancellationToken cancellationToken)
        {
            await _first();
            return await _target.ExistsAsync(id, cancellationToken);
        }
    }

    /// <summary>A host whose field policy refuses the Platform's write of a contact email while the test says so.</summary>
    private sealed class RefusingPolicyHost : PlatformTestHost
    {
        public bool Refuses { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IFieldPolicy>(new Policy(this)));
        }

        private sealed class Policy(RefusingPolicyHost host) : IFieldPolicy
        {
            private readonly FieldPolicy _real = new();

            public bool Evaluate(FieldPrincipal principal, FieldClass fieldClass, FieldAction action, FieldResourceContext resourceContext)
                => !(host.Refuses && principal.Type == PrincipalType.Platform && fieldClass == FieldClass.ContactEmail && action == FieldAction.Write)
                   && _real.Evaluate(principal, fieldClass, action, resourceContext);

            public bool IsRegistered(FieldClass fieldClass) => _real.IsRegistered(fieldClass);
        }
    }
}

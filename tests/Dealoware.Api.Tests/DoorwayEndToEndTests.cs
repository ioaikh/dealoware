using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Api.Platform;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.WaitingAcceptSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22h's host: the Platform's test host with the Platform's address set and a sender that keeps
/// every message, so the test reads whom each event went to; its own PostgreSQL database.
/// </summary>
public sealed class DoorwayEndToEndHost : DoorwayHost
{
    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_end_to_end";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.ConfigureTestServices(services => services.AddSingleton<IOutboundSender>(Sent));
    }
}

/// <summary>
/// T22-37 (T22h; T22 task document section 6, 2.2 to 2.6, 2.10, 3.2): end to end with assistant
/// keys only. Two participants, each made through the Platform's routes with an assistant key made
/// through them too and no other key; each owner acts through the Platform's pass alone (the
/// listing, the negotiation, the copies, the approval). The buyer's assistant places, the seller's
/// counters, each through the doorway; the buyer's assistant accepts inside its guardrails; the
/// accept waits ("every accept waits" on); its owner approves through the Platform's pass; the
/// deal is made; every doorway answer is free of identity; and each owner is told as 2.10 says.
/// T64-06 (T64 task document 2.3, 2.5): each assistant's bot ID is one of its side's identifying
/// values, so no doorway answer and no message to the other side holds it, while its own side's
/// copy of its move does; the accept its owner approved names none.
/// Runs on SQLite, and in CI's PostgreSQL job too (.github/workflows/ci.yml), which runs this
/// class by its name.
/// </summary>
public class DoorwayEndToEndTests : IClassFixture<DoorwayEndToEndHost>
{
    private readonly DoorwayEndToEndHost _host;

    public DoorwayEndToEndTests(DoorwayEndToEndHost host)
    {
        _host = host;
    }

    /// <summary>One side: its participant, its assistant key's client, the owner's pass client, and every identifying value it has.</summary>
    private sealed record Side(string Sub, HttpClient Assistant, HttpClient Owner, Guid BotId, IReadOnlyList<string> Identifying);

    /// <summary>
    /// A participant through <c>POST /platform/participants</c>, its one bot, an <c>assistant</c>,
    /// through <c>POST /platform/participants/{sub}/bots</c>, and a pass through
    /// <c>POST /platform/passes</c>, every call signed by the Platform.
    /// </summary>
    private async Task<Side> SideAsync(string role)
    {
        var displayName = $"{role} {TestIds.Letters(10)}";
        var email = PlatformTestSupport.NewEmail();
        var platformRef = PlatformTestSupport.NewRef();
        var (sub, _) = await PlatformTestSupport.CreateParticipantAsync(_host, platformRef, email, displayName);
        var botName = $"Helper of {displayName}";
        var botRef = PlatformTestSupport.NewRef("bot");
        var bot = await PlatformTestSupport.CreateBotAsync(_host, sub, "assistant", botRef, botName);
        var pass = await PlatformTestSupport.IssuePassAsync(_host, sub, PlatformTestSupport.NewSession());

        var participant = await ListingTestHarness.ReadAsync(_host, db => db.Participants.AsNoTracking().Where(p => p.Sub == sub).Select(p => p.Id).SingleAsync());
        var bots = await ListingTestHarness.ReadAsync(_host, db => db.Bots.AsNoTracking()
            .Where(b => b.ParticipantId == participant).Select(b => b.Scope).ToListAsync());
        Assert.Equal(["assistant"], bots);

        IReadOnlyList<string> identifying = [sub, platformRef, displayName, email, email.Split('@')[0], bot.ApiKey, bot.BotId.ToString("D"), botName, botRef, pass];
        return new Side(sub, PlatformTestSupport.KeyClient(_host, bot.ApiKey), _host.CreateDefaultClient(new PassSigner(_host, pass)), bot.BotId, identifying);
    }

    /// <summary>Signs every request as the Platform does for a participant's pass: the signature covers the <c>Authorization</c> value and the key.</summary>
    private sealed class PassSigner(PlatformTestHost host, string pass) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var key = request.Headers.TryGetValues(PlatformSignature.IdempotencyKeyHeader, out var keys) ? keys.Single() : null;
            var call = PlatformTestSupport.Sign(host, request.Method, request.RequestUri!.PathAndQuery, body, $"Bearer {pass}", key);
            request.Headers.TryAddWithoutValidation(PlatformSignature.HeaderName, call.Header);
            request.Headers.TryAddWithoutValidation("Authorization", call.Authorization);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task T22_37_EndToEnd_WithAssistantKeysOnly_PlaceCounterAccept_TheAcceptWaits_ThePassApproves_TheDealIsMade()
    {
        await DeliveryTestSupport.QuietAsync(_host);
        await SetEveryAcceptWaitsAsync(_host, on: true);
        _host.Clock.Move(TimeSpan.FromSeconds(61));

        var seller = await SideAsync("seller");
        var buyer = await SideAsync("buyer");
        var answers = new List<(string Tool, string Text)>();

        // The owners, through the Platform's pass: the seller's listing, the buyer's negotiation
        // on it, and a copy on each side with its guardrails.
        var listing = await ListingTestHarness.CreateIdAsync(seller.Owner);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Owner, listing);
        var sellers = await StrategyTestSupport.CreateIdAsync(seller.Owner,
            """{"name":"TEST seller","strategyBody":"Hold near the top.","guardrails":{"lowestValue":80,"currency":"USD","acceptNeedsOwner":false}}""");
        await StrategyTestSupport.AttachOkAsync(seller.Owner, StrategyTestSupport.OnNegotiation(negotiation), sellers);
        var buyers = await StrategyTestSupport.CreateIdAsync(buyer.Owner,
            """{"name":"TEST buyer","strategyBody":"Pay no more than the top.","guardrails":{"highestValue":120,"currency":"USD","acceptNeedsOwner":false}}""");
        await StrategyTestSupport.AttachOkAsync(buyer.Owner, StrategyTestSupport.OnNegotiation(negotiation), buyers);
        var start = await ListingTestHarness.ReadAsync(_host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == negotiation).MaxAsync(e => e.Sequence));

        // Each assistant reads first, as a model would (3.2).
        foreach (var (side, tool, parameters) in new (Side, string, object)[]
                 {
                     (buyer, "get_listing", new { artifactId = listing }),
                     (buyer, "get_negotiation", Target(negotiation)),
                     (buyer, "get_strategy", Target(negotiation)),
                     (seller, "get_negotiation", Target(negotiation)),
                     (seller, "get_strategy", Target(negotiation))
                 })
        {
            var read = await ReadOkAsync(side.Assistant, tool, parameters);
            answers.Add((tool, read.GetRawText()));
        }

        // The buyer's assistant places, the seller's counters, each through the doorway.
        var placed = await MoveOkAsync(buyer.Assistant, "create_offer", Place(negotiation, 90m));
        answers.Add(("create_offer", placed.GetRawText()));
        var offer = OfferIdOf(placed);
        var countered = await MoveOkAsync(seller.Assistant, "counter_offer", Counter(offer, 110m));
        answers.Add(("counter_offer", countered.GetRawText()));
        var counter = OfferIdOf(countered);

        // The buyer's assistant accepts inside its guardrails (110 of at most 120 USD): the accept
        // waits, "every accept waits" being on, and for that alone.
        Guid waiting;
        using (var accept = await KeyedAsync(buyer.Assistant, $"e2e-{TestIds.Letters(12)}", "accept_offer", Offer(counter)))
        {
            var text = await accept.Content.ReadAsStringAsync();
            answers.Add(("accept_offer", text));
            using var again = new HttpResponseMessage(accept.StatusCode) { Content = new StringContent(text) };
            waiting = await WaitsAsync(again, counter);
        }

        var row = await RowAsync(_host, waiting);
        Assert.Equal((WaitingAccept.Waiting, buyer.BotId, counter), (row.Status, row.BotId, row.OfferId));
        Assert.Equal(["everyAcceptWaits"], WaitingAccept.WordsOf(row.Reasons));
        Assert.Equal(OfferStatus.Open, await OfferStatusAsync(_host, counter));
        Assert.Equal(NegotiationStatus.Open, await NegotiationStatusAsync(_host, negotiation));

        // Each assistant still reads the negotiation with no identity in it, the accept waiting.
        foreach (var side in new[] { buyer, seller })
            answers.Add(("get_negotiation", (await ReadOkAsync(side.Assistant, "get_negotiation", Target(negotiation))).GetRawText()));

        // Its owner, through the Platform's pass: the waiting accept listed and read, then approved.
        Assert.Equal([waiting], await ListWaitingAsync(buyer.Owner));
        Assert.Empty(await ListWaitingAsync(seller.Owner));
        Assert.Equal("waiting", await StatusOfAsync(buyer.Owner, waiting));
        using (var approved = await ApproveAsync(buyer.Owner, waiting, key: $"e2e-{TestIds.Letters(12)}"))
            Assert.True(approved.StatusCode == HttpStatusCode.OK, $"{(int)approved.StatusCode} {await approved.Content.ReadAsStringAsync()}");

        // The deal is made: the counter accepted, the negotiation agreed, the approval by the pass.
        row = await RowAsync(_host, waiting);
        Assert.Equal((WaitingAccept.Approved, WaitingAccept.ViaPass, (Guid?)null), (row.Status, row.DecidedVia, row.DecidedByBotId));
        Assert.Equal(OfferStatus.Accepted, await OfferStatusAsync(_host, counter));
        Assert.Equal(NegotiationStatus.Agreed, await NegotiationStatusAsync(_host, negotiation));
        Assert.Single(await EventsAsync(_host, negotiation, EngineEvent.Deal));

        // The place and the counter carry their assistant's bot ID; the accept, made on the
        // owner's approval, is the owner's own accepted entry, with no doorway bot (2.6, point D).
        var history = await ListingTestHarness.ReadAsync(_host, db => db.OfferHistory.AsNoTracking()
            .Where(h => h.NegotiationId == negotiation).ToListAsync());
        Assert.Contains(history, h => h.OfferId == offer && h.DoorwayBotId == buyer.BotId);
        Assert.Contains(history, h => h.OfferId == counter && h.DoorwayBotId == seller.BotId);
        Assert.Contains(history, h => h.OfferId == counter && h.Action == OfferHistoryEntry.Accepted && h.DoorwayBotId == null);

        // After the deal, contact released to the persons, each assistant reads the negotiation
        // and its strategy again: the identity check below covers these answers too (E5.6).
        foreach (var side in new[] { buyer, seller })
            foreach (var tool in new[] { "get_negotiation", "get_strategy" })
                answers.Add((tool, (await ReadOkAsync(side.Assistant, tool, Target(negotiation))).GetRawText()));

        // Every doorway answer free of identity (E7.3; 2.3): no sub, reference, name, email, key,
        // bot ID (T64), bot name or pass of either side, and no field that carries contact.
        Assert.True(answers.Count >= 14);
        foreach (var (tool, text) in answers)
        {
            foreach (var value in seller.Identifying.Concat(buyer.Identifying))
                Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{tool}: the answer holds a party's identifying value.");
            var names = FieldsOf(JsonDocument.Parse(text).RootElement).Select(f => f.Name);
            Assert.DoesNotContain(names, n => n.Contains("contact", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("email", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("displayName", StringComparison.OrdinalIgnoreCase)
                                              || n.Contains("participant", StringComparison.OrdinalIgnoreCase));
        }

        // Each owner told as 2.10 says: approval-needed and approval-answered to the buyer's owner
        // only, by "you"; every other event of the run to both; no message to one side but the
        // deal's holds the other side's identity.
        await DeliveryTestSupport.PassAsync(_host, _host.Clock.GetUtcNow());
        await ListingTestHarness.ReadAsync(_host, DeliveryTestSupport.FreeLeaseAsync);
        var events = await ListingTestHarness.ReadAsync(_host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == negotiation && e.Sequence > start).ToListAsync());
        var types = events.OrderBy(e => e.Sequence).Select(e => e.Type).ToList();
        foreach (var type in new[] { EngineEvent.OfferPlaced, EngineEvent.OfferCountered, EngineEvent.ApprovalNeeded, EngineEvent.ApprovalAnswered, EngineEvent.OfferAccepted, EngineEvent.Deal })
            Assert.Contains(type, types);
        Assert.True(types.IndexOf(EngineEvent.ApprovalNeeded) < types.IndexOf(EngineEvent.ApprovalAnswered));

        var both = new[] { buyer.Sub, seller.Sub }.Order(StringComparer.Ordinal).ToArray();
        foreach (var told in events)
        {
            var deliveries = await DeliveryTestSupport.DeliveriesOfEventAsync(_host, told.Id);
            var recipients = deliveries.Select(d => d.RecipientSub).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (told.Type is EngineEvent.ApprovalNeeded or EngineEvent.ApprovalAnswered)
            {
                Assert.Equal([buyer.Sub], recipients);
                Assert.All(deliveries, d => Assert.Equal("you", JsonDocument.Parse(d.Body).RootElement.GetProperty("by").GetString()));
                if (told.Type == EngineEvent.ApprovalAnswered)
                    Assert.Equal(EngineEvent.ReasonApproved, told.Reason);
            }
            else
            {
                Assert.True(both.SequenceEqual(recipients), $"{told.Type} went to {recipients.Length} of the two parties.");
            }

            // The deal's message carries both parties' contact by design (T17, as any accept); every
            // other message holds nothing of the other side.
            if (told.Type == EngineEvent.Deal)
                continue;
            foreach (var delivery in deliveries)
            {
                var other = delivery.RecipientSub == buyer.Sub ? seller : buyer;
                foreach (var value in other.Identifying)
                    Assert.False(delivery.Body.Contains(value, StringComparison.OrdinalIgnoreCase), $"{told.Type}: {delivery.Body}");

                // T64-06: a move an assistant made names it to its own side alone; the place is
                // the buyer's assistant's and the counter the seller's; nothing else is marked,
                // the accept made on the owner's approval included.
                Guid? expected = (told.Type, delivery.RecipientSub) switch
                {
                    (EngineEvent.OfferPlaced, var sub) when sub == buyer.Sub => buyer.BotId,
                    (EngineEvent.OfferCountered, var sub) when sub == seller.Sub => seller.BotId,
                    _ => null
                };
                var named = JsonDocument.Parse(delivery.Body).RootElement.TryGetProperty("botId", out var botId) ? botId.GetGuid() : (Guid?)null;
                Assert.True(expected == named, $"{told.Type}: {delivery.Body}");
            }
        }

        // The Platform was sent approval-needed (each message's signature is checked by
        // EventSigningTests and PlatformContractTests).
        Assert.Contains(_host.Sent.Calls, c => c.Body.Contains(EngineEvent.ApprovalNeeded, StringComparison.Ordinal));
    }
}

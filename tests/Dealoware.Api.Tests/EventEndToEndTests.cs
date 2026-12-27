using System.Text;
using System.Text.Json;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-24 (the HLS E7 finish line, task document 2.4 and 2.5) and the deal's delivery of
/// T17-26: every change of 2.2 produces one signed message per recipient that reaches a test
/// receiver set as the Platform and each of the recipient's proved callback addresses, in order
/// per negotiation (or listing) and destination. The receiver down for an hour is in
/// <see cref="EventRetryTests"/>.
/// </summary>
[Collection("WebAppTests")]
public class EventEndToEndTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public EventEndToEndTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_24_EveryChange_ReachesThePlatform_AndTheRightAddresses_Once_Signed_InOrder()
    {
        await using var env = CallbackEnvironment.Start(_factory, PlatformUrl);
        var scenario = await EventScenario.RunAsync(env);
        await PassUntilQuietAsync(env);

        var events = await scenario.EventsAsync(env);
        Assert.Equal(EngineEvent.Types.Order(), events.Select(e => e.Type).Distinct().Order());
        var eventIds = events.Select(e => e.Id).ToHashSet();
        var messages = MessagesOf(env.Receiver).Where(m => eventIds.Contains(m.EventId)).ToList();
        var parties = scenario.Everyone.ToDictionary(p => p.Sub, StringComparer.Ordinal);

        foreach (var e in events)
        {
            var recipients = await RecipientsAsync(e);
            Assert.NotEmpty(recipients);
            foreach (var recipient in recipients)
            {
                var got = messages.Where(m => m.EventId == e.Id && m.Recipient == recipient).ToList();
                // Once to the Platform, once to the recipient's one proved address; one message.
                Assert.Single(got, m => m.ToPlatform);
                Assert.Single(got, m => !m.ToPlatform && m.Request.Path == parties[recipient].CallbackPath);
                Assert.Equal(2, got.Count);
                Assert.Single(got.Select(m => m.Id).Distinct());
                Assert.All(got, m => Assert.Equal(e.Type, m.Type));
            }

            Assert.Equal(recipients.Count * 2, messages.Count(m => m.EventId == e.Id));
        }

        Assert.All(messages, m => AssertSigned(env.Host, m));

        // In order per order group and destination.
        foreach (var stream in messages.GroupBy(m => (m.ToPlatform ? "platform" : m.Request.Path, OrderGroupOf(m))))
        {
            var sequences = stream.Select(m => events.Single(e => e.Id == m.EventId).Sequence).ToList();
            Assert.Equal(sequences.Order(), sequences);
        }

        // Every delivery of the scenario is delivered, after one try, with its record.
        var deliveries = await ReadAsync(_factory, db => db.EventDeliveries.AsNoTracking()
            .Where(d => eventIds.Contains(d.EventId)).ToListAsync());
        Assert.Equal(messages.Count, deliveries.Count);
        Assert.All(deliveries, d =>
        {
            Assert.NotNull(d.DeliveredAt);
            Assert.Equal(1, d.AttemptCount);
        });
        var attempts = await ReadAsync(_factory, db => db.DeliveryAttempts.AsNoTracking()
            .Where(a => db.EventDeliveries.Any(d => d.Id == a.DeliveryId && eventIds.Contains(d.EventId))).ToListAsync());
        Assert.Equal(deliveries.Count, attempts.Count);
        Assert.All(attempts, a =>
        {
            Assert.Equal(DeliveryAttempt.Delivered, a.Outcome);
            Assert.Equal(200, a.StatusCode);
        });

        async Task<List<string>> RecipientsAsync(EngineEvent e)
        {
            // T22f (task document 2.10): an approval event goes to its owner (the actor) only;
            // T63f (T63 2.10): so does parameters-needed, one for each side of each plain start;
            // T49 (T49 2.6): so does deal-feedback, one for each side that gave it; T47 (T47 2.10):
            // so does knowledge-waiting, which names no negotiation.
            // Named by type and reason, not read from the rule under test.
            if (WaitingAcceptSupport.IsToItsOwnerAlone(e.Type, e.Reason))
                return [e.ActorSub!];

            // T24 (T24 3.6): the suspended person alone.
            if (e.Type == EngineEvent.ParticipantSuspended)
                return [scenario.Suspended.Sub];

            if (e.NegotiationId is { } n)
            {
                var negotiation = await NegotiationAsync(_factory, n);
                return [negotiation.PartyAParticipantId, negotiation.PartyBParticipantId];
            }

            return [scenario.Owner.Sub];
        }

        string OrderGroupOf(ReceivedMessage m)
            => m.Negotiation is { } n ? $"n:{n}"
                : m.Body.TryGetProperty("listingId", out var l) ? $"l:{l.GetGuid()}"
                : $"p:{m.Recipient}";
    }

    [Fact]
    public async Task T17_26_TheDeal_IsSentToBothPartiesProvedAddresses_AsTheStoredSignedText()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var (owner, _) = await WithAddressAsync(env, "owner", "owner");
        var (buyer, _) = await WithAddressAsync(env, "buyer", "buyer");
        var tag = TestIds.Letters(10);
        await SetContactAsync(owner.Client, $"owner-{tag}@contact.example", $"owner-{tag}@login.example");
        await SetContactAsync(buyer.Client, $"buyer-{tag}@contact.example", $"buyer-{tag}@login.example");
        var listing = await CreateIdAsync(owner.Client, Body());
        await QuietAsync(env.Host);
        var negotiation = await StartIdAsync(buyer.Client, listing);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 640m));
        await OkAsync(AcceptAsync(buyer.Client, offer));

        await PassUntilQuietAsync(env);

        var record = await ReadAsync(_factory, db => db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation));
        var deals = MessagesOf(env.Receiver).Where(m => m.Type == EngineEvent.Deal).ToList();
        Assert.Equal(["/buyer", "/owner"], deals.Select(m => m.Request.Path).Order());
        Assert.Equal(new[] { owner.Sub, buyer.Sub }.Order(), deals.Select(m => m.Recipient).Order());
        var published = env.Host.Services.GetRequiredService<EventSigner>().Keys.Published[0].PublicKey;
        foreach (var message in deals)
        {
            AssertSigned(env.Host, message);
            Assert.Equal(negotiation, message.Negotiation);
            Assert.Equal(offer, message.Body.GetProperty("offerId").GetGuid());
            var text = message.Body.GetProperty("deal").GetString()!;
            Assert.Equal(record.Body, text);
            Assert.Equal(record.Signature, message.Body.GetProperty("dealSignature").GetString());
            Assert.Equal(record.KeyId, message.Body.GetProperty("dealKeyId").GetString());

            // A receiver can keep the three and check the deal on its own.
            Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(text), record.Signature, published));
            var deal = JsonDocument.Parse(text).RootElement;
            Assert.Equal($"owner-{tag}@contact.example", deal.GetProperty("partyB").GetProperty("contactEmail").GetString());
            Assert.Equal($"buyer-{tag}@contact.example", deal.GetProperty("partyA").GetProperty("contactEmail").GetString());
            Assert.DoesNotContain("login.example", text, StringComparison.Ordinal);
            Assert.DoesNotContain(TestReceiver.Name, text, StringComparison.Ordinal);
        }
    }

    /// <summary>Passes until one expands and sends nothing.</summary>
    internal static async Task PassUntilQuietAsync(CallbackEnvironment env)
    {
        for (var i = 0; i < 10; i++)
        {
            var result = await PassAsync(env.Host);
            Assert.True(result.Held);
            if (result.Expanded == 0 && result.Sent == 0 && result.Dropped == 0)
                return;
        }

        Assert.Fail("The passes did not come to rest.");
    }
}

using Dealoware.Api.Negotiations;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DeliveryTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>A participant of the scenario, with everything that must never reach another party before the accept.</summary>
public sealed record ScenarioParty(ListingParty Party, Guid Callback, string CallbackPath, string ContactEmail, string LoginEmail, string DisplayName)
{
    public string Sub => Party.Sub;

    public HttpClient Client => Party.Client;
}

/// <summary>
/// T17 (T17-08, T17-24): one run through the engine that writes every event type of the task
/// document's 2.2, among an owner and four buyers, each with a proved callback address, a
/// contact email and a login email. The owner's listings carry a name the owner wrote, and
/// every offer carries the harness's terms text. T47: the owner has an assistant, whose suggestion for
/// a knowledge file waits. T24: a sixth participant, with the same, who does nothing and is suspended
/// at the end.
/// </summary>
public sealed class EventScenario
{
    public const string ListingName = "Road bike, only the owner wrote this";

    private EventScenario(ScenarioParty owner, ScenarioParty[] buyers, ScenarioParty suspended)
    {
        Owner = owner;
        Buyers = buyers;
        Suspended = suspended;
    }

    public ScenarioParty Owner { get; }

    public ScenarioParty[] Buyers { get; }

    /// <summary>T24: in no negotiation; the operator suspends them at the end.</summary>
    public ScenarioParty Suspended { get; }

    public IEnumerable<ScenarioParty> Everyone => Buyers.Prepend(Owner).Append(Suspended);

    /// <summary>The first listing: reserved, reopened, then removed.</summary>
    public Guid Main { get; private set; }

    /// <summary>The second listing: reserved and completed.</summary>
    public Guid Second { get; private set; }

    /// <summary>
    /// The negotiations: [0] the accepted one, [1] paused and resumed, then closed, [2] expired,
    /// [3] warned, [4] on the second listing, accepted, with the feedback of both its sides, whose
    /// answers are opposite (T49), [5] stopped by the doorway's repeat stop (T22e1),
    /// then, its assistant's final move, an accept that waits, which its owner rejects (T22f),
    /// then closed, on the second listing.
    /// </summary>
    public Guid[] Negotiations { get; } = new Guid[6];

    /// <summary>T47: the owner's assistant bot, which suggests one knowledge line and does nothing else.</summary>
    public Guid OwnersAssistant { get; private set; }

    /// <summary>The offer accepted on the main listing.</summary>
    public Guid Accepted { get; private set; }

    public static async Task<EventScenario> RunAsync(CallbackEnvironment env)
    {
        var tag = TestIds.Letters(10);
        async Task<ScenarioParty> PartyAsync(string role)
        {
            var path = $"cb-{role}-{tag}";
            var (party, callback) = await WithAddressAsync(env, role, path);
            var contact = $"{role}-{tag}@contact.example";
            var login = $"{role}-{tag}@login.example";
            await SetContactAsync(party.Client, contact, login);
            var name = await ReadAsync(env.Host, db => db.Participants.AsNoTracking()
                .Where(p => p.Sub == party.Sub).Select(p => p.DisplayName).SingleAsync());
            return new ScenarioParty(party, callback, "/" + path, contact, login, name!);
        }

        var owner = await PartyAsync("owner");
        var buyers = new ScenarioParty[4];
        for (var i = 0; i < buyers.Length; i++)
            buyers[i] = await PartyAsync($"buyer{i + 1}");
        var s = new EventScenario(owner, buyers, await PartyAsync("suspended"));
        await QuietAsync(env.Host);
        await s.PlayAsync(env);
        return s;
    }

    private async Task PlayAsync(CallbackEnvironment env)
    {
        var host = env.Host;
        var o = Owner.Client;
        Main = await CreateIdAsync(o, Body(ListingName));

        // Started, placed, countered, declined, placed again.
        var n1 = Negotiations[0] = await StartIdAsync(Buyers[0].Client, Main);
        var p1 = await CreatedIdAsync(PlaceAsync(o, n1, 500m));
        var c1 = await CreatedIdAsync(CounterAsync(Buyers[0].Client, p1, 450m));
        await OkAsync(DeclineAsync(o, c1));
        Accepted = await CreatedIdAsync(PlaceAsync(o, n1, 480m));

        // Withdrawn, and an open offer left in a negotiation the accept pauses.
        var n2 = Negotiations[1] = await StartIdAsync(Buyers[1].Client, Main);
        var q1 = await CreatedIdAsync(PlaceAsync(o, n2, 470m));
        await OkAsync(o.PostAsync($"/offers/{q1}/withdraw", null));
        await CreatedIdAsync(PlaceAsync(o, n2, 460m));

        // A negotiation past its end, which the accept expires, with its offer cancelled.
        var n3 = Negotiations[2] = await StartIdAsync(Buyers[2].Client, Main);
        await CreatedIdAsync(PlaceAsync(o, n3, 440m));
        await SetEndsAtAsync(host, n3, DateTimeOffset.UtcNow.AddMinutes(-2));

        // A spare offer the accept cancels; then the accept: reserved, paused, expired,
        // cancelled, accepted, cancelled, and the deal.
        await CreatedIdAsync(PlaceAsync(Buyers[0].Client, n1, 300m));
        await OkAsync(AcceptAsync(Buyers[0].Client, Accepted));

        // Reopened, with the paused negotiation resumed; then a party's close.
        await OkAsync(ReopenAsync(o, Main));
        await OkAsync(CloseAsync(Buyers[1].Client, n2));

        // The warning, for a negotiation that ends within 24 hours.
        var n4 = Negotiations[3] = await StartIdAsync(Buyers[3].Client, Main);
        await SetEndsAtAsync(host, n4, DateTimeOffset.UtcNow.AddHours(2));
        await ReadAsync(host, db => NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));

        // Completed: a second listing reserved and completed.
        Second = await CreateIdAsync(o, Body(ListingName + " (second)"));

        // T22e1: the doorway's repeat stop, before the second listing's accept. Their 85 by
        // hand, our 90 by the third buyer's assistant, in turn: our third 90 is refused and
        // both parties are told, by the engine. Then the buyer's close by hand.
        var n6 = Negotiations[5] = await StartIdAsync(Buyers[2].Client, Second);
        var copy = await StrategyTestSupport.CreateIdAsync(Buyers[2].Client, """{"name":"TEST neutral","strategyBody":"Talk it through."}""");
        await StrategyTestSupport.AttachOkAsync(Buyers[2].Client, StrategyTestSupport.OnNegotiation(n6), copy);
        using (var assistant = host.CreateClient())
        {
            assistant.DefaultRequestHeaders.Add("Authorization", $"ApiKey {await PlatformTestSupport.StoredBotKeyAsync(host, Buyers[2].Sub, "assistant")}");
            var theirs = await CreatedIdAsync(PlaceAsync(o, n6, 85m));
            for (var i = 0; i < 3; i++)
            {
                using var countered = await DoorwayTestSupport.InvokeAsync(assistant, "counter_offer", new { offerId = theirs, amount = 90m, currency = "USD" });
                var text = await countered.Content.ReadAsStringAsync();
                if (i == 2)
                {
                    Assert.True(countered.StatusCode == System.Net.HttpStatusCode.Forbidden, $"{(int)countered.StatusCode} {text}");
                    break;
                }

                Assert.True(countered.StatusCode == System.Net.HttpStatusCode.OK, $"{(int)countered.StatusCode} {text}");
                var ours = System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("toolResult").GetProperty("allowedFields")
                    .EnumerateArray().Single(f => f.GetProperty("name").GetString() == "offerId").GetProperty("value").GetGuid();
                theirs = await CreatedIdAsync(CounterAsync(o, ours, 85m));
            }

            // T22f: after the stop, the assistant's accept of the owner's 85 is its final move,
            // and waits (afterStop): approval-needed, to the buyer only. The buyer rejects it by
            // hand: approval-answered, to the buyer only.
            using var accepted = await DoorwayTestSupport.InvokeAsync(assistant, "accept_offer", new { offerId = theirs });
            var acceptText = await accepted.Content.ReadAsStringAsync();
            Assert.True(accepted.StatusCode == System.Net.HttpStatusCode.OK, $"{(int)accepted.StatusCode} {acceptText}");
            var waiting = System.Text.Json.JsonDocument.Parse(acceptText).RootElement.GetProperty("toolResult").GetProperty("allowedFields")
                .EnumerateArray().Single(f => f.GetProperty("name").GetString() == "waitingAcceptId").GetProperty("value").GetGuid();
            await OkAsync(Buyers[2].Client.PostAsync($"/waiting-accepts/{waiting}/reject", null));
        }

        await OkAsync(CloseAsync(Buyers[2].Client, n6));

        var n5 = Negotiations[4] = await StartIdAsync(Buyers[3].Client, Second);
        var second = await CreatedIdAsync(PlaceAsync(o, n5, 200m));
        await OkAsync(AcceptAsync(Buyers[3].Client, second));
        await OkAsync(CompleteAsync(o, Second));

        // T49: both sides give their feedback on that deal, with opposite answers: deal-feedback,
        // to each giver only.
        await DealFeedbackSupport.GivenAsync(o, n5, wentThrough: true, "up");
        await DealFeedbackSupport.GivenAsync(Buyers[3].Client, n5, wentThrough: false, "down");

        // T61: an edit a check is not sure about holds the main listing, its negotiation and its
        // offers left as they are; then the operator releases it.
        await FieldCheckTestSupport.HoldByEditAsync(host, o, Main, name: ListingName);
        await FieldCheckTestSupport.ReleaseOkAsync(host, Main);

        // Removed: the main listing, closing the warned negotiation.
        await RemoveOkAsync(o, Main);

        // T47: what the owner's assistant learned in the first negotiation waits for the owner's
        // private file: knowledge-waiting, to the owner only.
        await PlatformTestSupport.StoredBotKeyAsync(host, Owner.Sub, "assistant");
        var helper = await ReadAsync(host, db => db.Bots.AsNoTracking().SingleAsync(b => db.Participants.Any(p => p.Id == b.ParticipantId && p.Sub == Owner.Sub)));
        OwnersAssistant = helper.Id;
        await KnowledgeTestSupport.TellAsync(host, await KnowledgeTestSupport.StoreAsync(host, KnowledgeSuggestion.Waits(
            helper.ParticipantId, KnowledgeSubjectKind.Participant, helper.ParticipantId, KnowledgeAudience.Private,
            ListingName + ": it was serviced in May.", helper.Id, n1, DateTimeOffset.UtcNow)));

        // T24: the suspension.
        await SuspensionTestSupport.SuspendAsync(host, Suspended.Sub);
    }

    /// <summary>
    /// Every event of the scenario's listings and their negotiations, the owner's that name only their
    /// participant (T47), and the suspension's, in number order.
    /// </summary>
    public async Task<List<EngineEvent>> EventsAsync(CallbackEnvironment env)
        => (await EventTestSupport.EventsOfListingAsync(env.Host, Main))
            .Concat(await EventTestSupport.EventsOfListingAsync(env.Host, Second))
            .Concat(await KnowledgeTestSupport.EventsNamingOnlyAsync(env.Host, Owner.Sub))
            .Concat(await SuspensionTestSupport.EventsAsync(env.Host, Suspended.Sub))
            .OrderBy(e => e.Sequence)
            .ToList();
}

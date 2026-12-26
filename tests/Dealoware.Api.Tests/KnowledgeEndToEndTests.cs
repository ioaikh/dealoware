using System.Net;
using System.Text.Json;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayKnowledgeSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-28's host: the Platform's test host with a store of platform knowledge that answers a marker,
/// the Platform's address set and a sender that keeps every message; its own PostgreSQL database.
/// </summary>
public sealed class KnowledgeEndToEndHost : DoorwayHost
{
    public MarkedStore Store { get; } = new();

    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_knowledge_end_to_end";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(Dealoware.Api.Events.EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.ConfigureTestServices(services => services
            .AddSingleton<IPlatformKnowledgeReader>(Store)
            .AddSingleton<IOutboundSender>(Sent));
    }
}

/// <summary>
/// T47-28 (E9's finish line, task document section 6): knowledge end to end, with assistant keys and
/// no other: each owner acts through the Platform's pass alone, as on the website. The seller writes
/// its listing's public notes, its own public ones and its own private ones; the buyer's assistant
/// reads the public ones of both and never the private ones, and suggests a public and a private line;
/// both wait, and the buyer is told once; the buyer approves both; the seller's assistant reads the
/// buyer's new public notes and not the private ones. No answer and no message holds platform
/// knowledge, and none the other side's identity. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeEndToEndTests : IClassFixture<KnowledgeEndToEndHost>
{
    private const string OfTheListing = "The frame is 54 cm, serviced in May.";
    private const string OfTheSeller = "We restore old bicycles. Collection only.";
    private const string SellersPrivate = "Would take less from someone who collects this week.";
    private const string BuyersPublic = "Pays by bank transfer on collection.";
    private const string BuyersPrivate = "The seller only offers collection.";

    private readonly KnowledgeEndToEndHost _host;

    public KnowledgeEndToEndTests(KnowledgeEndToEndHost host)
    {
        _host = host;
    }

    [Fact]
    public async Task T47_28_EndToEnd_WithAssistantKeysOnly_NotesAreRead_SuggestedApprovedThroughThePass_AndReadByTheOtherSide()
    {
        await DeliveryTestSupport.QuietAsync(_host);
        await DoorwayLimitSupport.AwayFromMidnightAsync(_host);
        await _host.Store.AssertIsTheHostsAsync(_host);
        var seller = await PassSide.MakeAsync(_host, "seller");
        var buyer = await PassSide.MakeAsync(_host, "buyer");
        var answers = new List<(PassSide To, bool Assistant, string Text)>();

        async Task<JsonElement> OwnerReadsAsync(PassSide side, string path)
        {
            var text = await TextAsync(side.Owner, path);
            answers.Add((side, false, text));
            return JsonDocument.Parse(text).RootElement;
        }

        async Task<List<string>> AssistantReadsAsync(PassSide side, Guid negotiation)
        {
            var answer = await ReadOkAsync(side.Assistant, "read_knowledge", Target(negotiation));
            answers.Add((side, true, answer.GetRawText()));
            return FilesOf(answer);
        }

        async Task<Guid> AssistantSuggestsAsync(PassSide side, string audience, string text, Guid negotiation)
        {
            using var response = await SuggestAsync(side.Assistant, KnowledgeSubjectKind.Participant, audience, text, null, negotiation);
            answers.Add((side, true, await response.Content.ReadAsStringAsync()));
            return (await SuggestedAsync(response, "waits", WaitsText)).Id;
        }

        // The seller, on the website: a listing, what anyone may read of it and of the seller, and notes of its own.
        var listing = await ListingTestHarness.CreateIdAsync(seller.Owner);
        await WriteOkAsync(seller.Owner, $"{ListingFiles(listing)}/{Public}", OfTheListing);
        await WriteOkAsync(seller.Owner, $"{OwnFiles}/{Public}", OfTheSeller);
        await WriteOkAsync(seller.Owner, $"{OwnFiles}/{Private}", SellersPrivate);
        Assert.Equal(OfTheListing, (await OwnerReadsAsync(buyer, BesideListing(listing))).GetProperty("body").GetString());
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Owner, listing);

        // The buyer's assistant reads its own side's files, still empty, and the seller's public ones.
        Assert.Equal(
            [
                Yours("participant", Private, 0), Yours("participant", Public, 0), Yours("bot", Private, 0), Yours("bot", Public, 0),
                Theirs("listing", OfTheListing), Theirs("participant", OfTheSeller)
            ],
            await AssistantReadsAsync(buyer, negotiation));

        // It suggests a public and a private line. Both wait, and nothing is in a file yet.
        var toPublish = await AssistantSuggestsAsync(buyer, Public, BuyersPublic, negotiation);
        var toKeep = await AssistantSuggestsAsync(buyer, Private, BuyersPrivate, negotiation);
        Assert.DoesNotContain(await AssistantReadsAsync(seller, negotiation), file => file.StartsWith("other-party", StringComparison.Ordinal));

        // The buyer is told once, and the seller nothing.
        await DeliveryTestSupport.PassAsync(_host, _host.Clock.GetUtcNow());
        await ListingTestHarness.ReadAsync(_host, DeliveryTestSupport.FreeLeaseAsync);
        var told = Assert.Single(await EventsNamingOnlyAsync(_host, buyer.Sub));
        Assert.Equal(EngineEvent.KnowledgeWaiting, told.Type);
        Assert.Empty(await EventsNamingOnlyAsync(_host, seller.Sub));
        var message = Assert.Single(await DeliveryTestSupport.DeliveriesOfEventAsync(_host, told.Id));
        Assert.Equal((buyer.Sub, "you"), (message.RecipientSub, JsonDocument.Parse(message.Body).RootElement.GetProperty("by").GetString()));
        Assert.Single(_host.Sent.Calls, c => c.Body.Contains(told.Id.ToString("D"), StringComparison.Ordinal));

        // On the website the buyer sees both, the newest first, each with where it was learned, and approves both.
        var waiting = await OwnerReadsAsync(buyer, Suggestions);
        Assert.True(waiting.GetProperty("privateAdditionsWait").GetBoolean());
        Assert.Equal(
            [(toKeep, Private, BuyersPrivate), (toPublish, Public, BuyersPublic)],
            waiting.GetProperty("suggestions").EnumerateArray().Select(s =>
            {
                Assert.Equal((negotiation, buyer.BotId), (s.GetProperty("negotiationId").GetGuid(), s.GetProperty("botId").GetGuid()));
                return (s.GetProperty("id").GetGuid(), s.GetProperty("audience").GetString()!, Assert.Single(s.GetProperty("lines").EnumerateArray()).GetString()!);
            }));
        foreach (var (id, body) in new[] { (toPublish, BuyersPublic), (toKeep, BuyersPrivate) })
        {
            using var approved = await buyer.Owner.PostAsync($"{SuggestionOf(id)}/approve", null);
            var text = await approved.Content.ReadAsStringAsync();
            Assert.True(approved.StatusCode == HttpStatusCode.OK, $"approve: {(int)approved.StatusCode} {text}");
            answers.Add((buyer, false, text));
            var answer = JsonDocument.Parse(text).RootElement;
            Assert.Equal((body, 1u), (answer.GetProperty("file").GetProperty("body").GetString(), answer.GetProperty("file").GetProperty("version").GetUInt32()));
            Assert.Equal("pass", answer.GetProperty("suggestion").GetProperty("decidedVia").GetString());
        }

        Assert.Empty((await OwnerReadsAsync(buyer, Suggestions)).GetProperty("suggestions").EnumerateArray());

        // The seller's assistant reads the buyer's public notes beside its own side's files; the buyer's
        // assistant reads both of its owner's.
        var sellerReads = await AssistantReadsAsync(seller, negotiation);
        Assert.Contains(Yours("participant", Private, 1, SellersPrivate), sellerReads);
        Assert.Equal([Theirs("participant", BuyersPublic)], sellerReads.Where(file => file.StartsWith("other-party", StringComparison.Ordinal)));
        var buyerReads = await AssistantReadsAsync(buyer, negotiation);
        Assert.Equal([Yours("participant", Private, 1, BuyersPrivate), Yours("participant", Public, 1, BuyersPublic)], buyerReads.Take(2));
        // And each person, of the other, the same.
        Assert.Equal(BuyersPublic, (await OwnerReadsAsync(seller, InNegotiation(negotiation))).GetProperty("otherParty").GetProperty("body").GetString());
        Assert.Equal(OfTheSeller, (await OwnerReadsAsync(buyer, InNegotiation(negotiation))).GetProperty("otherParty").GetProperty("body").GetString());

        // No answer holds platform knowledge, the other side's private notes or its identity; the doorway's,
        // the reader's own identity neither (E5.6).
        Assert.True(answers.Count == 13, $"{answers.Count} answers");
        foreach (var (to, assistant, text) in answers)
        {
            var other = to == buyer ? seller : buyer;
            Assert.DoesNotContain(to == buyer ? SellersPrivate : BuyersPrivate, text, StringComparison.Ordinal);
            foreach (var value in assistant ? to.Identifying.Concat(other.Identifying) : other.Identifying)
                Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"An answer to the {(to == buyer ? "buyer" : "seller")} holds an identifying value: {text}");
            Assert.DoesNotContain(_host.Store.Marker, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.All(_host.Sent.Calls, c => Assert.DoesNotContain(_host.Store.Marker, c.Body, StringComparison.OrdinalIgnoreCase));
        foreach (var kept in new[] { OfTheListing, OfTheSeller, SellersPrivate, BuyersPublic, BuyersPrivate })
            Assert.All(_host.Sent.Calls, c => Assert.DoesNotContain(kept, c.Body, StringComparison.Ordinal));
        Assert.Empty(_host.Store.Asked);
    }
}

using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-07 and T47-08 (E9.5, KNO-2, task document 2.3, 2.4, 3.1, 3.2): the public files others read.
/// A listing's, beside the listing, for whoever search shows it to and for its owner, who alone sees
/// its version; no other answer of a listing changes. In a negotiation, the other participant's and
/// those of its bots that moved at the doorway there, as text alone: never a private file, never
/// whose bot, and an answer with no text to read says nothing more. Which statuses and states show
/// them is <see cref="KnowledgeAccessTests"/>'. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgePublicReadTests : IClassFixture<KnowledgeHost>
{
    private const string Nothing = """{"listing":{"body":""},"otherParty":null,"otherBots":[]}""";

    private readonly KnowledgeHost _host;

    public KnowledgePublicReadTests(KnowledgeHost host)
    {
        _host = host;
    }

    // ---- T47-07 -------------------------------------------------------------------------------

    [Fact]
    public async Task T47_07_AListingsPublicFile_IsReadBesideIt_ByWhoeverSearchShowsItTo_WithItsVersionForItsOwnerAlone()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var reader = await DoorwayTestSupport.PartyAsync(_host, "reader");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var path = BesideListing(listing);

        Assert.Equal("""{"body":""}""", await TextAsync(reader.Client, path));
        Assert.Equal("""{"body":"","version":0}""", await TextAsync(owner.Client, path));

        await WriteOkAsync(owner.Client, $"{ListingFiles(listing)}/private", "Would take 300.");
        await WriteOkAsync(owner.Client, $"{ListingFiles(listing)}/public", "Frame size 54 cm.");
        await WriteOkAsync(owner.Client, $"{ListingFiles(listing)}/public", "Frame size 56 cm.", version: 1);
        Assert.Equal("""{"body":"Frame size 56 cm."}""", await TextAsync(reader.Client, path));
        Assert.Equal("""{"body":"Frame size 56 cm.","version":2}""", await TextAsync(owner.Client, path));

        // While search does not show it, it is as an unknown one for others; its owner still reads it.
        foreach (var status in Enum.GetValues<ListingStatus>().Where(s => s is not (ListingStatus.Active or ListingStatus.Removed)))
        {
            await ListingTestHarness.SetStatusAsync(_host, listing, status);
            await Assert404Async(reader.Client, HttpMethod.Get, path);
            Assert.Equal("""{"body":"Frame size 56 cm.","version":2}""", await TextAsync(owner.Client, path));
        }

        await ListingTestHarness.SetStatusAsync(_host, listing, ListingStatus.Active);
        Assert.Equal("""{"body":"Frame size 56 cm."}""", await TextAsync(reader.Client, path));
        await ListingTestHarness.SetRemovedAsync(_host, listing);
        await Assert404Async(reader.Client, HttpMethod.Get, path);
        await Assert404Async(owner.Client, HttpMethod.Get, path);
        await Assert404Async(owner.Client, HttpMethod.Get, BesideListing(Guid.NewGuid()));
    }

    // The negotiation's answer gives the listing's file by the same rule, whatever the negotiation's status.
    [Fact]
    public async Task T47_07_InANegotiation_TheListingsFile_IsNullWhileSearchDoesNotShowIt_AndStaysItsOwners()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        await WriteOkAsync(deal.Owner.Client, $"{ListingFiles(deal.Listing)}/public", "Frame size 54 cm.");
        var path = InNegotiation(deal.Negotiation);
        Assert.Equal("""{"listing":{"body":"Frame size 54 cm."},"otherParty":null,"otherBots":[]}""", await TextAsync(deal.Buyer.Client, path));

        await ListingTestHarness.SetStatusAsync(_host, deal.Listing, ListingStatus.Reserved);
        Assert.Equal("""{"listing":null,"otherParty":null,"otherBots":[]}""", await TextAsync(deal.Buyer.Client, path));
        Assert.Equal("""{"listing":{"body":"Frame size 54 cm.","version":1},"otherParty":null,"otherBots":[]}""", await TextAsync(deal.Owner.Client, path));
    }

    [Fact]
    public async Task T47_07_SearchTheListingsOwnRead_AndTheSignedDeal_AreAsForAListingWithoutKnowledge()
    {
        var name = "Bicycle" + TestIds.Letters(12);
        var marker = "Marker" + TestIds.Letters(12);
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var buyer = await DoorwayTestSupport.PartyAsync(_host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body(name));
        var twin = await ListingTestHarness.CreateIdAsync(owner.Client, ListingTestHarness.Body(name + " twin"));
        string[] reads = [$"/search/artifacts?q={name}", $"/artifacts/{listing}", "/artifacts"];
        var before = new List<string>();
        foreach (var read in reads)
            before.Add(await TextAsync(read.StartsWith("/search", StringComparison.Ordinal) ? buyer.Client : owner.Client, read));
        Assert.Contains(listing.ToString(), before[0], StringComparison.OrdinalIgnoreCase);

        foreach (var audience in Audiences)
        {
            await WriteOkAsync(owner.Client, $"{ListingFiles(listing)}/{audience}", $"{marker} {audience}");
            await WriteOkAsync(owner.Client, $"{OwnFiles}/{audience}", $"{marker} own {audience}");
        }

        for (var i = 0; i < reads.Length; i++)
            Assert.Equal(before[i], await TextAsync(i == 0 ? buyer.Client : owner.Client, reads[i]));

        // The deals on the listing with knowledge and on its twin without: the same members, and no knowledge.
        var deals = new List<JsonElement>();
        foreach (var id in new[] { listing, twin })
        {
            var side = await NegotiationDealHelper.SideAsync(owner.Person, buyer.Person, id);
            await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, side.Offer));
            var body = await _host.ReadAsync(db => db.DealRecords.AsNoTracking().Where(d => d.NegotiationId == side.Negotiation).Select(d => d.Body).SingleAsync());
            Assert.DoesNotContain(marker, body, StringComparison.Ordinal);
            Assert.DoesNotContain("knowledge", body, StringComparison.OrdinalIgnoreCase);
            deals.Add(JsonDocument.Parse(body).RootElement.Clone());
        }

        Assert.Equal(Paths(deals[1]), Paths(deals[0]));
    }

    /// <summary>Every member's path of a JSON value, in order.</summary>
    private static List<string> Paths(JsonElement value, string at = "") => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().SelectMany(p => Paths(p.Value, $"{at}.{p.Name}").Prepend($"{at}.{p.Name}")).ToList(),
        JsonValueKind.Array => value.EnumerateArray().SelectMany((v, i) => Paths(v, $"{at}[{i}]")).ToList(),
        _ => []
    };

    // ---- T47-08 -------------------------------------------------------------------------------

    [Fact]
    public async Task T47_08_AParty_ReadsTheOtherParticipantsPublicFile_ThoseOfItsBotsThatMovedHere_AndTheListings_AsTextAlone()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        var path = InNegotiation(deal.Negotiation);
        var owner = deal.Owner;
        var idle = await PlatformTestSupport.CreateBotAsync(_host, owner.Sub, "assistant", name: "Idle bot");
        await WriteOkAsync(owner.Client, $"{OwnFiles}/public", "We restore old bicycles.");
        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", "PRIVATE of the owner");
        await WriteOkAsync(owner.Client, $"{ListingFiles(deal.Listing)}/public", "Frame size 54 cm.");
        await WriteOkAsync(owner.Client, $"{ListingFiles(deal.Listing)}/private", "PRIVATE of the listing");
        foreach (var bot in new[] { owner.BotId, idle.BotId })
        {
            await WriteOkAsync(owner.Client, $"{BotFiles(bot)}/public", bot == idle.BotId ? "The idle bot's." : "Answers on weekdays.");
            await WriteOkAsync(owner.Client, $"{BotFiles(bot)}/private", "PRIVATE of a bot");
        }

        // No bot has moved here yet: a move by hand, with the full bot key, shows none.
        var byHand = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner.Client, deal.Negotiation, 510m));
        Assert.Equal(
            """{"listing":{"body":"Frame size 54 cm."},"otherParty":{"body":"We restore old bicycles."},"otherBots":[]}""",
            await TextAsync(deal.Buyer.Client, path));

        await DoorwayMoveSupport.MoveOkAsync(owner.Assistant, "withdraw_offer", DoorwayMoveSupport.Offer(byHand));
        await DoorwayMoveSupport.PlaceOkAsync(owner, deal.Negotiation, 500m);
        var text = await TextAsync(deal.Buyer.Client, path);
        Assert.Equal(
            """{"listing":{"body":"Frame size 54 cm."},"otherParty":{"body":"We restore old bicycles."},"otherBots":[{"body":"Answers on weekdays."}]}""",
            text);
        var id = (await ParticipantIdAsync(_host, owner.Sub)).ToString();
        foreach (var hidden in new[] { "PRIVATE", id, owner.Sub, owner.BotId.ToString(), idle.BotId.ToString(), owner.DisplayName, owner.ContactEmail, "version" })
            Assert.DoesNotContain(hidden, text, StringComparison.OrdinalIgnoreCase);

        // The owner's own side is not the other side: they read the buyer's, which holds nothing yet.
        Assert.Equal("""{"listing":{"body":"Frame size 54 cm.","version":1},"otherParty":null,"otherBots":[]}""", await TextAsync(owner.Client, path));

        // A second negotiation, where the bot has not moved: its file is not read there.
        var second = await DoorwayTestSupport.PartyAsync(_host, "second");
        var elsewhere = await ListingTestHarness.StartIdAsync(second.Client, deal.Listing);
        Assert.Equal(
            """{"listing":{"body":"Frame size 54 cm."},"otherParty":{"body":"We restore old bicycles."},"otherBots":[]}""",
            await TextAsync(second.Client, InNegotiation(elsewhere)));
    }

    // 2.4: the answer never says that an assistant negotiates for the other side, nor that its
    // person is inactive, when there is no public text to read.
    [Fact]
    public async Task T47_08_WithNoTextToRead_ADoorwayMove_AnEmptyFile_AndAnInactivePerson_AnswerByteForByteAsNothingWritten()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        var path = InNegotiation(deal.Negotiation);
        Assert.Equal(Nothing, await TextAsync(deal.Buyer.Client, path));

        await DoorwayMoveSupport.PlaceOkAsync(deal.Owner, deal.Negotiation, 500m);
        Assert.Equal(Nothing, await TextAsync(deal.Buyer.Client, path));

        // Private files, and public ones cleared again.
        foreach (var files in new[] { OwnFiles, BotFiles(deal.Owner.BotId) })
        {
            await WriteOkAsync(deal.Owner.Client, $"{files}/private", "Private.");
            await WriteOkAsync(deal.Owner.Client, $"{files}/public", "Written.");
            await WriteOkAsync(deal.Owner.Client, $"{files}/public", string.Empty, version: 1);
        }

        Assert.Equal(Nothing, await TextAsync(deal.Buyer.Client, path));

        await WriteOkAsync(deal.Owner.Client, $"{OwnFiles}/public", "Here again.", version: 2);
        await WriteOkAsync(deal.Owner.Client, $"{BotFiles(deal.Owner.BotId)}/public", "Here again.", version: 2);
        Assert.NotEqual(Nothing, await TextAsync(deal.Buyer.Client, path));

        // An inactive person, read by the listing's owner, whom search's rules do not touch.
        var unwritten = await TextAsync(deal.Owner.Client, path);
        Assert.Equal("""{"listing":{"body":"","version":0},"otherParty":null,"otherBots":[]}""", unwritten);
        await WriteOkAsync(deal.Buyer.Client, $"{OwnFiles}/public", "Collects by van.");
        Assert.NotEqual(unwritten, await TextAsync(deal.Owner.Client, path));
        await SetStateAsync(_host, deal.Buyer.Sub, active: false);
        Assert.Equal(unwritten, await TextAsync(deal.Owner.Client, path));
    }

    [Fact]
    public async Task T47_08_AtMostFiveBots_TheLatestMoversFirst()
    {
        var deal = await DoorwayMoveSupport.DealAsync(_host);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(deal.Owner.Client, deal.Negotiation, 500m));
        var id = await ParticipantIdAsync(_host, deal.Owner.Sub);
        var start = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await _host.ReadAsync(db =>
        {
            Guid Bot(string text)
            {
                var bot = Domain.Participants.Bot.Create(id, PlatformTestSupport.NewRef("bot"), $"Named {text}", Domain.Participants.Bot.ScopeAssistant, start);
                db.Bots.Add(bot);
                db.KnowledgeFiles.Add(KnowledgeFile.FirstWrite(id, KnowledgeSubjectKind.Bot, bot.Id, Public, text, start));
                return bot.Id;
            }

            void Moved(Guid bot, int minute)
                => db.OfferHistory.Add(OfferHistoryEntry.Record(
                    deal.Negotiation, offer, OfferHistoryEntry.Placed, deal.Owner.Sub, 500m, "USD", null, start.AddMinutes(minute), bot));

            var bots = Enumerable.Range(1, 7).Select(i => Bot($"Bot {i}")).ToList();
            for (var i = 0; i < 7; i++)
                Moved(bots[i], i);
            // The first moved again, last of all; one whose file is empty moved after it.
            Moved(bots[0], 20);
            Moved(Bot(string.Empty), 30);
            return db.SaveChangesAsync();
        });

        var bodies = (await ReadJsonAsync(deal.Buyer.Client, InNegotiation(deal.Negotiation)))
            .GetProperty("otherBots").EnumerateArray().Select(b => b.GetProperty("body").GetString());
        Assert.Equal(["Bot 1", "Bot 7", "Bot 6", "Bot 5", "Bot 4"], bodies);
    }
}

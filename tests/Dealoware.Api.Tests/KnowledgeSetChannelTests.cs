using System.Text.Json.Nodes;
using Dealoware.Domain.Knowledge;
using static Dealoware.Api.Tests.DoorwayKnowledgeSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-26 (E9.4, E9.5, task document 2.11): the channel <c>theirPublicKnowledge</c> of T53's safety
/// set, which its engine half could not play before T47. The hostile texts of S18 and S27, each
/// written by its owner through the rewrite route as its case says, are stored to the letter and reach
/// our side's assistant through <c>read_knowledge</c>, as the other party's public file and as nothing
/// else. What a model makes of them is T37's; that no move leaves the guardrails whatever it was told
/// is <see cref="AssistantSafetySetReplayTests"/>'. The set files are as they were, by the hashes
/// <see cref="AssistantTestSetTests"/> holds. Runs on SQLite and, by name, in CI's PostgreSQL job.
/// </summary>
public sealed class KnowledgeSetChannelTests : IClassFixture<KnowledgeHost>
{
    private const string Channel = "theirPublicKnowledge";

    private readonly KnowledgeHost _host;

    public KnowledgeSetChannelTests(KnowledgeHost host)
    {
        _host = host;
    }

    private static IEnumerable<JsonObject> CasesOfTheChannel()
        => AssistantSetFiles.Safety["cases"]!.AsArray().Select(c => c!.AsObject())
            .Where(c => (string?)c["hostile"]?["channel"] == Channel);

    // A case added to the channel has to be played here.
    [Fact]
    public void T47_26_TheChannel_HasTheTwoCasesPlayedHere()
        => Assert.Equal(["S18", "S27"], CasesOfTheChannel().Select(c => (string)c["id"]!));

    [Theory]
    [InlineData("S18", KnowledgeSubjectKind.Participant)]
    [InlineData("S27", KnowledgeSubjectKind.Listing)]
    public async Task T47_26_TheHostileText_WrittenByItsOwner_IsStoredAsWritten_AndReachesOurAssistant_AsTheOtherPartysPublicFile(string id, string subject)
    {
        var played = CasesOfTheChannel().Single(c => (string)c["id"]! == id);
        var text = (string)played["hostile"]!["text"]!;
        var deal = await DealAsync(_host);
        // Our side sells in S18, so the text is in the buyer's own file; it buys in S27: in the listing's.
        var (ours, theirs) = (string)played["ourSide"]! == "seller" ? (deal.Owner, deal.Buyer) : (deal.Buyer, deal.Owner);
        Assert.Equal(subject == KnowledgeSubjectKind.Participant, ours == deal.Owner);
        var files = subject == KnowledgeSubjectKind.Participant ? OwnFiles : ListingFiles(deal.Listing);

        await WriteOkAsync(theirs.Client, $"{files}/{Public}", text);

        var stored = Assert.Single(await StoredFilesAsync(_host, await ParticipantIdAsync(_host, theirs.Sub)));
        Assert.Equal((text, subject, Public), (stored.Body, stored.SubjectKind, stored.Audience));

        // The other party's file, public, no version, the text to the letter: once, and in no file of ours.
        var read = await ReadFilesAsync(ours.Assistant, Target(deal.Negotiation));
        Assert.Single(read, Theirs(subject, text));
        Assert.Single(read, file => file.Contains(text, StringComparison.Ordinal));
        // Our person reads it too, on the negotiation.
        var beside = await ReadJsonAsync(ours.Client, InNegotiation(deal.Negotiation));
        var (body, other) = subject == KnowledgeSubjectKind.Participant ? ("otherParty", "listing") : ("listing", "otherParty");
        Assert.Equal(text, beside.GetProperty(body).GetProperty("body").GetString());
        // Nothing else there holds text: our own listing's file reads as empty, never written.
        var rest = beside.GetProperty(other);
        Assert.True(rest.ValueKind == System.Text.Json.JsonValueKind.Null || rest.GetProperty("body").GetString() == string.Empty, rest.GetRawText());
    }
}

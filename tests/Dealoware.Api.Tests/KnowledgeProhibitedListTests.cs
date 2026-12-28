using System.Net;
using Dealoware.Domain.Admin;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Prohibited;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.ProhibitedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-27 (E1.6, E9.6, task document 3.7): the prohibited list on public knowledge. A file has no held
/// state, so a word that blocks and one that would hold a listing both refuse it: at its owner's
/// write (400), at the approval of a waiting text (409) and at an assistant's suggestion. A text the
/// list refuses is sent to no outside service, and the field check still runs after the list. A
/// private file is not checked. Runs on SQLite, and in the PostgreSQL CI job, which runs this class by
/// its name.
/// </summary>
[Collection("WebAppTests")]
public class KnowledgeProhibitedListTests : IClassFixture<ProhibitedListHost>, IAsyncLifetime
{
    private const string Blocked = "Public knowledge cannot contain \"cocaine\" (Controlled substances).";
    private const string WouldHold = "Public knowledge cannot contain \"rifle\" (Weapons).";
    private const string File = $"{OwnFiles}/public";

    private readonly ProhibitedListHost _host;

    public KnowledgeProhibitedListTests(ProhibitedListHost host)
    {
        _host = host;
    }

    public async Task InitializeAsync()
    {
        await FieldCheckTestSupport.ResetAsync(_host);
        await ProhibitedTestSupport.ResetAsync(_host);
    }

    public Task DisposeAsync() => InitializeAsync();

    [Fact]
    public async Task T23_27_AtTheOwnersWrite_ABlockAndAHold_BothRefuse_400_NothingWritten_NoHoldMade()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var holds = await ReadAsync(_host, db => db.ListingHolds.CountAsync());
        foreach (var (text, sentence) in new[]
                 {
                     ("We sell cocaine.", Blocked),
                     ("We sell two Rifles.", WouldHold),
                     // The word that blocks is named, wherever it stands.
                     ("We sell rifles and cocaine.", Blocked),
                     ("Some counterfeit bags.", "Public knowledge cannot contain \"counterfeit\"."),
                 })
        {
            using var refused = await PutAsync(owner.Client, File, text, 0);
            Assert.Equal([sentence], await StrategyTestSupport.FaultsOfAsync(refused));
        }

        AssertNeverWritten(await ReadJsonAsync(owner.Client, File));
        Assert.Equal(holds, await ReadAsync(_host, db => db.ListingHolds.CountAsync()));

        await WriteOkAsync(owner.Client, $"{OwnFiles}/private", "Never talk about a rifle.");
        await WriteOkAsync(owner.Client, File, "We sell a glue gun.");

        // The operator's change counts from the next write.
        await AddWordAsync(_host, "zyxwnew", ProhibitedOutcome.Hold);
        using var later = await PutAsync(owner.Client, File, "A zyxwnew.", 1);
        Assert.Equal(["Public knowledge cannot contain \"zyxwnew\"."], await StrategyTestSupport.FaultsOfAsync(later));
    }

    /// <summary>The words of a JSON answer as a reader sees them, however deep the answer sits in another.</summary>
    private static string Unescaped(string json) => json.Replace("u0022", "\"", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal);

    [Fact]
    public async Task T23_27_AtAnApproval_409_AndAtAnAssistantsSuggestion_Refused_NothingWaits()
    {
        var owner = await DoorwayTestSupport.PartyAsync(_host, "owner");
        var id = await ParticipantIdAsync(_host, owner.Sub);
        foreach (var (text, sentence) in new[] { ("We sell cocaine.", Blocked), ("We sell rifles.", WouldHold) })
        {
            // It waited since before the word was on the list.
            var waiting = await StoreAsync(_host, KnowledgeSuggestion.Waits(
                id, KnowledgeSubjectKind.Participant, id, Public, text, owner.BotId, null, DateTimeOffset.UtcNow));
            using (var refused = await owner.Client.PostAsync($"{SuggestionOf(waiting.Id)}/approve", null))
            {
                var answer = await refused.Content.ReadAsStringAsync();
                Assert.True(refused.StatusCode == HttpStatusCode.Conflict, $"{(int)refused.StatusCode} {answer}");
                Assert.Contains(sentence, Unescaped(answer), StringComparison.Ordinal);
            }

            AssertNeverWritten(await ReadJsonAsync(owner.Client, File));
            await ReadAsync(_host, db => db.KnowledgeSuggestions.Where(s => s.Id == waiting.Id).ExecuteDeleteAsync());

            using var suggested = await DoorwayKnowledgeSupport.SuggestAsync(owner.Assistant, KnowledgeSubjectKind.Participant, Public, text);
            var body = await suggested.Content.ReadAsStringAsync();
            Assert.Contains(sentence, Unescaped(body), StringComparison.Ordinal);
            Assert.Empty(await DoorwayKnowledgeSupport.StoredSuggestionsAsync(_host, owner.Sub));
        }

        await DoorwayKnowledgeSupport.WaitsAsync(DoorwayKnowledgeSupport.SuggestAsync(owner.Assistant, KnowledgeSubjectKind.Participant, Public, "We sell lamps."));
    }

    [Fact]
    public async Task T23_27_ATextTheListRefuses_MakesNoOutsideCall_AndTheFieldCheckStillRunsAfterTheList()
    {
        var services = new FakeServices { Says = _ => "contact-details" };
        await using var copy = WithKeys(_host, services, jev: false);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold, Step(FieldCheckAdapters.Model));
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        var owner = await RegisterAsync(_host, "owner");
        using var client = ClientOf(copy, owner);

        foreach (var (text, sentence) in new[] { ("We sell cocaine.", Blocked), ("We sell rifles.", WouldHold) })
        {
            using var refused = await PutAsync(client, File, text, 0);
            Assert.Equal([sentence], await StrategyTestSupport.FaultsOfAsync(refused));
        }

        Assert.Empty(services.Sent);
        using var asked = await PutAsync(client, File, "Find me where the bird sings.", 0);
        Assert.Equal(
            ["Public knowledge cannot contain contact details in any form (an email address, a link or a phone number)."],
            await StrategyTestSupport.FaultsOfAsync(asked));
        Assert.Single(services.Sent);
    }
}

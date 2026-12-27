using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Knowledge;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using static Dealoware.Api.Tests.DoorwayKnowledgeSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-21, the assistant's additions at once (task document 2.13): an addition that meets another
/// write of the file, an approval among them, is 503 with <c>Retry-After: 1</c>, stores nothing and
/// is made by trying again; a rewrite that meets an addition is the stale file's 409, an approval the
/// engine's own, its suggestion waiting on; two calls with one request key are one
/// addition and one answer. Never a 500, and the file and its history are those of the writes made.
/// "Private additions wait" is turned off through the console, so these tests have a PostgreSQL
/// database of their own.
/// </summary>
public partial class KnowledgeRacePostgresTests : IClassFixture<DoorwayKnowledgeRaceHost>
{
    private readonly DoorwayKnowledgeRaceHost _additions;

    private static Task<HttpResponseMessage> AddAsync(HttpClient assistant, string line)
        => SuggestAsync(assistant, KnowledgeSubjectKind.Participant, Private, line);

    /// <summary>The engine on the additions' database, with <paramref name="afterWrite"/> run once, inside the first such request's transaction.</summary>
    private WebApplicationFactory<Program> Holding(Func<HttpContext, bool> which, Func<Task> afterWrite)
        => NegotiationDealHelper.WithEngineWriteHooks(_additions, which, afterWrite: afterWrite);

    private static bool AtTheDoorway(HttpContext context) => NegotiationDealHelper.PostEndingWith("/assistant/invoke")(context);

    /// <summary>2.13, 3.4: the addition that lost: 503, <c>Retry-After: 1</c>, its one member.</summary>
    private static async Task AssertTryAgainAsync(HttpResponseMessage response)
    {
        await DoorwayTestSupport.AssertErrorAsync(response, HttpStatusCode.ServiceUnavailable, "Try again shortly.");
        Assert.Equal(1, (int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds);
    }

    // As two rewrites: from version 0 the second waits on the index, from version 1 on the row.
    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TwoAdditionsAreTheFirstWrite_TheSecondWaits_Then503_AndIsMadeByTryingAgain() => TwoAdditionsAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TwoAdditionsToAWrittenFile_TheSecondWaits_Then503_AndIsMadeByTryingAgain() => TwoAdditionsAsync(1);

    private Task TwoAdditionsAsync(uint version) => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        if (version == 1)
            await WriteOkAsync(party.Client, File, "Before.");
        Task<HttpResponseMessage>? second = null;
        await using var host = Holding(AtTheDoorway, async () =>
        {
            second = AddAsync(party.Assistant, "The second.");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(second.IsCompleted);
        });
        using var assistant = AssistantOf(host, party);

        await AddedAsync(AddAsync(assistant, "The first."));

        Assert.NotNull(second);
        using (var waited = await second)
            await AssertTryAgainAsync(waited);
        List<string> writes = version == 1 ? ["Before.", "The first."] : ["The first."];
        await AssertIsWhatWasMadeAsync(party, writes, additions: ["The first."]);

        await AddedAsync(AddAsync(party.Assistant, "The second."));
        await AssertIsWhatWasMadeAsync(party, [.. writes, "The second."], additions: ["The first.", "The second."]);
    });

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnAdditionHoldsTheRow_TheOwnersRewriteWaits_Then409() => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        await WriteOkAsync(party.Client, File, "Before.");
        Task<HttpResponseMessage>? rewrite = null;
        await using var host = Holding(AtTheDoorway, async () =>
        {
            rewrite = PutAsync(party.Client, File, "Rewritten.", 1);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(rewrite.IsCompleted);
        });
        using var assistant = AssistantOf(host, party);

        await AddedAsync(AddAsync(assistant, "Added."));

        Assert.NotNull(rewrite);
        using (var waited = await rewrite)
            await AssertChangedAsync(waited, 2);
        await AssertIsWhatWasMadeAsync(party, ["Before.", "Added."], additions: ["Added."]);
    });

    // What the owner took out stays out: the addition is made again, after the body as rewritten.
    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TheOwnersRewriteHoldsTheRow_AnAdditionWaits_Then503() => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        await WriteOkAsync(party.Client, File, "Before.");
        Task<HttpResponseMessage>? addition = null;
        await using var host = Holding(context => HttpMethods.IsPut(context.Request.Method), async () =>
        {
            addition = AddAsync(party.Assistant, "Added.");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(addition.IsCompleted);
        });
        using var owner = ListingTestHarness.ClientOf(host, party.Person);

        await WriteOkAsync(owner, File, "Rewritten.", 1);

        Assert.NotNull(addition);
        using (var waited = await addition)
            await AssertTryAgainAsync(waited);
        Assert.Empty(await StoredSuggestionsAsync(_additions, party.Sub));

        await AddedAsync(AddAsync(party.Assistant, "Added."));
        var file = Assert.Single(await StoredFilesAsync(_additions, await ParticipantIdAsync(_additions, party.Sub)));
        Assert.Equal(("Rewritten.\nAdded.", 3u), (file.Body, file.Version));
        Assert.Equal(["Before.", "Rewritten.", "Rewritten.\nAdded."], (await StoredHistoryAsync(_additions, file.Id)).Select(r => r.Body));
    });

    // An approval and an addition for one file, in both orders. As above: version 0 meets on the index, version 1 on the row.
    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnApprovalFirstWritesTheFile_AnAdditionWaits_Then503() => AnApprovalThenAnAdditionAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnApprovalHoldsTheRow_AnAdditionWaits_Then503() => AnApprovalThenAnAdditionAsync(1);

    private Task AnApprovalThenAnAdditionAsync(uint version) => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var (party, one, writes) = await SuggestedToAsync(version);
        Task<HttpResponseMessage>? addition = null;
        await using var host = Holding(NegotiationDealHelper.PostEndingWith("/approve"), async () =>
        {
            addition = AddAsync(party.Assistant, "Added.");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(addition.IsCompleted);
        });
        using var owner = ListingTestHarness.ClientOf(host, party.Person);

        using (var approved = await ApproveAsync(owner, one))
            await StrategyTestSupport.JsonOfAsync(approved, HttpStatusCode.OK);

        Assert.NotNull(addition);
        using (var waited = await addition)
            await AssertTryAgainAsync(waited);
        writes.Add("The one.");
        await AssertIsWhatWasMadeAsync(party, writes, one, KnowledgeSuggestion.Approved, additions: []);

        await AddedAsync(AddAsync(party.Assistant, "Added."));
        writes.Add("Added.");
        await AssertIsWhatWasMadeAsync(party, writes, one, KnowledgeSuggestion.Approved, additions: ["Added."]);
    });

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnAdditionFirstWritesTheFile_AnApprovalWaits_Then409_AndItsSuggestionStillWaits() => AnAdditionThenAnApprovalAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnAdditionHoldsTheRow_AnApprovalWaits_Then409_AndItsSuggestionStillWaits() => AnAdditionThenAnApprovalAsync(1);

    private Task AnAdditionThenAnApprovalAsync(uint version) => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var (party, one, writes) = await SuggestedToAsync(version);
        Task<HttpResponseMessage>? approval = null;
        await using var host = Holding(AtTheDoorway, async () =>
        {
            approval = ApproveAsync(party.Client, one);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(approval.IsCompleted);
        });
        using var assistant = AssistantOf(host, party);

        await AddedAsync(AddAsync(assistant, "Added."));

        Assert.NotNull(approval);
        using (var waited = await approval)
            await StrategyTestSupport.AssertErrorAsync(waited, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        writes.Add("Added.");
        await AssertIsWhatWasMadeAsync(party, writes, one, KnowledgeSuggestion.Waiting, additions: ["Added."]);

        // Approved again its lines go after what was added.
        using (var again = await ApproveAsync(party.Client, one))
            await StrategyTestSupport.JsonOfAsync(again, HttpStatusCode.OK);
        writes.Add("The one.");
        await AssertIsWhatWasMadeAsync(party, writes, one, KnowledgeSuggestion.Approved, additions: ["Added."]);
    });

    /// <summary>A party with one suggestion that waits for its file, itself written once before when <paramref name="version"/> is 1; the texts written so far.</summary>
    private async Task<(DoorwayParty Party, KnowledgeSuggestion One, List<string> Writes)> SuggestedToAsync(uint version)
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        if (version == 1)
            await WriteOkAsync(party.Client, File, "Before.");
        var one = await StoreAsync(_additions, Waits(await ParticipantIdAsync(_additions, party.Sub), "The one."));
        return (party, one, version == 1 ? ["Before."] : []);
    }

    /// <summary>The file as below, with <paramref name="one"/> beside the additions: its status, and one revision of it once it is approved.</summary>
    private async Task AssertIsWhatWasMadeAsync(
        DoorwayParty party, IReadOnlyList<string> lines, KnowledgeSuggestion one, string status, IReadOnlyList<string> additions)
    {
        var stored = await StoredSuggestionAsync(_additions, one.Id);
        Assert.Equal((status, status == KnowledgeSuggestion.Waiting ? 0u : 1u), (stored.Status, stored.Version));
        var file = await AssertIsWhatWasMadeAsync(party, lines, additions, but: one.Id);
        Assert.Equal(
            status == KnowledgeSuggestion.Waiting ? 0 : 1,
            (await StoredHistoryAsync(_additions, file.Id)).Count(r => r.Source == KnowledgeRevision.SourceSuggestion && r.SuggestionId == one.Id));
    }

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TwoAdditionsWithOneKey_AreOne_AndBothAnswerIt() => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        var key = Guid.NewGuid().ToString("N");
        Task<HttpResponseMessage> KeyedAdditionAsync(HttpClient assistant)
            => KeyedAsync(assistant, key, "suggest_knowledge", Suggestion(KnowledgeSubjectKind.Participant, Private, "Added."));
        Task<HttpResponseMessage>? twin = null;
        await using var host = Holding(AtTheDoorway, async () =>
        {
            twin = KeyedAdditionAsync(party.Assistant);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_additions);
            Assert.False(twin.IsCompleted);
        });
        using var assistant = AssistantOf(host, party);

        var first = await AddedAsync(KeyedAdditionAsync(assistant));

        Assert.NotNull(twin);
        Assert.Equal(first, await AddedAsync(twin));
        await AssertIsWhatWasMadeAsync(party, ["Added."], additions: ["Added."]);
        Assert.Equal(1, await ReceiptCountAsync(_additions, party.Sub));
    });

    [PostgresOnlyFact]
    public Task T47_21_TwoAdditionsTogether_EachMadeOr503_FromTheFirstWriteOn() => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        var made = new List<string>();
        for (var round = 0; round < Rounds; round++)
        {
            string[] lines = [$"One, in round {round}.", $"Other, in round {round}."];
            var answers = await Task.WhenAll(lines.Select(line => AddAsync(party.Assistant, line)));
            var won = await MadeAsync(answers);
            Assert.Contains(true, won);
            // Which of two that were made came first, the file says.
            var body = (await ReadJsonAsync(party.Client, File)).GetProperty("body").GetString()!;
            made.AddRange(lines.Where((_, i) => won[i]).OrderBy(line => body.IndexOf(line, StringComparison.Ordinal)));
            await AssertIsWhatWasMadeAsync(party, made, additions: made);
        }
    });

    [PostgresOnlyFact]
    public Task T47_21_AnAdditionAndTheOwnersRewriteTogether_EachMadeOrToldSo_FromTheFirstWriteOn() => WithAdditionsAtOnceAsync(_additions, async () =>
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        var id = await ParticipantIdAsync(_additions, party.Sub);
        var (body, version, added) = (string.Empty, 0u, 0);
        for (var round = 0; round < Rounds; round++)
        {
            var (line, text) = ($"Added in round {round}.", $"Rewritten in round {round}.");
            var answers = await Task.WhenAll(AddAsync(party.Assistant, line), PutAsync(party.Client, File, text, version));
            using (var rewrite = answers[1])
            {
                var addition = (await MadeAsync([answers[0]]))[0];
                if (rewrite.StatusCode == HttpStatusCode.OK)
                {
                    // The rewrite names the version it read, so it can only be the first of the two.
                    (body, version) = addition ? (text + "\n" + line, version + 2) : (text, version + 1);
                }
                else
                {
                    Assert.True(addition, "Neither was made.");
                    (body, version) = (KnowledgeSuggestion.Join(body, line), version + 1);
                    await AssertChangedAsync(rewrite, version);
                }

                added += addition ? 1 : 0;
            }

            var file = Assert.Single(await StoredFilesAsync(_additions, id));
            Assert.Equal((body, version), (file.Body, file.Version));
            var history = await StoredHistoryAsync(_additions, file.Id);
            Assert.Equal(Enumerable.Range(1, (int)version).Select(v => (uint)v), history.Select(r => r.Version));
            Assert.Equal(body, history[^1].Body);
            Assert.Equal(added, history.Count(r => r.Source == KnowledgeRevision.SourceAssistant));
            Assert.Equal(added, (await StoredSuggestionsAsync(_additions, party.Sub)).Count);
        }
    });

    // The cap bounds growth, not an exact number: both may be taken, and neither is a 500.
    [PostgresOnlyFact]
    public async Task T47_21_TwoSuggestionsTogether_WhenFortyNineWait_FiftyOrFiftyOneWait()
    {
        var party = await DoorwayTestSupport.PartyAsync(_additions, "knowledge-race");
        var id = await ParticipantIdAsync(_additions, party.Sub);
        await ListingTestHarness.ReadAsync(_additions, db =>
        {
            for (var i = 0; i < 49; i++)
                db.KnowledgeSuggestions.Add(KnowledgeSuggestion.Waits(id, KnowledgeSubjectKind.Participant, id, Private, $"Line {i}.", party.BotId, null, DateTimeOffset.UtcNow));
            return db.SaveChangesAsync();
        });

        var answers = await Task.WhenAll(AddAsync(party.Assistant, "One more."), AddAsync(party.Assistant, "Another."));
        var taken = 0;
        foreach (var answer in answers)
        {
            if (answer.StatusCode == HttpStatusCode.OK)
            {
                taken++;
                await WaitsAsync(Task.FromResult(answer));
            }
            else
            {
                await AssertRefusedAsync(Task.FromResult(answer), "suggestionsFull", "Too many suggestions already wait for your owner on this file.");
            }
        }

        Assert.InRange(taken, 1, 2);
        Assert.Equal(49 + taken, (await StoredSuggestionsAsync(_additions, party.Sub)).Count(s => s.Status == KnowledgeSuggestion.Waiting));
    }

    /// <summary>Each answer an addition made, or the 503 of one that lost; which of them were made.</summary>
    private static async Task<bool[]> MadeAsync(HttpResponseMessage[] answers)
    {
        var made = new bool[answers.Length];
        for (var i = 0; i < answers.Length; i++)
        {
            made[i] = answers[i].StatusCode == HttpStatusCode.OK;
            if (made[i])
            {
                await AddedAsync(Task.FromResult(answers[i]));
                continue;
            }

            using (answers[i])
                await AssertTryAgainAsync(answers[i]);
        }

        return made;
    }

    /// <summary>
    /// One file, whose versions are <paramref name="lines"/> put one after another, each its own
    /// revision; and exactly the suggestions of <paramref name="additions"/>, each named by its revision,
    /// beside <paramref name="but"/>, one that was not added at once. The file.
    /// </summary>
    private async Task<KnowledgeFile> AssertIsWhatWasMadeAsync(DoorwayParty party, IReadOnlyList<string> lines, IReadOnlyList<string> additions, Guid? but = null)
    {
        var file = Assert.Single(await StoredFilesAsync(_additions, await ParticipantIdAsync(_additions, party.Sub)));
        Assert.Equal((string.Join('\n', lines), (uint)lines.Count), (file.Body, file.Version));
        var history = await StoredHistoryAsync(_additions, file.Id);
        Assert.Equal(Enumerable.Range(1, lines.Count).Select(n => string.Join('\n', lines.Take(n))), history.Select(r => r.Body));

        var suggestions = (await StoredSuggestionsAsync(_additions, party.Sub)).Where(s => s.Id != but).ToList();
        Assert.All(suggestions, s => Assert.Equal(KnowledgeSuggestion.Added, s.Status));
        Assert.Equal(additions.Order(StringComparer.Ordinal), suggestions.Select(s => s.Lines).Order(StringComparer.Ordinal));
        Assert.Equal(
            suggestions.Select(s => (Guid?)s.Id).Order(),
            history.Where(r => r.Source == KnowledgeRevision.SourceAssistant).Select(r => r.SuggestionId).Order());
        return file;
    }
}

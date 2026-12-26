using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Knowledge;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-21, the owner's rewrites and decisions, and the event (task document 2.10, 2.13): two rewrites of
/// one file at the same moment, from one version or both the first write: one is made; the other is
/// the stale file's 409 with the version stored, never a 500; the file and its history are the
/// winner's. Two approvals for one file, and an approval against a rewrite: the same, the approval's
/// 409 the engine's own and its suggestion still waiting. An approval against a rejection: the first
/// wins. Two approvals of one suggestion: one revision. The first two suggestions of an owner's day:
/// one event. They need row locks and an index that two transactions meet on, so they run on
/// PostgreSQL only; the PostgreSQL CI job runs this class by its name. Each has a form with the order
/// forced (the first holds its row inside its transaction, the second is started then and seen to
/// wait) and one with no order arranged, sent together several times over.
/// </summary>
[Collection("WebAppTests")]
public class KnowledgeRacePostgresTests
{
    private const int Rounds = 5;

    private const string File = $"{OwnFiles}/private";

    private readonly IsolatedWebApplicationFactory _factory;

    public KnowledgeRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // From version 1 the second waits on the row; from version 0 on the index, since neither row was there to see.
    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TheFirstWriteHoldsTheIndex_TheSecondFirstWriteWaits_Then409() => OrderedAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TheFirstRewriteHoldsTheRow_TheSecondWaits_Then409() => OrderedAsync(1);

    private async Task OrderedAsync(uint version)
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "knowledge-race");
        if (version == 1)
            await WriteOkAsync(owner.Client, File, "Before.");
        Task<HttpResponseMessage>? second = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(
            _factory, context => HttpMethods.IsPut(context.Request.Method),
            afterWrite: async () =>
            {
                second = PutAsync(owner.Client, File, "The second.", version);
                await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(second.IsCompleted);
            });
        using var client = ListingTestHarness.ClientOf(host, owner);

        await WriteOkAsync(client, File, "The first.", version);

        Assert.NotNull(second);
        using (var waited = await second)
            await AssertChangedAsync(waited, version + 1);
        await AssertIsTheWinnersAsync(owner, "The first.", version + 1);
    }

    [PostgresOnlyFact]
    public async Task T47_21_TwoRewritesFromTheSameVersion_Together_One200_One409_FromTheFirstWriteOn()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "knowledge-race");
        for (uint version = 0; version < Rounds; version++)
            await RaceAsync(owner, version);
    }

    // The history's bound under the same race: the winner's change removes the oldest, once.
    [PostgresOnlyFact]
    public async Task T47_21_TwoRewritesOfAFullHistory_Together_OneChange_TheLatest100Kept()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "knowledge-race");
        var id = await ParticipantIdAsync(_factory, owner.Sub);
        for (uint version = 0; version < 100; version++)
            await ChangeAsync(_factory, new KnowledgeChange(id, KnowledgeSubjectKind.Participant, id, Private, $"Change {version + 1}.", version, DateTimeOffset.UtcNow));

        for (uint version = 100; version < 100 + Rounds; version++)
        {
            await RaceAsync(owner, version);
            var file = Assert.Single(await StoredFilesAsync(_factory, id));
            Assert.Equal(
                Enumerable.Range((int)version - 98, 100).Select(v => (uint)v),
                (await StoredHistoryAsync(_factory, file.Id)).Select(r => r.Version));
        }
    }

    /// <summary>Two rewrites from <paramref name="version"/> sent together: one 200, one 409, and the winner's text.</summary>
    private async Task RaceAsync(ListingParty owner, uint version)
    {
        string[] texts = [$"One, from {version}.", $"Other, from {version}."];
        var answers = await Task.WhenAll(texts.Select(text => PutAsync(owner.Client, File, text, version)));
        try
        {
            var codes = answers.Select(a => a.StatusCode).ToArray();
            Assert.Single(codes, HttpStatusCode.OK);
            Assert.Single(codes, HttpStatusCode.Conflict);
            var won = codes[0] == HttpStatusCode.OK ? 0 : 1;
            var answer = await JsonOfAsync(answers[won], HttpStatusCode.OK);
            Assert.Equal((texts[won], version + 1), (answer.GetProperty("body").GetString(), answer.GetProperty("version").GetUInt32()));
            await AssertChangedAsync(answers[1 - won], version + 1);
            await AssertIsTheWinnersAsync(owner, texts[won], version + 1);
        }
        finally
        {
            foreach (var answer in answers)
                answer.Dispose();
        }
    }

    // ---- The owner's decisions -------------------------------------------------------------------

    private static Task<HttpResponseMessage> ApproveAsync(HttpClient client, KnowledgeSuggestion suggestion)
        => client.PostAsync($"{SuggestionOf(suggestion.Id)}/approve", null);

    private static Task<HttpResponseMessage> RejectAsync(HttpClient client, KnowledgeSuggestion suggestion)
        => client.PostAsync($"{SuggestionOf(suggestion.Id)}/reject", null);

    private static KnowledgeSuggestion Waits(Guid owner, string lines)
        => KnowledgeSuggestion.Waits(owner, KnowledgeSubjectKind.Participant, owner, Private, lines, Guid.NewGuid(), null, DateTimeOffset.UtcNow);

    /// <summary>An owner with two suggestions that wait for one file, itself written once before when <paramref name="version"/> is 1.</summary>
    private async Task<(ListingParty Owner, Guid Id, KnowledgeSuggestion One, KnowledgeSuggestion Other)> SuggestedAsync(uint version)
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "knowledge-race");
        if (version == 1)
            await WriteOkAsync(owner.Client, File, "Before.");
        var id = await ParticipantIdAsync(_factory, owner.Sub);
        var (one, other) = (Waits(id, "The one."), Waits(id, "The other."));
        await StoreAsync(_factory, one, other);
        return (owner, id, one, other);
    }

    /// <summary>
    /// <paramref name="first"/> sent, and, while its transaction holds what it wrote,
    /// <paramref name="second"/>, which is seen to wait; both answers.
    /// </summary>
    private async Task<(HttpResponseMessage First, HttpResponseMessage Second)> InOrderAsync(
        ListingParty owner, Func<HttpClient, Task<HttpResponseMessage>> first, Func<HttpClient, Task<HttpResponseMessage>> second)
    {
        Task<HttpResponseMessage>? waiting = null;
        await using var host = NegotiationDealHelper.WithEngineWriteHooks(
            _factory, _ => true,
            afterWrite: async () =>
            {
                waiting = second(owner.Client);
                await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(waiting.IsCompleted);
            });
        using var client = ListingTestHarness.ClientOf(host, owner);
        var held = await first(client);
        Assert.NotNull(waiting);
        return (held, await waiting);
    }

    private async Task AssertStatusAsync(KnowledgeSuggestion suggestion, string status, uint version)
    {
        var stored = await StoredSuggestionAsync(_factory, suggestion.Id);
        Assert.Equal((status, version), (stored.Status, stored.Version));
    }

    // As for two rewrites: from version 1 the second waits on the row, from version 0 on the index.
    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TwoApprovalsThatFirstWriteTheFile_TheSecondWaits_Then409_AndItsSuggestionStillWaits()
        => TwoApprovalsAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_TwoApprovalsForOneFile_TheSecondWaits_Then409_AndItsSuggestionStillWaits()
        => TwoApprovalsAsync(1);

    private async Task TwoApprovalsAsync(uint version)
    {
        var (owner, _, one, other) = await SuggestedAsync(version);

        var (first, second) = await InOrderAsync(owner, c => ApproveAsync(c, one), c => ApproveAsync(c, other));

        using (first)
            await JsonOfAsync(first, HttpStatusCode.OK);
        using (second)
            await AssertErrorAsync(second, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        await AssertIsTheWinnersAsync(owner, version == 0 ? "The one." : "Before.\nThe one.", version + 1);
        await AssertStatusAsync(one, KnowledgeSuggestion.Approved, 1);
        await AssertStatusAsync(other, KnowledgeSuggestion.Waiting, 0);

        // Approved again it is added to the file as it is now.
        using (var again = await ApproveAsync(owner.Client, other))
            await JsonOfAsync(again, HttpStatusCode.OK);
        await AssertIsTheWinnersAsync(owner, version == 0 ? "The one.\nThe other." : "Before.\nThe one.\nThe other.", version + 2);
    }

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnApprovalAndARewriteThatFirstWriteTheFile_TheFirstIsMade_TheOtherIsIts409()
        => AnApprovalAndARewriteAsync(0);

    [PostgresOnlyFact]
    public Task T47_21_PostgresOrdered_AnApprovalAndARewrite_TheFirstIsMade_TheOtherIsIts409()
        => AnApprovalAndARewriteAsync(1);

    private async Task AnApprovalAndARewriteAsync(uint version)
    {
        var (owner, _, one, other) = await SuggestedAsync(version);
        var (approved, stale) = await InOrderAsync(owner, c => ApproveAsync(c, one), c => PutAsync(c, File, "By hand.", version));
        using (approved)
            await JsonOfAsync(approved, HttpStatusCode.OK);
        using (stale)
            await AssertChangedAsync(stale, version + 1);
        await AssertIsTheWinnersAsync(owner, version == 0 ? "The one." : "Before.\nThe one.", version + 1);

        // The other way round, on a file of the same state.
        (owner, _, one, other) = await SuggestedAsync(version);
        var (rewritten, late) = await InOrderAsync(owner, c => PutAsync(c, File, "By hand.", version), c => ApproveAsync(c, other));
        using (rewritten)
            await JsonOfAsync(rewritten, HttpStatusCode.OK);
        using (late)
            await AssertErrorAsync(late, HttpStatusCode.Conflict, EngineWriteConflictMiddleware.Message);
        await AssertIsTheWinnersAsync(owner, "By hand.", version + 1);
        await AssertStatusAsync(other, KnowledgeSuggestion.Waiting, 0);
    }

    [PostgresOnlyFact]
    public async Task T47_21_PostgresOrdered_AnApprovalAndARejection_TheFirstWins_TheOtherIs409()
    {
        var (owner, id, one, other) = await SuggestedAsync(0);
        var (rejected, tooLate) = await InOrderAsync(owner, c => RejectAsync(c, one), c => ApproveAsync(c, one));
        using (rejected)
            await JsonOfAsync(rejected, HttpStatusCode.OK);
        using (tooLate)
            await AssertErrorAsync(tooLate, HttpStatusCode.Conflict, KnowledgeSuggestionEndpoints.NoLongerWaiting);
        await AssertStatusAsync(one, KnowledgeSuggestion.Rejected, 1);
        Assert.Empty(await StoredFilesAsync(_factory, id));

        var (approved, no) = await InOrderAsync(owner, c => ApproveAsync(c, other), c => RejectAsync(c, other));
        using (approved)
            await JsonOfAsync(approved, HttpStatusCode.OK);
        using (no)
            await AssertErrorAsync(no, HttpStatusCode.Conflict, KnowledgeSuggestionEndpoints.NoLongerWaiting);
        await AssertStatusAsync(other, KnowledgeSuggestion.Approved, 1);
        await AssertIsTheWinnersAsync(owner, "The other.", 1);
    }

    [PostgresOnlyFact]
    public async Task T47_21_PostgresOrdered_OneSuggestionApprovedTwice_TheSecondIsARepeat_AndTheLinesAreAddedOnce()
    {
        var (owner, _, one, _) = await SuggestedAsync(1);

        var (first, second) = await InOrderAsync(owner, c => ApproveAsync(c, one), c => ApproveAsync(c, one));

        using (first)
        using (second)
            Assert.Equal((await JsonOfAsync(first, HttpStatusCode.OK)).GetRawText(), (await JsonOfAsync(second, HttpStatusCode.OK)).GetRawText());
        await AssertStatusAsync(one, KnowledgeSuggestion.Approved, 1);
        await AssertIsTheWinnersAsync(owner, "Before.\nThe one.", 2);
    }

    [PostgresOnlyFact]
    public async Task T47_21_ApprovalsARewriteAndARejection_Together_EndWithOneConsistentFile_AndNeverA500()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var version = (uint)round % 2;
            var (owner, id, one, other) = await SuggestedAsync(version);
            var answers = await Task.WhenAll(
                ApproveAsync(owner.Client, one), ApproveAsync(owner.Client, other), PutAsync(owner.Client, File, "By hand.", version), RejectAsync(owner.Client, other));
            try
            {
                Assert.All(answers, a => Assert.True(a.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"{(int)a.StatusCode}"));
                // At least one write of the file was made; the other suggestion has one decision or none.
                Assert.Contains(answers.Take(3), a => a.StatusCode == HttpStatusCode.OK);
                Assert.False(answers[1].StatusCode == HttpStatusCode.OK && answers[3].StatusCode == HttpStatusCode.OK);

                var decided = new[] { (one, answers[0]), (other, answers[1]) };
                foreach (var (suggestion, answer) in decided)
                    Assert.Equal(answer.StatusCode == HttpStatusCode.OK, (await StoredSuggestionAsync(_factory, suggestion.Id)).Status == KnowledgeSuggestion.Approved);
                Assert.Equal(answers[3].StatusCode == HttpStatusCode.OK, (await StoredSuggestionAsync(_factory, other.Id)).Status == KnowledgeSuggestion.Rejected);

                // One revision for each change made, each with the body its predecessor led to, the last the file's.
                var made = (uint)answers.Take(3).Count(a => a.StatusCode == HttpStatusCode.OK);
                var file = Assert.Single(await StoredFilesAsync(_factory, id));
                var history = await StoredHistoryAsync(_factory, file.Id);
                Assert.Equal(version + made, file.Version);
                Assert.Equal(Enumerable.Range(1, (int)file.Version).Select(v => (uint)v), history.Select(r => r.Version));
                var body = string.Empty;
                foreach (var revision in history)
                {
                    body = revision.SuggestionId is { } from
                        ? KnowledgeSuggestion.JoinTo(body, from == one.Id ? one.Lines : other.Lines)
                        : revision.Body;
                    Assert.Equal(body, revision.Body);
                }

                Assert.Equal(body, file.Body);
                foreach (var (suggestion, answer) in decided)
                    Assert.Equal(answer.StatusCode == HttpStatusCode.OK ? 1 : 0, history.Count(r => r.SuggestionId == suggestion.Id));
            }
            finally
            {
                foreach (var answer in answers)
                    answer.Dispose();
            }
        }
    }

    // ---- The first of an owner's day (2.10) ------------------------------------------------------

    [PostgresOnlyFact]
    public async Task T47_21_PostgresOrdered_TwoSuggestionsFirstOfTheDay_TheSecondWaitsOnTheKey_AndOneEventIsSent()
    {
        var (owner, _, one, other) = await SuggestedAsync(0);
        Task? second = null;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var holding = new HoldingUnitOfWork(scope.ServiceProvider.GetRequiredService<DealowareDbContext>(), async () =>
            {
                second = TellAsync(_factory, other);
                await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(second.IsCompleted);
            });
            await ActivatorUtilities.CreateInstance<KnowledgeWaitingTeller>(scope.ServiceProvider, holding).TellAsync(one);
        }

        Assert.NotNull(second);
        await second;
        Assert.Equal(EngineEvent.KnowledgeWaiting, Assert.Single(await EventsNamingOnlyAsync(_factory, owner.Sub)).Type);
        await AssertStatusAsync(one, KnowledgeSuggestion.Waiting, 0);
        await AssertStatusAsync(other, KnowledgeSuggestion.Waiting, 0);
    }

    [PostgresOnlyFact]
    public async Task T47_21_SuggestionsFirstOfTheDay_Together_AllStored_OneEvent()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var owner = await ListingTestHarness.RegisterAsync(_factory, "knowledge-race");
            var id = await ParticipantIdAsync(_factory, owner.Sub);
            var suggestions = Enumerable.Range(0, 4).Select(i => Waits(id, $"Line {i}.")).ToList();

            await Task.WhenAll(suggestions.Select(async s => await TellAsync(_factory, await StoreAsync(_factory, s))));

            Assert.Single(await EventsNamingOnlyAsync(_factory, owner.Sub));
            foreach (var suggestion in suggestions)
                await AssertStatusAsync(suggestion, KnowledgeSuggestion.Waiting, 0);
        }
    }

    /// <summary>The engine's transaction, held open once its rows are written while <paramref name="whileHeld"/> runs.</summary>
    private sealed class HoldingUnitOfWork(DealowareDbContext db, Func<Task> whileHeld) : IEngineUnitOfWork
    {
        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => new EngineUnitOfWork(db).ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    await db.SaveChangesAsync(ct);
                    await whileHeld();
                    return write;
                },
                cancellationToken);
    }

    /// <summary>One row, with the winner's text and version, and one revision for that version, the same.</summary>
    private async Task AssertIsTheWinnersAsync(ListingParty owner, string text, uint version)
    {
        var file = Assert.Single(await StoredFilesAsync(_factory, await ParticipantIdAsync(_factory, owner.Sub)));
        Assert.Equal((text, version), (file.Body, file.Version));
        var history = await StoredHistoryAsync(_factory, file.Id);
        Assert.Equal((text, version), (history[^1].Body, history[^1].Version));
        Assert.Equal(history.Count, history.Select(r => r.Version).Distinct().Count());
        Assert.Equal((int)Math.Min(version, KnowledgeRevision.Kept), history.Count);
    }
}

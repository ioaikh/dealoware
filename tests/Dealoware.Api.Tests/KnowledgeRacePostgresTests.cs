using System.Net;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using static Dealoware.Api.Tests.KnowledgeTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-21, the owner's rewrites (task document 2.13): two rewrites of one file at the same moment,
/// from one version or both the first write. One is made; the other is the stale file's 409 with the
/// version stored, never a 500; the file and its history are the winner's. They need row locks and
/// an index that two transactions meet on, so they run on PostgreSQL only; the PostgreSQL CI job
/// runs this class by its name. Each has a form with the order forced (the first holds its row
/// inside its transaction, the second is started then and seen to wait) and one with no order
/// arranged, sent together several times over. The assistant's additions at once are in
/// KnowledgeRacePostgresTests.Additions.cs.
/// </summary>
[Collection("WebAppTests")]
public partial class KnowledgeRacePostgresTests
{
    private const int Rounds = 5;

    private const string File = $"{OwnFiles}/private";

    private readonly IsolatedWebApplicationFactory _factory;

    public KnowledgeRacePostgresTests(IsolatedWebApplicationFactory factory, DoorwayKnowledgeRaceHost additions)
    {
        _factory = factory;
        _additions = additions;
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

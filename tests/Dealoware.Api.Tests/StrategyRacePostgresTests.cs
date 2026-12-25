using System.Net;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Strategies;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21a (task document 2.8, 3.2): requests on one original at the same moment. Both live, so the
/// second waits on the first's row; these need row locks, so they run on PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); the PostgreSQL CI job runs this class by its name.
/// T21-25 (originals) and T21-26; T21b adds the copies: T21-23, T21-24, the copies' part of
/// T21-25 and its edit of an original against an attach of it; T21c adds T21-28, the operator's
/// owner move against an attach and against a copy edit on the listing. Each has two
/// forms: one with the order forced (the first request holds the row inside its transaction, the
/// second is started then and seen to wait on it, as T10-35 does), and one with no order
/// arranged, sent together several times over.
/// </summary>
[Collection("WebAppTests")]
public class StrategyRacePostgresTests
{
    private const int Rounds = 5;

    private readonly IsolatedWebApplicationFactory _factory;

    public StrategyRacePostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private static string Guardrails(decimal lowest, decimal highest) =>
        "{\"guardrails\":{\"lowestValue\":" + lowest + ",\"highestValue\":" + highest + ",\"currency\":\"USD\"},\"version\":0}";

    // ---- T21-25 (originals) -------------------------------------------------------------------

    // The order forced: the first PATCH (version 0, the lowest raised to 90) has saved inside its
    // transaction when the second (version 0, the highest lowered to 50) starts; the second reads
    // version 0, waits on the row, and when the first commits its save matches nothing: 409 with
    // version 1. The stored set is exactly the first's.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_TheFirstPatchHoldsTheRow_TheSecondWaits_Then409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race");
        var id = await CreateIdAsync(owner.Client, """{"name":"TEST race","guardrails":{"lowestValue":10,"highestValue":100,"currency":"USD"}}""");
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = PatchAsync(owner.Client, id, Guardrails(10, 50));
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await PatchAsync(client, id, Guardrails(90, 100)))
            Assert.Equal(1u, (await JsonOfAsync(first, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        Assert.NotNull(second);
        using (var waited = await second)
        {
            var body = await JsonOfAsync(waited, HttpStatusCode.Conflict);
            Assert.Equal(StrategyEndpoints.ChangedByAnother, body.GetProperty("error").GetString());
            Assert.Equal(1u, body.GetProperty("version").GetUInt32());
        }

        var stored = await StoredAsync(_factory, id);
        Assert.Equal(1u, stored!.Version);
        Assert.Equal((90m, 100m), (stored.LowestValue!.Value, stored.HighestValue!.Value));
        Assert.Equal("USD", stored.Currency);
    }

    // Both read version 0: one raises the lowest to 90, the other lowers the highest to 50, below
    // the first one's lowest. One is made, the other is told the original changed; the stored set
    // is exactly the winner's, never 90 to 50.
    [PostgresOnlyFact]
    public async Task T21_25_TwoPatchesFromTheSameVersion_Together_One200_One409_TheStoredSetIsTheWinners()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-race");
        for (var round = 0; round < Rounds; round++)
        {
            var id = await CreateIdAsync(owner.Client, """{"name":"TEST race","guardrails":{"lowestValue":10,"highestValue":100,"currency":"USD"}}""");
            var raise = Guardrails(90, 100);
            var lower = Guardrails(10, 50);

            var answers = await Task.WhenAll(PatchAsync(owner.Client, id, raise), PatchAsync(owner.Client, id, lower));
            try
            {
                var codes = answers.Select(a => a.StatusCode).ToArray();
                Assert.Single(codes, HttpStatusCode.OK);
                Assert.Single(codes, HttpStatusCode.Conflict);

                var winner = answers.Single(a => a.StatusCode == HttpStatusCode.OK);
                var won = await JsonOfAsync(winner, HttpStatusCode.OK);
                var lost = await JsonOfAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict);
                Assert.Equal(1u, won.GetProperty("version").GetUInt32());
                Assert.Equal(1u, lost.GetProperty("version").GetUInt32());

                var wonGuardrails = won.GetProperty("guardrails");
                var expected = (wonGuardrails.GetProperty("lowestValue").GetDecimal(), wonGuardrails.GetProperty("highestValue").GetDecimal());
                Assert.Contains(expected, new[] { (90m, 100m), (10m, 50m) });

                var stored = await StoredAsync(_factory, id);
                Assert.NotNull(stored);
                Assert.Equal(1u, stored.Version);
                Assert.Equal(expected, (stored.LowestValue!.Value, stored.HighestValue!.Value));
                Assert.Equal("USD", stored.Currency);
                Assert.True(stored.LowestValue <= stored.HighestValue);

                var read = await GetAsync(owner.Client, id);
                Assert.Equal(wonGuardrails.GetRawText(), read.GetProperty("guardrails").GetRawText());
            }
            finally
            {
                foreach (var answer in answers)
                    answer.Dispose();
            }
        }
    }

    // ---- T21-26 -------------------------------------------------------------------------------

    // The order forced: at 99 originals, the first create has held the participant's row, counted
    // and added inside its transaction when the second starts; the second waits on the row, and
    // when the first commits it counts 100: 409.
    [PostgresOnlyFact]
    public async Task T21_26_PostgresOrdered_TheFirstCreateHoldsTheRow_TheSecondWaits_Then409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-cap-race");
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 1);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = PostAsync(owner.Client, """{"name":"TEST second"}""");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await PostAsync(client, """{"name":"TEST first"}"""))
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        Assert.NotNull(second);
        using (var waited = await second)
        {
            var body = await JsonOfAsync(waited, HttpStatusCode.Conflict);
            Assert.Equal(StrategyEndpoints.TooMany, body.GetProperty("error").GetString());
        }

        Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
    }

    // At 99 originals, five creates at once: the participant hold puts them in a row, so exactly
    // one is made and the other four see 100.
    [PostgresOnlyFact]
    public async Task T21_26_FiveCreatesAtOnce_At99_ExactlyOneMade_Four409()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-cap-race");
        await SeedAsync(_factory, owner.Sub, StrategyRules.MaxPerParticipant - 1);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(i => PostAsync(owner.Client, JsonSerializer.Serialize(new { name = $"TEST create {i}" }))));
        try
        {
            var codes = answers.Select(a => a.StatusCode).ToArray();
            Assert.Single(codes, HttpStatusCode.Created);
            Assert.Equal(4, codes.Count(c => c == HttpStatusCode.Conflict));
            foreach (var refused in answers.Where(a => a.StatusCode == HttpStatusCode.Conflict))
            {
                var body = await JsonOfAsync(refused, HttpStatusCode.Conflict);
                Assert.Equal(StrategyEndpoints.TooMany, body.GetProperty("error").GetString());
            }

            Assert.Equal(StrategyRules.MaxPerParticipant, await KeptCountAsync(_factory, owner.Sub));
        }
        finally
        {
            foreach (var answer in answers)
                answer.Dispose();
        }
    }

    // ---- T21b: the copies ---------------------------------------------------------------------

    /// <summary>An owner with a listing, the address of its copy there, and <paramref name="originals"/> originals of theirs.</summary>
    private async Task<(ListingParty Owner, Guid Listing, string Path, List<Guid> Originals)> ListingWithOriginalsAsync(int originals)
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-copy-race");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var ids = new List<Guid>();
        for (var i = 0; i < originals; i++)
            ids.Add(await CreateIdAsync(owner.Client, JsonSerializer.Serialize(new { name = $"TEST original {i}", strategyBody = $"Body {i}", guardrails = new { maxRounds = i + 1 } })));
        return (owner, listing, OnListing(listing), ids);
    }

    private static async Task<HttpResponseMessage[]> TogetherAsync(IEnumerable<Func<Task<HttpResponseMessage>>> requests)
        => await Task.WhenAll(requests.Select(r => Task.Run(r)));

    private static void DisposeAll(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
            response.Dispose();
    }

    // ---- T21-23 -------------------------------------------------------------------------------

    // The order forced: the first attach holds the listing's row inside its transaction when the
    // second, of another original, starts; the second waits on the row, then replaces the first's
    // copy. Never two live copies, no 409.
    [PostgresOnlyFact]
    public async Task T21_23_PostgresOrdered_TheFirstAttachHoldsTheListing_TheSecondWaits_ThenReplacesIt()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(2);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = AttachAsync(owner.Client, path, ids[1]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await AttachAsync(client, path, ids[0]))
            Assert.Equal(0u, CopyIn(await JsonOfAsync(first, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(second);
        using (var waited = await second)
            Assert.Equal(1u, CopyIn(await JsonOfAsync(waited, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal([(ids[0], AttachedStrategy.ReasonReplaced), (ids[1], (string?)null)], rows.Select(r => (r.SourceStrategyId, r.DetachReason)).ToArray());
        // The second read the clock once the listing was its own: the first copy is not detached
        // before its own attach time, and is detached when the second copy is attached.
        Assert.True(rows[0].DetachedAt >= rows[0].AttachedAt);
        Assert.Equal(rows[0].DetachedAt, rows[1].AttachedAt);
    }

    // The same, on the owner's side of a negotiation: the second waits on the negotiation's row,
    // then replaces the first's copy. T63 (task document 2.2, T63-28): the start gave the side its
    // default copy at version 0, so the first attach replaces it at version 1, the second at 2.
    [PostgresOnlyFact]
    public async Task T21_23_PostgresOrdered_OnASideOfANegotiation_TheSecondAttachWaits_ThenReplacesIt()
    {
        var (owner, listing, _, ids) = await ListingWithOriginalsAsync(2);
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-copy-race-buyer");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);
        var path = OnNegotiation(negotiation);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = AttachAsync(owner.Client, path, ids[1]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await AttachAsync(client, path, ids[0]))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(first, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(second);
        using (var waited = await second)
            Assert.Equal(2u, CopyIn(await JsonOfAsync(waited, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        var rows = await SideRowsAsync(_factory, owner.Sub, negotiation);
        Assert.Equal(
            [(StrategyDefaultKind.Platform, AttachedStrategy.ReasonReplaced), (StrategyDefaultKind.None, AttachedStrategy.ReasonReplaced), (StrategyDefaultKind.None, (string?)null)],
            rows.Select(r => (r.DefaultKind, r.DetachReason)).ToArray());
        Assert.Equal([ids[0], ids[1]], rows.Skip(1).Select(r => r.SourceStrategyId).ToArray());
        Assert.Single(rows, r => r.DetachedAt is null);
    }

    // The same unchanged original, the order forced: the first attach holds the original's row when
    // the second starts; the second waits on it, then finds the first's copy unchanged and answers
    // it. One row.
    [PostgresOnlyFact]
    public async Task T21_23_PostgresOrdered_TheSameUnchangedOriginal_TheSecondWaits_ThenAnswersTheSameCopy()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = AttachAsync(owner.Client, path, ids[0]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        JsonElement copy;
        using (var first = await AttachAsync(client, path, ids[0]))
            copy = CopyIn(await JsonOfAsync(first, HttpStatusCode.OK));
        Assert.NotNull(second);
        using (var waited = await second)
            Assert.Equal(copy.GetRawText(), CopyIn(await JsonOfAsync(waited, HttpStatusCode.OK)).GetRawText());

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((copy.GetProperty("copyId").GetGuid(), (DateTimeOffset?)null), (row.Id, row.DetachedAt));
    }

    // Ten attaches at once by one owner to one listing (and to their side of a negotiation), each
    // of another original: one live copy, nine replaced, no 409, no deadlock, every version different.
    [PostgresOnlyFact]
    public async Task T21_23_TenAttachesAtOnce_TenOriginals_OnAListingAndOnASide_OneLive_NineReplaced_No409_VersionsAllDifferent()
    {
        var (owner, listing, onListing, ids) = await ListingWithOriginalsAsync(10);
        var buyer = await ListingTestHarness.RegisterAsync(_factory, "strategy-copy-race-buyer");
        var negotiation = await NegotiationStartHelper.StartIdAsync(buyer.Client, listing);

        foreach (var (path, target) in new[] { (onListing, listing), (OnNegotiation(negotiation), negotiation) })
        {
            var answers = await TogetherAsync(ids.Select(id => (Func<Task<HttpResponseMessage>>)(() => AttachAsync(owner.Client, path, id))));
            try
            {
                Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
                var rows = await SideRowsAsync(_factory, owner.Sub, target);
                // T63 (task document 2.2, T63-28): on the side of the negotiation the start gave
                // the default copy at version 0; the first attach replaced it, so the ten attaches
                // are versions 1 to 10.
                var given = target == negotiation ? 1 : 0;
                Assert.Equal(10 + given, rows.Count);
                if (given == 1)
                {
                    Assert.Equal(
                        (StrategyDefaultKind.Platform, 0u, AttachedStrategy.ReasonReplaced),
                        (rows[0].DefaultKind, rows[0].Version, rows[0].DetachReason));
                }

                var attached = rows.Skip(given).ToList();
                Assert.All(attached, r => Assert.Equal(StrategyDefaultKind.None, r.DefaultKind));
                Assert.Single(rows, r => r.DetachedAt is null);
                Assert.Null(attached[^1].DetachedAt);
                Assert.Equal(9, attached.Count(r => r.DetachReason == AttachedStrategy.ReasonReplaced));
                Assert.Equal(Enumerable.Range(given, 10).Select(v => (uint)v), attached.Select(r => r.Version));
                Assert.Equal(ids.Order(), attached.Select(r => r.SourceStrategyId).Order());
                // The live copy is the one made last.
                Assert.Equal(rows[^1].Id, CopyIn(await ReadTargetAsync(owner.Client, path)).GetProperty("copyId").GetGuid());
            }
            finally
            {
                DisposeAll(answers);
            }
        }
    }

    [PostgresOnlyFact]
    public async Task T21_23_TenAttachesAtOnce_OfTheSameUnchangedOriginal_OneCopy()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);

        var answers = await TogetherAsync(Enumerable.Range(0, 10).Select(_ => (Func<Task<HttpResponseMessage>>)(() => AttachAsync(owner.Client, path, ids[0]))));
        try
        {
            var copies = new List<string>();
            foreach (var answer in answers)
                copies.Add(CopyIn(await JsonOfAsync(answer, HttpStatusCode.OK)).GetRawText());
            Assert.Single(copies.Distinct());
            var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
            Assert.Null(row.DetachedAt);
        }
        finally
        {
            DisposeAll(answers);
        }
    }

    // ---- T21-24 -------------------------------------------------------------------------------

    // The original's delete first: it holds the original's row when the attach starts; the attach
    // waits on it, then finds it deleted: 404 and no copy.
    [PostgresOnlyFact]
    public async Task T21_24_PostgresOrdered_TheDeleteFirst_TheAttachWaits_Then404_NoCopy()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
        Task<HttpResponseMessage>? attach = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            attach = AttachAsync(owner.Client, path, ids[0]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(attach.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var delete = await client.DeleteAsync($"/strategies/{ids[0]}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.NotNull(attach);
        using (var waited = await attach)
            await AssertErrorAsync(waited, HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);

        Assert.Empty(await SideRowsAsync(_factory, owner.Sub, listing));
    }

    // The attach first: it holds the original's row when the delete starts; the delete waits, then
    // hides the original; the copy stays live, equal to the original as it was, its state deleted.
    [PostgresOnlyFact]
    public async Task T21_24_PostgresOrdered_TheAttachFirst_TheDeleteWaits_Then204_TheCopyStaysLive()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
        var original = await GetAsync(owner.Client, ids[0]);
        Task<HttpResponseMessage>? delete = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            delete = owner.Client.DeleteAsync($"/strategies/{ids[0]}");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(delete.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        JsonElement copy;
        using (var attach = await AttachAsync(client, path, ids[0]))
            copy = CopyIn(await JsonOfAsync(attach, HttpStatusCode.OK));
        Assert.NotNull(delete);
        using (var waited = await delete)
            Assert.Equal(HttpStatusCode.NoContent, waited.StatusCode);

        Assert.Equal(ContentOf(original), ContentOf(copy));
        var live = CopyIn(await ReadTargetAsync(owner.Client, path));
        Assert.Equal(ContentOf(original), ContentOf(live));
        Assert.Equal("deleted", live.GetProperty("copiedFrom").GetProperty("state").GetString());
        Assert.False((await StoredAsync(_factory, ids[0]))!.IsActive);
    }

    // Together, several times: either the attach is 404 and makes no copy, or it makes a live
    // copy equal to the original before the delete; the delete is always 204.
    [PostgresOnlyFact]
    public async Task T21_24_AttachAndTheOriginalsDelete_Together_Either404AndNoCopy_OrALiveCopyOfTheOriginalBeforeIt()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
            var original = await GetAsync(owner.Client, ids[0]);

            var answers = await TogetherAsync([() => AttachAsync(owner.Client, path, ids[0]), () => owner.Client.DeleteAsync($"/strategies/{ids[0]}")]);
            try
            {
                Assert.Equal(HttpStatusCode.NoContent, answers[1].StatusCode);
                var rows = await SideRowsAsync(_factory, owner.Sub, listing);
                if (answers[0].StatusCode == HttpStatusCode.NotFound)
                {
                    await AssertErrorAsync(answers[0], HttpStatusCode.NotFound, StrategyCopyEndpoints.StrategyNotFound);
                    Assert.Empty(rows);
                }
                else
                {
                    var copy = CopyIn(await JsonOfAsync(answers[0], HttpStatusCode.OK));
                    Assert.Equal(ContentOf(original), ContentOf(copy));
                    Assert.Null(Assert.Single(rows).DetachedAt);
                }
            }
            finally
            {
                DisposeAll(answers);
            }
        }
    }

    private const string RaisedRounds = """{"name":"TEST edited","guardrails":{"maxRounds":50}}""";

    // The original's edit first: it has saved inside its transaction when the attach starts; the
    // attach waits on the original's row, then copies the edited original.
    [PostgresOnlyFact]
    public async Task T21_24_PostgresOrdered_TheOriginalsEditFirst_TheAttachWaits_ThenCopiesTheEditedOriginal()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
        Task<HttpResponseMessage>? attach = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            attach = AttachAsync(owner.Client, path, ids[0]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(attach.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        JsonElement edited;
        using (var patch = await PatchAsync(client, ids[0], RaisedRounds))
            edited = await JsonOfAsync(patch, HttpStatusCode.OK);
        Assert.NotNull(attach);
        using (var waited = await attach)
        {
            var copy = CopyIn(await JsonOfAsync(waited, HttpStatusCode.OK));
            Assert.Equal(ContentOf(edited), ContentOf(copy));
            Assert.Equal(1u, copy.GetProperty("copiedFrom").GetProperty("version").GetUInt32());
        }

        Assert.Equal(50, Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).MaxRounds);
    }

    // The attach first: it holds the original's row when the edit starts; the edit waits (the hold
    // does not move the version, so it is not refused), then saves; the copy holds the original
    // as it was before the edit.
    [PostgresOnlyFact]
    public async Task T21_24_PostgresOrdered_TheAttachFirst_TheOriginalsEditWaits_ThenSaves_TheCopyIsTheOriginalBefore()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
        var before = await GetAsync(owner.Client, ids[0]);
        Task<HttpResponseMessage>? patch = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            patch = PatchAsync(owner.Client, ids[0], RaisedRounds);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(patch.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var attach = await AttachAsync(client, path, ids[0]))
        {
            var copy = CopyIn(await JsonOfAsync(attach, HttpStatusCode.OK));
            Assert.Equal(ContentOf(before), ContentOf(copy));
            Assert.Equal(0u, copy.GetProperty("copiedFrom").GetProperty("version").GetUInt32());
        }

        Assert.NotNull(patch);
        using (var waited = await patch)
            Assert.Equal(1u, (await JsonOfAsync(waited, HttpStatusCode.OK)).GetProperty("version").GetUInt32());

        Assert.Equal(1, Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).MaxRounds);
        Assert.Equal("changed", CopyIn(await ReadTargetAsync(owner.Client, path)).GetProperty("copiedFrom").GetProperty("state").GetString());
    }

    // T21-24 and T21-25: an edit of an original and an attach of it together, several times: both
    // succeed, and the copy is exactly one committed state of the original, before the edit or after.
    [PostgresOnlyFact]
    public async Task T21_25_AnEditOfAnOriginalAndAnAttachOfIt_Together_BothSucceed_TheCopyIsOneCommittedState()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (owner, listing, path, ids) = await ListingWithOriginalsAsync(1);
            var before = ContentOf(await GetAsync(owner.Client, ids[0]));

            var answers = await TogetherAsync([() => AttachAsync(owner.Client, path, ids[0]), () => PatchAsync(owner.Client, ids[0], RaisedRounds)]);
            try
            {
                var copy = CopyIn(await JsonOfAsync(answers[0], HttpStatusCode.OK));
                var after = ContentOf(await JsonOfAsync(answers[1], HttpStatusCode.OK));
                var copied = ContentOf(copy);
                Assert.Contains(copied, new[] { before, after });
                Assert.Equal(copied == before ? 0u : 1u, copy.GetProperty("copiedFrom").GetProperty("version").GetUInt32());
                Assert.Null(Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing)).DetachedAt);
            }
            finally
            {
                DisposeAll(answers);
            }
        }
    }

    // ---- T21-25, the copies -------------------------------------------------------------------

    private static string CopyGuardrails(decimal lowest, decimal highest) =>
        "{\"guardrails\":{\"lowestValue\":" + lowest + ",\"highestValue\":" + highest + ",\"currency\":\"USD\"},\"version\":0}";

    /// <summary>An owner's copy on a listing, with the values 10 to 100 in USD.</summary>
    private async Task<(ListingParty Owner, Guid Listing, string Path)> CopyWithValuesAsync()
    {
        var owner = await ListingTestHarness.RegisterAsync(_factory, "strategy-copy-race");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var id = await CreateIdAsync(owner.Client, """{"name":"TEST race","guardrails":{"lowestValue":10,"highestValue":100,"currency":"USD"}}""");
        await AttachOkAsync(owner.Client, OnListing(listing), id);
        return (owner, listing, OnListing(listing));
    }

    // The order forced: the first PATCH of the copy (version 0, the lowest raised to 90) has saved
    // inside its transaction when the second (version 0, the highest lowered to 50) starts; the
    // second waits on the listing's row, then its save matches nothing: 409 with version 1.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_TheFirstCopyPatchHoldsTheTarget_TheSecondWaits_Then409()
    {
        var (owner, listing, path) = await CopyWithValuesAsync();
        Task<HttpResponseMessage>? second = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            second = EditCopyAsync(owner.Client, path, CopyGuardrails(10, 50));
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(second.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var first = await EditCopyAsync(client, path, CopyGuardrails(90, 100)))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(first, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(second);
        using (var waited = await second)
            await AssertErrorAsync(waited, HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 1u);

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal((1u, 90m, 100m), (row.Version, row.LowestValue!.Value, row.HighestValue!.Value));
    }

    // Two PATCHes of one copy from the same version together: one 200, one 409, the stored set is
    // exactly the winner's, never 90 to 50.
    [PostgresOnlyFact]
    public async Task T21_25_TwoCopyPatchesFromTheSameVersion_Together_One200_One409_TheStoredSetIsTheWinners()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (owner, listing, path) = await CopyWithValuesAsync();

            var answers = await TogetherAsync([() => EditCopyAsync(owner.Client, path, CopyGuardrails(90, 100)), () => EditCopyAsync(owner.Client, path, CopyGuardrails(10, 50))]);
            try
            {
                var codes = answers.Select(a => a.StatusCode).ToArray();
                Assert.Single(codes, HttpStatusCode.OK);
                Assert.Single(codes, HttpStatusCode.Conflict);
                var won = CopyIn(await JsonOfAsync(answers.Single(a => a.StatusCode == HttpStatusCode.OK), HttpStatusCode.OK));
                await AssertErrorAsync(answers.Single(a => a.StatusCode == HttpStatusCode.Conflict), HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 1u);

                var g = won.GetProperty("guardrails");
                var expected = (g.GetProperty("lowestValue").GetDecimal(), g.GetProperty("highestValue").GetDecimal());
                Assert.Contains(expected, new[] { (90m, 100m), (10m, 50m) });
                var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
                Assert.Equal((1u, expected.Item1, expected.Item2), (row.Version, row.LowestValue!.Value, row.HighestValue!.Value));
                Assert.True(row.LowestValue <= row.HighestValue);
            }
            finally
            {
                DisposeAll(answers);
            }
        }
    }

    /// <summary>An owner's copy (version 0) on a listing, and another original to replace it with.</summary>
    private async Task<(ListingParty Owner, Guid Listing, string Path, Guid Original, Guid Other)> CopyAndAnotherAsync()
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(2);
        await AttachOkAsync(owner.Client, path, ids[0]);
        return (owner, listing, path, ids[0], ids[1]);
    }

    // A replace first: the PATCH read the old copy, waits on the listing, and finds it replaced: 409
    // with the new copy's version; the new copy is never edited.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_AReplaceFirst_TheCopyPatchWaits_Then409_TheNewCopyNotEdited()
    {
        var (owner, listing, path, _, other) = await CopyAndAnotherAsync();
        Task<HttpResponseMessage>? patch = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            patch = EditCopyAsync(owner.Client, path, """{"name":"From the old copy","version":0}""");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(patch.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var replace = await AttachAsync(client, path, other))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(replace, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(patch);
        using (var waited = await patch)
            await AssertErrorAsync(waited, HttpStatusCode.Conflict, StrategyEndpoints.ChangedByAnother, 1u);

        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal([("TEST original 0", AttachedStrategy.ReasonReplaced), ("TEST original 1", (string?)null)], rows.Select(r => (r.Name, r.DetachReason)).ToArray());
        Assert.Null(rows[1].UpdatedAt);
    }

    // The PATCH first: the replace waits on the listing, then detaches the edited copy and makes the
    // new one from its original, at a higher version.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_TheCopyPatchFirst_TheReplaceWaits_ThenReplacesTheEditedCopy()
    {
        var (owner, listing, path, _, other) = await CopyAndAnotherAsync();
        Task<HttpResponseMessage>? replace = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            replace = AttachAsync(owner.Client, path, other);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(replace.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var patch = await EditCopyAsync(client, path, """{"name":"Edited first","version":0}"""))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(replace);
        using (var waited = await replace)
        {
            var copy = CopyIn(await JsonOfAsync(waited, HttpStatusCode.OK));
            Assert.Equal(("TEST original 1", 2u), (copy.GetProperty("name").GetString(), copy.GetProperty("version").GetUInt32()));
        }

        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.Equal([("Edited first", AttachedStrategy.ReasonReplaced), ("TEST original 1", (string?)null)], rows.Select(r => (r.Name, r.DetachReason)).ToArray());
    }

    // A detach first: the PATCH waits on the listing, then finds no live copy: 404.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_ADetachFirst_TheCopyPatchWaits_Then404NothingAttached()
    {
        var (owner, listing, path, _, _) = await CopyAndAnotherAsync();
        Task<HttpResponseMessage>? patch = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            patch = EditCopyAsync(owner.Client, path, """{"name":"Too late","version":0}""");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(patch.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var detach = await DetachAsync(client, path))
            Assert.Equal(HttpStatusCode.NoContent, detach.StatusCode);
        Assert.NotNull(patch);
        using (var waited = await patch)
            await AssertErrorAsync(waited, HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal(("TEST original 0", AttachedStrategy.ReasonDetached, (DateTimeOffset?)null), (row.Name, row.DetachReason, row.UpdatedAt));
    }

    // The PATCH first: the detach waits on the listing, then detaches the edited copy: 204.
    [PostgresOnlyFact]
    public async Task T21_25_PostgresOrdered_TheCopyPatchFirst_TheDetachWaits_Then204()
    {
        var (owner, listing, path, _, _) = await CopyAndAnotherAsync();
        Task<HttpResponseMessage>? detach = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            detach = DetachAsync(owner.Client, path);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(detach.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, owner);

        using (var patch = await EditCopyAsync(client, path, """{"name":"Edited first","version":0}"""))
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        Assert.NotNull(detach);
        using (var waited = await detach)
            Assert.Equal(HttpStatusCode.NoContent, waited.StatusCode);

        var row = Assert.Single(await SideRowsAsync(_factory, owner.Sub, listing));
        Assert.Equal(("Edited first", AttachedStrategy.ReasonDetached, 1u), (row.Name, row.DetachReason, row.Version));
    }

    // ---- T21-28 -------------------------------------------------------------------------------

    /// <summary>
    /// An owner's listing with no negotiation (so the operator may move it), two originals of
    /// theirs (the first attached there when <paramref name="attached"/>), a new owner, an admin
    /// session and the listing's edit token, read before any race starts.
    /// </summary>
    private async Task<(ListingParty Owner, Guid Listing, string Path, List<Guid> Originals, string NewOwner, Guid Session, string ETag)> MovableAsync(bool attached)
    {
        var (owner, listing, path, ids) = await ListingWithOriginalsAsync(2);
        if (attached)
            await AttachOkAsync(owner.Client, path, ids[0]);
        var newOwner = await ListingTestHarness.RegisterAsync(_factory, "strategy-new-owner");
        var session = await ListingTestHarness.AdminSessionAsync(_factory);
        var etag = await ListingTestHarness.AdminETagAsync(_factory, session, listing);
        return (owner, listing, path, ids, newOwner.Sub, session, etag);
    }

    /// <summary>The operator's owner move of the listing (E5) through <paramref name="host"/>.</summary>
    private static Task<HttpResponseMessage> MoveAsync(WebApplicationFactory<Program> host, Guid listing, string newOwner, Guid session, string etag)
        => ListingTestHarness.AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
            JsonSerializer.Serialize(new { ownerParticipantId = newOwner }), etag);

    private static async Task AssertMovedAsync(HttpResponseMessage move)
    {
        var text = await move.Content.ReadAsStringAsync();
        Assert.True(move.StatusCode == HttpStatusCode.OK, $"the move: {(int)move.StatusCode}: {text}");
    }

    /// <summary>After the move: the listing is the new owner's, and the old owner has no live copy there; every copy of theirs there detached as owner-moved, or replaced before it.</summary>
    private async Task<List<AttachedStrategy>> AssertNoLiveCopyOfTheOldOwnerAsync(ListingParty owner, Guid listing, string newOwner)
    {
        Assert.Equal(newOwner, (await ListingTestHarness.ListingAsync(_factory, listing)).OwnerParticipantId);
        var rows = await SideRowsAsync(_factory, owner.Sub, listing);
        Assert.DoesNotContain(rows, r => r.DetachedAt is null);
        Assert.All(rows, r => Assert.Contains(r.DetachReason, new[] { AttachedStrategy.ReasonOwnerMoved, AttachedStrategy.ReasonReplaced }));
        Assert.All(rows, r => Assert.True(r.DetachedAt >= r.AttachedAt));
        return rows;
    }

    // An attach first: it holds the listing's row inside its transaction when the move starts; the
    // move waits on the row, then claims it (the attach moved none of its columns) and detaches
    // the copy just made: owner-moved.
    [PostgresOnlyFact]
    public async Task T21_28_PostgresOrdered_AnAttachFirst_TheOwnerMoveWaits_ThenDetachesTheNewCopy()
    {
        var m = await MovableAsync(attached: false);
        Task<HttpResponseMessage>? move = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            move = MoveAsync(_factory, m.Listing, m.NewOwner, m.Session, m.ETag);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(move.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, m.Owner);

        Guid copyId;
        using (var attach = await AttachAsync(client, m.Path, m.Originals[0]))
            copyId = CopyIn(await JsonOfAsync(attach, HttpStatusCode.OK)).GetProperty("copyId").GetGuid();
        Assert.NotNull(move);
        using (var waited = await move)
            await AssertMovedAsync(waited);

        var row = Assert.Single(await AssertNoLiveCopyOfTheOldOwnerAsync(m.Owner, m.Listing, m.NewOwner));
        Assert.Equal((copyId, AttachedStrategy.ReasonOwnerMoved), (row.Id, row.DetachReason));
    }

    // The move first: it has claimed the listing and detached the old owner's copy inside its
    // transaction when the attach (of another original) starts; the attach waits on the listing's
    // row, then finds it no longer the caller's: 404 with no body, no copy made.
    [PostgresOnlyFact]
    public async Task T21_28_PostgresOrdered_TheOwnerMoveFirst_TheAttachWaits_Then404_NoCopyMade()
    {
        var m = await MovableAsync(attached: true);
        Task<HttpResponseMessage>? attach = null;
        await using var host = NegotiationDealHelper.WithAdminAfterClaim(_factory, async () =>
        {
            attach = AttachAsync(m.Owner.Client, m.Path, m.Originals[1]);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(attach.IsCompleted);
        });

        using (var move = await MoveAsync(host, m.Listing, m.NewOwner, m.Session, m.ETag))
            await AssertMovedAsync(move);
        Assert.NotNull(attach);
        using (var waited = await attach)
            await AssertBare404Async(waited);

        var row = Assert.Single(await AssertNoLiveCopyOfTheOldOwnerAsync(m.Owner, m.Listing, m.NewOwner));
        Assert.Equal((m.Originals[0], AttachedStrategy.ReasonOwnerMoved), (row.SourceStrategyId, row.DetachReason));
    }

    // A copy edit first: it holds the listing's row and has saved the copy when the move starts;
    // the move waits, then detaches the edited copy: owner-moved, the edit kept on the row.
    [PostgresOnlyFact]
    public async Task T21_28_PostgresOrdered_ACopyEditFirst_TheOwnerMoveWaits_ThenDetachesTheEditedCopy()
    {
        var m = await MovableAsync(attached: true);
        Task<HttpResponseMessage>? move = null;
        await using var host = WithUnitOfWork(afterWrite: async () =>
        {
            move = MoveAsync(_factory, m.Listing, m.NewOwner, m.Session, m.ETag);
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(move.IsCompleted);
        });
        using var client = ListingTestHarness.ClientOf(host, m.Owner);

        using (var patch = await EditCopyAsync(client, m.Path, """{"name":"Edited first","version":0}"""))
            Assert.Equal(1u, CopyIn(await JsonOfAsync(patch, HttpStatusCode.OK)).GetProperty("version").GetUInt32());
        Assert.NotNull(move);
        using (var waited = await move)
            await AssertMovedAsync(waited);

        var row = Assert.Single(await AssertNoLiveCopyOfTheOldOwnerAsync(m.Owner, m.Listing, m.NewOwner));
        Assert.Equal(("Edited first", 1u, AttachedStrategy.ReasonOwnerMoved), (row.Name, row.Version, row.DetachReason));
    }

    // The move first: the copy edit read the live copy before, then waits on the listing's row,
    // and finds the listing no longer the caller's: 404 with no body; the copy is not edited.
    [PostgresOnlyFact]
    public async Task T21_28_PostgresOrdered_TheOwnerMoveFirst_TheCopyEditWaits_Then404_TheCopyNotEdited()
    {
        var m = await MovableAsync(attached: true);
        Task<HttpResponseMessage>? patch = null;
        await using var host = NegotiationDealHelper.WithAdminAfterClaim(_factory, async () =>
        {
            patch = EditCopyAsync(m.Owner.Client, m.Path, """{"name":"Too late","version":0}""");
            await ListingTestHarness.WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(patch.IsCompleted);
        });

        using (var move = await MoveAsync(host, m.Listing, m.NewOwner, m.Session, m.ETag))
            await AssertMovedAsync(move);
        Assert.NotNull(patch);
        using (var waited = await patch)
            await AssertBare404Async(waited);

        var row = Assert.Single(await AssertNoLiveCopyOfTheOldOwnerAsync(m.Owner, m.Listing, m.NewOwner));
        Assert.Equal(("TEST original 0", 0u, (DateTimeOffset?)null, AttachedStrategy.ReasonOwnerMoved), (row.Name, row.Version, row.UpdatedAt, row.DetachReason));
    }

    // Together, several times: an attach (replacing the live copy) or a copy edit, sent with the
    // move. The move always lands; the attach or the edit is 200 or 404; no live copy of the old
    // owner remains.
    [PostgresOnlyFact]
    public async Task T21_28_AnAttachOrACopyEditAndTheOwnerMove_Together_NoLiveCopyOfTheOldOwnerRemains()
    {
        for (var round = 0; round < Rounds; round++)
        {
            foreach (var edit in new[] { false, true })
            {
                var m = await MovableAsync(attached: true);
                var answers = await TogetherAsync(
                [
                    edit
                        ? () => EditCopyAsync(m.Owner.Client, m.Path, """{"name":"Edited together","version":0}""")
                        : () => AttachAsync(m.Owner.Client, m.Path, m.Originals[1]),
                    () => MoveAsync(_factory, m.Listing, m.NewOwner, m.Session, m.ETag)
                ]);
                try
                {
                    Assert.Contains(answers[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound });
                    if (answers[0].StatusCode == HttpStatusCode.NotFound)
                    {
                        var text = await answers[0].Content.ReadAsStringAsync();
                        // The edit checks the target and reads the live copy before its transaction,
                        // in two statements: a move that commits between them leaves the target
                        // still the caller's and the copy detached, so the edit's 404 is the one
                        // with "No strategy is attached here." (correctness review C1). An attach
                        // reads nothing outside its transaction: always the bare 404.
                        if (edit && text.Length > 0)
                            await AssertErrorAsync(answers[0], HttpStatusCode.NotFound, StrategyCopyEndpoints.NothingAttached);
                        else
                            await AssertBare404Async(answers[0]);
                    }

                    await AssertMovedAsync(answers[1]);
                    var rows = await AssertNoLiveCopyOfTheOldOwnerAsync(m.Owner, m.Listing, m.NewOwner);
                    Assert.Equal(edit || answers[0].StatusCode == HttpStatusCode.NotFound ? 1 : 2, rows.Count);
                    Assert.Equal(AttachedStrategy.ReasonOwnerMoved, rows[^1].DetachReason);
                }
                finally
                {
                    DisposeAll(answers);
                }
            }
        }
    }

    /// <summary>The same host and store, with the engine's unit of work wrapped: <paramref name="afterWrite"/> runs inside the transaction, once the write has succeeded and before it commits.</summary>
    private WebApplicationFactory<Program> WithUnitOfWork(Func<Task> afterWrite)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()), afterWrite));
        }));

    private sealed class HookedUnitOfWork(IEngineUnitOfWork inner, Func<Task> afterWrite) : IEngineUnitOfWork
    {
        public Task<bool> ExecuteAsync(Func<CancellationToken, Task<bool>> writeAsync, CancellationToken cancellationToken = default)
            => inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write)
                        await afterWrite();
                    return write;
                },
                cancellationToken);
    }
}

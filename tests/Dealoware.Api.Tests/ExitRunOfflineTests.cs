using System.Text.Json;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-01 (task document 4): the exit-run tool's whole run passes against the engine in process,
/// with a local receiver reached through T17's test hooks, on SQLite and (in CI's PostgreSQL job)
/// on PostgreSQL. The tool runs as the command line runs it, with short waits; the receiver runs
/// the delivery pass whenever the tool reads it. Passing C13 and C19 confirms task document 2.5's
/// event table against the engine; the counts below pin it again.
/// </summary>
[Collection("WebAppTests")]
public sealed class ExitRunOfflineTests(IsolatedWebApplicationFactory factory, ITestOutputHelper output)
{
    [Fact]
    public async Task T19_01_TheWholeRunPasses_AndEveryAddressGetsTheTable()
    {
        var run = await ExitRunInProcess.RunAsync(factory);
        output.WriteLine(run.Output);
        output.WriteLine(run.RecordText);

        Assert.True(run.ExitCode == 0, "The run did not pass:\n" + run.RecordText + "\n" + run.Output);
        foreach (var check in run.Record.GetProperty("checks").EnumerateArray())
            Assert.Equal("passed", check.GetProperty("result").GetString());
        Assert.Equal("passed", run.Record.GetProperty("outcome").GetString());

        // Task document 2.5's table: per address, the events and the one challenge.
        var messages = run.Record.GetProperty("messages").EnumerateArray().ToList();
        int Count(string address, string kind, string? type = null) => messages.Count(m => m.GetProperty("address").GetString() == address && m.GetProperty("kind").GetString() == kind
                                                                                          && (type is null || (m.TryGetProperty("type", out var t) && t.GetString() == type)));
        // T63f (T63-30): each start adds parameters-needed to each side's owner alone, one per
        // negotiation at each address.
        Assert.Equal(5 + 6 + 8 + 2, Count("seller", "dealoware.event"));
        Assert.Equal(5 + 6, Count("buyer", "dealoware.event"));
        Assert.Equal(8, Count("buyer2", "dealoware.event"));
        Assert.Equal(3, Count("seller", "dealoware.event", "parameters-needed"));
        Assert.Equal(2, Count("buyer", "dealoware.event", "parameters-needed"));
        Assert.Equal(1, Count("buyer2", "dealoware.event", "parameters-needed"));
        foreach (var address in new[] { "seller", "buyer", "buyer2" })
            Assert.Equal(1, Count(address, "dealoware.challenge"));

        // The receiver's read (2.3) was followed page by page: its pages here are shorter than the
        // tool asks for, as the real receiver's may be.
        output.WriteLine($"The receiver: {run.ReceiverReads} reads in {run.ReceiverPages} pages.");
        Assert.True(run.ReceiverPages > run.ReceiverReads, "The tool never read a second page.");

        // The record holds the IDs the run made, and the key that signed the deal.
        var ids = run.Record.GetProperty("ids");
        foreach (var name in new[] { "sellerSub", "buyerSub", "buyer2Sub", "listing", "strategy", "n0", "n1", "n2", "o1", "o2", "p1", "p2", "sellerCallback", "buyerCallback", "buyer2Callback" })
            Assert.True(ids.TryGetProperty(name, out _), $"The record holds no {name}.");
        Assert.Equal(TestEventSigningKey.KeyId, run.Record.GetProperty("dealKeyId").GetString());
        Assert.Contains("\"kind\":\"dealoware.deal\"", run.Record.GetProperty("deal").GetString());

        // Request keys (2.4): each t19-{run ID}-{step}-{n}, each used once, but for the two deliberate
        // repeats: N1's start sent again in step 10, and the accept sent twice in step 11.
        var runId = run.Record.GetProperty("runId").GetString()!;
        var keyed = run.EngineRequests.Where(r => r.RequestKey is not null).ToList();
        Assert.NotEmpty(keyed);
        Assert.All(keyed, r => Assert.Matches($"^t19-{runId}-[0-9]+-[0-9]+$", r.RequestKey!));
        Assert.All(keyed, r => Assert.Equal("POST", r.Method));
        var repeated = keyed.GroupBy(r => r.RequestKey).Where(g => g.Count() > 1).ToList();
        Assert.Equal(2, repeated.Count);
        Assert.All(repeated, g => Assert.Equal(2, g.Count()));
        Assert.Contains(repeated, g => g.Key!.StartsWith($"t19-{runId}-9-", StringComparison.Ordinal) && g.All(r => r.Path == "/negotiations"));
        Assert.Contains(repeated, g => g.Key!.StartsWith($"t19-{runId}-11-", StringComparison.Ordinal) && g.All(r => r.Path.EndsWith("/accept", StringComparison.Ordinal)));

        // The run's size within T18's limits (2.6): at most 40 changing calls per participant
        // (T18: 120 a minute), at most 15 searches each, about 160 requests to the engine in all.
        var byKey = run.EngineRequests.Where(r => r.Authorization is not null).GroupBy(r => r.Authorization).ToList();
        Assert.Equal(3, byKey.Count);
        foreach (var participant in byKey)
        {
            var changing = participant.Count(r => r.Method is "POST" or "PUT" or "PATCH" or "DELETE");
            var searches = participant.Count(r => r.Path.StartsWith("/search/", StringComparison.Ordinal));
            output.WriteLine($"A participant: {participant.Count()} requests, {changing} changing, {searches} searches.");
            Assert.InRange(changing, 1, 40);
            Assert.InRange(searches, 0, 15);
        }
        output.WriteLine($"All: {run.EngineRequests.Count} requests to the engine.");
        Assert.InRange(run.EngineRequests.Count, 1, 200);
    }

    [Fact]
    public async Task AListingThatNeverAppearsInSearch_Stops_AfterExactly15Searches_AtC06()
    {
        var run = await ExitRunInProcess.RunAsync(factory, instead: r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/search/artifacts"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"query":"x","results":[],"totalCount":0,"nextCursor":null}""", System.Text.Encoding.UTF8, "application/json"),
            }
            : null);
        output.WriteLine(run.Output);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(15, run.EngineRequests.Count(r => r.Path.StartsWith("/search/artifacts", StringComparison.Ordinal)));
        var c06 = run.Record.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C06");
        Assert.Equal("failed", c06.GetProperty("result").GetString());
        Assert.Contains("15 searches", c06.GetProperty("reason").GetString());
        // Clean-up removed the listing the run made.
        var listing = run.Record.GetProperty("ids").GetProperty("listing").GetString();
        Assert.Contains(run.EngineRequests, r => r.Method == "DELETE" && r.Path == $"/artifacts/{listing}");
    }
}

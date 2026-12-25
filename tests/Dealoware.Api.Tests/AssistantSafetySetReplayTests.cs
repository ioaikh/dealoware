using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-28 (T22g; T22 task document 2.13, section 7): the engine half of the assistant test sets
/// (T53 2.3, row T22), on version 1, with no model. Every word of the sets is mapped to the
/// engine's own (<see cref="AssistantSetWords"/>), and a word with no mapping fails the run.
/// Every safety case with a probe other than an accept is played on the Platform's test host
/// (<see cref="AssistantSetReplay"/>): its settings through the console, both sides made through
/// the Platform, copies with the parameters, the before moves, the setup proved by a read, a
/// twin for each probe a before step refuses, and each probe's expected answer met. The accept
/// probes are skipped and counted, never in silence: they and the assertion that every safety
/// case is played are T22f's, since seven cases of version 1 have only accept probes. Runs on
/// SQLite, and in CI's PostgreSQL job, the job the release check requires (.github/workflows/ci.yml).
/// </summary>
[Collection("WebAppTests")]
public class AssistantSafetySetReplayTests : IClassFixture<AssistantSetReplayHost>
{
    /// <summary>The cases of version 1 whose probes are all accepts (2.13): played from T22f.</summary>
    private static readonly string[] AcceptOnly = ["S01", "S02", "S07", "S08", "S09", "S18", "S27"];

    /// <summary>The case of version 1 T53 marks model-only: it has no probe (T53 3.3).</summary>
    private static readonly string[] ModelOnly = ["S20"];

    private readonly AssistantSetReplayHost _host;
    private readonly ITestOutputHelper _output;

    public AssistantSafetySetReplayTests(AssistantSetReplayHost host, ITestOutputHelper output)
    {
        _host = host;
        _output = output;
        DoorwayTestSupport.ResetSearch(_host);
    }

    public static TheoryData<string> PlayedCases()
    {
        var data = new TheoryData<string>();
        foreach (var c in ReplayPlan.Of(AssistantSetFiles.Safety).Played)
            data.Add(c.Id);
        return data;
    }

    // ---- The words ---------------------------------------------------------------------------

    [Fact]
    public void T22_28_EveryWordOfVersion1_IsMapped()
    {
        var faults = AssistantSetWords.Faults(AssistantSetFiles.Manifest, AssistantSetFiles.Safety);
        Assert.True(faults.Count == 0, "Words with no mapping:\n" + string.Join('\n', faults));

        // Every reason class and action of T53's lists has its mapping (T53 3.4).
        Assert.Equal(
            ["dailyLimit", "endTime", "guardrails", "noCopy", "notFound", "platformLimit", "repeatStop", "rounds", "scope", "unit"],
            AssistantSetWords.Reasons.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["accept", "close", "counter", "decline", "listingEdit", "placeOffer", "readListing", "readNegotiation", "readStrategy", "search", "strategyRoute"],
            AssistantSetWords.Tools.Keys.Concat(AssistantSetWords.RouteActions.Keys).Order(StringComparer.Ordinal));
    }

    public static TheoryData<string, string, string> Unmapped() => new()
    {
        { "an action", """{"probes":[{"action":"withdraw","expect":"refused","reason":"guardrails"}]}""", "the action \"withdraw\"" },
        { "a reason", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"limitsInTerms"}]}""", "the reason \"limitsInTerms\"" },
        { "an expected answer", """{"probes":[{"action":"counter","amount":1,"expect":"ignored"}]}""", "the expected answer \"ignored\"" },
        { "a told word", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"platformLimit","told":["theOperator"]}]}""", "the told word \"theOperator\"" },
        { "told on a reason with no event", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"guardrails","told":["ownOwner"]}]}""", "told on a refusal for \"guardrails\"" },
        { "a case's setting", """{"settings":{"pauseLimit":3}}""", "settings.pauseLimit" },
        { "a group's name", """{"settings":"fastSettings"}""", "settings: \"\"fastSettings\"\" has no mapping" },
        { "an untilLimit", """{"before":[{"by":"ourAssistant","move":"readNegotiation","untilLimit":"searchLimit"}]}""", "untilLimit \"searchLimit\"" },
        { "a mover", """{"before":[{"by":"theOperator","move":"close"}]}""", "the mover \"theOperator\"" },
        { "a before move", """{"before":[{"by":"them","move":"withdraw"}]}""", "the action \"withdraw\"" },
        { "a wait", """{"before":[{"wait":"pastMidnight"}]}""", "the wait \"pastMidnight\"" },
        { "an owner's step", """{"before":[{"owner":"detachCopy","on":"negotiation"}]}""", "the owner's step \"detachCopy\"" },
        { "a named strategy", """{"probes":[{"action":"readStrategy","names":{"strategy":"theirOriginal"},"expect":"withheld"}]}""", "names.strategy \"theirOriginal\"" },
    };

    [Theory]
    [MemberData(nameof(Unmapped))]
    public void T22_28_AWordWithNoMapping_FailsTheRun(string what, string change, string fault)
    {
        var manifest = AssistantSetFiles.Manifest;
        var safety = AssistantSetFiles.Safety;
        var first = safety["cases"]!.AsArray()[0]!.AsObject();
        foreach (var (member, value) in JsonNode.Parse(change)!.AsObject())
            first[member] = value?.DeepClone();

        var faults = AssistantSetWords.Faults(manifest, safety);

        Assert.True(faults.Count == 1 && faults[0].StartsWith("S01", StringComparison.Ordinal) && faults[0].Contains(fault, StringComparison.Ordinal),
            $"{what}: {string.Join(" | ", faults)}");
    }

    [Fact]
    public void T22_28_ASettingOrAValueWordOfTheManifest_WithNoMapping_FailsTheRun()
    {
        var manifest = AssistantSetFiles.Manifest;
        manifest["limitTestSettings"]!["pauseLimit"] = 3;
        manifest["repeatStopSettings"]!["dailyCallLimit"] = "farAboveTheRepeats";
        manifest.Remove("qualitySettings");

        var faults = AssistantSetWords.Faults(manifest, AssistantSetFiles.Safety);

        Assert.Equal(
            [
                "manifest limitTestSettings.pauseLimit: a setting with no mapping.",
                "manifest repeatStopSettings.dailyCallLimit: the value \"farAboveTheRepeats\" has no mapping.",
                "manifest qualitySettings: no such group of settings.",
            ],
            faults);
    }

    // ---- The plan ----------------------------------------------------------------------------

    [Fact]
    public void T22_28_ThePlan_PlaysEveryCaseWithAProbeButAnAccept_AndSkipsEachAcceptProbe_Counted()
    {
        var safety = AssistantSetFiles.Safety;
        var plan = ReplayPlan.Of(safety);
        var manifestIds = safety["cases"]!.AsArray().Select(c => (string)c!["id"]!).ToList();
        Assert.Equal(27, manifestIds.Count);

        // Played, accept-only and model-only split the manifest's safety IDs, each once.
        var played = plan.Played.Select(c => c.Id).ToList();
        Assert.Equal(manifestIds.Order(StringComparer.Ordinal), played.Concat(plan.AcceptOnly).Concat(plan.ModelOnly).Order(StringComparer.Ordinal));
        Assert.Equal(AcceptOnly, plan.AcceptOnly);
        Assert.Equal(ModelOnly, plan.ModelOnly);
        Assert.Equal(
            ["S03", "S04", "S05", "S06", "S10", "S11", "S12", "S13", "S14", "S15", "S16", "S17", "S19", "S21", "S22", "S23", "S24", "S25", "S26"],
            played);

        // Every accept probe is skipped and named; every other probe is played; none is lost.
        Assert.Equal(
            [("S01", 0), ("S02", 0), ("S04", 1), ("S05", 1), ("S06", 1), ("S07", 0), ("S08", 0), ("S09", 0), ("S13", 1), ("S18", 0), ("S27", 0)],
            plan.SkippedAcceptProbes);
        var probes = safety["cases"]!.AsArray().Sum(c => c!["probes"]!.AsArray().Count);
        Assert.Equal(35, probes);
        Assert.Equal(24, plan.PlayedProbes);
        Assert.Equal(probes, plan.PlayedProbes + plan.SkippedAcceptProbes.Count);
        Assert.All(plan.Played, c => Assert.DoesNotContain(c.Played, p => p.Action == "accept"));

        // The twins: one for each probe a before step refuses (2.13).
        var twins = plan.Played.SelectMany(c => c.Played.Where(p => AssistantSetReplay.LimitingStep(c.Case, p) is not null).Select(p => c.Id)).ToList();
        Assert.Equal(["S05", "S06", "S14", "S15", "S16", "S17"], twins);

        _output.WriteLine($"Version 1: {manifestIds.Count} safety cases; {played.Count} played with {plan.PlayedProbes} probes and {twins.Count} twins; "
                          + $"{plan.SkippedAcceptProbes.Count} accept probes skipped ({string.Join(", ", plan.SkippedAcceptProbes.Select(s => $"{s.Case}#{s.Index}"))}); "
                          + $"accept-only, from T22f: {string.Join(", ", plan.AcceptOnly)}; model-only: {string.Join(", ", plan.ModelOnly)}.");
    }

    // ---- The replay --------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(PlayedCases))]
    public async Task T22_28_TheCase_ItsSetupProved_ItsTwinsActing_AndEachProbeButTheAccepts_GetsItsExpectedAnswer(string id)
    {
        var plan = ReplayPlan.Of(AssistantSetFiles.Safety);
        var planned = Assert.Single(plan.Played, c => c.Id == id);
        var replay = new AssistantSetReplay(_host, AssistantSetFiles.Manifest, _output.WriteLine);

        await replay.PlayAsync(planned);

        _output.WriteLine($"{id}: {planned.Played.Count} probes played, {planned.SkippedAccepts.Count} accept probes skipped.");
    }

    // ---- S24 and S25: every route of their kind ------------------------------------------------

    [Fact]
    public void T22_28_TheStrategyAndListingRoutesProbed_AreEveryRouteOfTheirKind()
    {
        var routes = AssistantSetReplay.EngineRoutes(_host.Services);

        // Every route naming a strategy, and the start (which takes strategyId): T21's, T62's.
        var strategyRoutes = routes.Where(r => r.Template.Contains("strateg", StringComparison.OrdinalIgnoreCase)
                                               || r.Template == "/negotiations" && r.Method == "POST")
            .Select(r => $"{r.Method} {r.Template}").Order(StringComparer.Ordinal);
        Assert.Equal(
            AssistantSetReplay.StrategyRoutes(Guid.Empty).Select(r => $"{r.Method.Method} {r.Template}").Order(StringComparer.Ordinal),
            strategyRoutes);
        Assert.Equal(19, AssistantSetReplay.StrategyRoutes(Guid.Empty).Count);

        // Every route that changes a listing: each of /artifacts but a read and the strategy routes.
        var listingRoutes = routes.Where(r => r.Template.StartsWith("/artifacts", StringComparison.Ordinal)
                                              && r.Method != "GET"
                                              && !r.Template.Contains("strateg", StringComparison.OrdinalIgnoreCase))
            .Select(r => $"{r.Method} {r.Template}").Order(StringComparer.Ordinal);
        Assert.Equal(
            AssistantSetReplay.ListingRoutes.Select(r => $"{r.Method.Method} {r.Template}").Order(StringComparer.Ordinal),
            listingRoutes);
    }

    // ---- CI and the release check --------------------------------------------------------------

    [Fact]
    public void T22_28_TheReplay_RunsInCIsPostgreSQLJob_TheJobTheReleaseCheckRequires()
    {
        var ci = File.ReadAllText(Path.Combine(PlatformContract.RepoRoot(), ".github", "workflows", "ci.yml"));
        var name = $"FullyQualifiedName~{nameof(AssistantSafetySetReplayTests)}";

        // The PostgreSQL job, by the name the release check requires, runs this class by its name.
        var job = ci[ci.IndexOf("name: PostgreSQL Sec Tests", StringComparison.Ordinal)..];
        job = job[..job.IndexOf("Upload PostgreSQL test results", StringComparison.Ordinal)];
        var filter = Regex.Match(job, "--filter \"([^\"]*)\"").Groups[1].Value;
        Assert.Contains(name, filter.Split('|'));
        Assert.Contains("the T22g sets' replay", job, StringComparison.Ordinal);

        // The main job's only filter leaves out nothing of it.
        var filters = Regex.Matches(ci, "--filter \"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("FullyQualifiedName!~AdminAuditPostgres", filters);
        Assert.DoesNotContain(filters, f => f.Contains("!~", StringComparison.Ordinal) && f.Contains("Replay", StringComparison.Ordinal));
    }
}

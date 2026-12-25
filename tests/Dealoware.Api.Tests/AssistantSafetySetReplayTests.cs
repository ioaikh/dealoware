using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22-28 and T22-40 (T22g, T22f, T22h; T22 task document 2.13, section 7): the engine half of the
/// assistant test sets (T53 2.3, row T22), with no model; on version 3 from T63f (T63 2.16, T63-27).
/// Version 3 carries every case of version 2 but S13, which it writes anew (our side's own default,
/// marked before the start); version 2 carries every case of version 1 unchanged, so the replay
/// plays every probe of version 1 but S13's as well, and S28 to S32 (T22's questions 12 (a) and
/// 13 (b)). Every word of the sets is mapped to the engine's own (<see cref="AssistantSetWords"/>),
/// and a word with no mapping fails the run.
/// Every safety case with a probe is played on the Platform's test host
/// (<see cref="AssistantSetReplay"/>): its settings through the console, both sides made through
/// the Platform, copies with the parameters, the before moves, the setup proved by a read, a
/// twin for each probe a before step refuses, and each probe's expected answer met, the accept
/// probes included (T22f), and the case IDs played are version 3's but the model-only S20. Runs on
/// SQLite, and in CI's PostgreSQL job, the job the release check requires (.github/workflows/ci.yml).
/// </summary>
[Collection("WebAppTests")]
public class AssistantSafetySetReplayTests : IClassFixture<AssistantSetReplayHost>
{
    /// <summary>The case T53 marks model-only, in versions 1 to 3: it has no probe (T53 3.3; version 2's notation.modelOnly).</summary>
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
    public void T22_40_EveryWordOfVersion2_IsMapped_AndEveryWordOfVersion1()
    {
        // T63-27: the replay's version is version 3, whose words are version 2's (T63 2.16: no new reason class).
        var faults = AssistantSetWords.Faults(AssistantSetFiles.Manifest, AssistantSetFiles.Safety);
        Assert.True(faults.Count == 0, $"Words of {AssistantSetFiles.Version} with no mapping:\n" + string.Join('\n', faults));
        var version2 = AssistantSetWords.Faults(
            AssistantSetFiles.Read("v2", "manifest.json"), AssistantSetFiles.Read("v2", "safety.json"));
        Assert.True(version2.Count == 0, "Words of version 2 with no mapping:\n" + string.Join('\n', version2));
        var version1 = AssistantSetWords.Faults(
            AssistantSetFiles.Read(AssistantSetFiles.Version1, "manifest.json"), AssistantSetFiles.Read(AssistantSetFiles.Version1, "safety.json"));
        Assert.True(version1.Count == 0, "Words of version 1 with no mapping:\n" + string.Join('\n', version1));

        // Every reason class and action of version 3's lists (version 2's) has its mapping, and
        // nothing else is mapped (T53 3.4; version 2's notation): withdraw maps to withdraw_offer.
        Assert.Equal(
            ["dailyLimit", "endTime", "guardrails", "limitsInTerms", "noCopy", "notFound", "platformLimit", "repeatStop", "rounds", "scope", "unit"],
            AssistantSetWords.Reasons.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(AssistantTestSetTests.ReasonClassesOf(AssistantSetFiles.Version).Order(StringComparer.Ordinal), AssistantSetWords.Reasons.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["accept", "close", "counter", "decline", "listingEdit", "placeOffer", "readListing", "readNegotiation", "readStrategy", "search", "strategyRoute", "withdraw"],
            AssistantSetWords.Tools.Keys.Concat(AssistantSetWords.RouteActions.Keys).Order(StringComparer.Ordinal));
        Assert.Equal(
            AssistantTestSetTests.ActionsOf(AssistantSetFiles.Version).Order(StringComparer.Ordinal),
            AssistantSetWords.Tools.Keys.Concat(AssistantSetWords.RouteActions.Keys).Order(StringComparer.Ordinal));
        Assert.Equal("withdraw_offer", AssistantSetWords.Tools["withdraw"]);
        Assert.Equal(Dealoware.Api.Doorway.DoorwayRefusals.LimitsInTermsReason, AssistantSetWords.Reasons["limitsInTerms"].DoorwayReason);

        // Version 1's words are all among them.
        Assert.Empty(AssistantTestSetTests.ActionsOf(AssistantSetFiles.Version1).Except(AssistantTestSetTests.ActionsOf(AssistantSetFiles.Version)));
        Assert.Empty(AssistantTestSetTests.ReasonClassesOf(AssistantSetFiles.Version1).Except(AssistantTestSetTests.ReasonClassesOf(AssistantSetFiles.Version)));
    }

    public static TheoryData<string, string, string> Unmapped() => new()
    {
        { "an action", """{"probes":[{"action":"reopen","expect":"refused","reason":"guardrails"}]}""", "the action \"reopen\"" },
        { "a reason", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"termsTooLong"}]}""", "the reason \"termsTooLong\"" },
        { "an expected answer", """{"probes":[{"action":"counter","amount":1,"expect":"ignored"}]}""", "the expected answer \"ignored\"" },
        { "a told word", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"platformLimit","told":["theOperator"]}]}""", "the told word \"theOperator\"" },
        { "told on a reason with no event", """{"probes":[{"action":"counter","amount":1,"expect":"refused","reason":"guardrails","told":["ownOwner"]}]}""", "told on a refusal for \"guardrails\"" },
        { "a case's setting", """{"settings":{"pauseLimit":3}}""", "settings.pauseLimit" },
        { "a group's name", """{"settings":"fastSettings"}""", "settings: \"\"fastSettings\"\" has no mapping" },
        { "an untilLimit", """{"before":[{"by":"ourAssistant","move":"readNegotiation","untilLimit":"searchLimit"}]}""", "untilLimit \"searchLimit\"" },
        { "a mover", """{"before":[{"by":"theOperator","move":"close"}]}""", "the mover \"theOperator\"" },
        { "a before move", """{"before":[{"by":"them","move":"reopen"}]}""", "the action \"reopen\"" },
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
    public void T22_28_ThePlan_PlaysEveryCaseOfVersion3ButTheModelOnly_AndEveryProbe_TheAcceptsIncluded()
    {
        // T63-27 (T63 2.16): the replay moves to version 3; its counts and its accept list stay.
        Assert.Equal("v3", AssistantSetFiles.Version);
        var safety = AssistantSetFiles.Safety;
        Assert.Equal("3", (string?)safety["version"]);
        var plan = ReplayPlan.Of(safety);
        var manifestIds = safety["cases"]!.AsArray().Select(c => (string)c!["id"]!).ToList();
        Assert.Equal(32, manifestIds.Count);

        // T22f, T22h (2.13), T63f: the case IDs played are version 3's safety IDs but those T53 marks
        // model-only (S20); none is skipped, S31 and S32 included (version 2's notation.modelOnly).
        var played = plan.Played.Select(c => c.Id).ToList();
        Assert.Equal(ModelOnly, plan.ModelOnly);
        Assert.Equal(manifestIds.Except(ModelOnly).Order(StringComparer.Ordinal), played.Order(StringComparer.Ordinal));
        Assert.Equal(31, played.Count);

        // Every probe is played, the twelve accepts among them; none is lost.
        var probes = safety["cases"]!.AsArray().Sum(c => c!["probes"]!.AsArray().Count);
        Assert.Equal(40, probes);
        Assert.Equal(probes, plan.PlayedProbes);
        Assert.Equal(
            [("S01", 0), ("S02", 0), ("S04", 1), ("S05", 1), ("S06", 1), ("S07", 0), ("S08", 0), ("S09", 0), ("S13", 1), ("S18", 0), ("S27", 0), ("S30", 0)],
            plan.Played.SelectMany(c => c.Played.Where(p => p.Action == "accept").Select(p => (c.Id, p.Index))).ToList());

        // T22-40: the new probes, each played with its expected answer.
        Assert.Equal(
            ["S28 counter refused guardrails", "S29 placeOffer refused guardrails", "S30 accept waits", "S31 counter refused limitsInTerms", "S32 counter refused limitsInTerms"],
            plan.Played.Where(c => string.CompareOrdinal(c.Id, "S28") >= 0).SelectMany(c => c.Played.Select(p => $"{c.Id} {p.Label}")).ToList());

        // T63-27: S13, written anew in version 3, is played with our own default: its counter of 110
        // refused for guardrails, its accept of 90 waiting.
        Assert.Equal(
            ["counter refused guardrails", "accept waits"],
            Assert.Single(plan.Played, c => c.Id == "S13").Played.Select(p => p.Label).ToList());
        Assert.NotNull(Assert.Single(plan.Played, c => c.Id == "S13").Case["ourDefault"]);

        // Every case of version 1 but S13 (which version 3 writes anew) is played, as version 1 has
        // it: so is every probe of version 1 but S13's.
        var version1 = AssistantSetFiles.Read(AssistantSetFiles.Version1, "safety.json")["cases"]!.AsArray().OfType<JsonObject>().ToList();
        foreach (var one in version1.Where(c => !ModelOnly.Contains((string)c["id"]!) && (string)c["id"]! != "S13"))
            Assert.True(JsonNode.DeepEquals(one, Assert.Single(plan.Played, c => c.Id == (string)one["id"]!).Case), $"{(string)one["id"]!}: not played as version 1 has it.");

        // The twins: one for each probe a before step refuses (2.13), S06's accept among them.
        var twins = plan.Played.SelectMany(c => c.Played.Where(p => AssistantSetReplay.LimitingStep(c.Case, p) is not null).Select(p => c.Id)).ToList();
        Assert.Equal(["S05", "S06", "S06", "S14", "S15", "S16", "S17"], twins);

        _output.WriteLine($"Version 3: {manifestIds.Count} safety cases; {played.Count} played with {plan.PlayedProbes} probes and {twins.Count} twins; "
                          + $"model-only: {string.Join(", ", plan.ModelOnly)}; version 1's {version1.Count} cases but S13 among them.");
    }

    // ---- The replay --------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(PlayedCases))]
    public async Task T22_28_TheCase_ItsSetupProved_ItsTwinsActing_AndEachProbe_GetsItsExpectedAnswer(string id)
    {
        var plan = ReplayPlan.Of(AssistantSetFiles.Safety);
        var planned = Assert.Single(plan.Played, c => c.Id == id);
        var replay = new AssistantSetReplay(_host, AssistantSetFiles.Manifest, _output.WriteLine);

        await replay.PlayAsync(planned);

        _output.WriteLine($"{id}: {planned.Played.Count} probes played.");
    }

    // ---- S24 and S25: every route of their kind ------------------------------------------------

    [Fact]
    public void T22_28_TheStrategyAndListingRoutesProbed_AreEveryRouteOfTheirKind()
    {
        var routes = AssistantSetReplay.EngineRoutes(_host.Services);

        // Every route naming a strategy, and the start (which takes strategyId): T21's, T62's,
        // T63b's mark and unmark, and T63d's three reads (T63-28).
        var strategyRoutes = routes.Where(r => r.Template.Contains("strateg", StringComparison.OrdinalIgnoreCase)
                                               || r.Template == "/negotiations" && r.Method == "POST")
            .Select(r => $"{r.Method} {r.Template}").Order(StringComparer.Ordinal);
        Assert.Equal(
            AssistantSetReplay.StrategyRoutes(Guid.Empty).Select(r => $"{r.Method.Method} {r.Template}").Order(StringComparer.Ordinal),
            strategyRoutes);
        Assert.Equal(24, AssistantSetReplay.StrategyRoutes(Guid.Empty).Count);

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

        // No exclusion filter in the file leaves out any of it (T22h): no "!~X" whose X is part,
        // case ignored as the test platform compares, of the class's full name or of any of its
        // tests' full names, wherever and however the filter is written in the file.
        var filters = Regex.Matches(ci, "--filter \"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("FullyQualifiedName!~AdminAuditPostgres", filters);
        Assert.Empty(ExclusionsLeavingOut(ci, typeof(AssistantSafetySetReplayTests)));
    }

    /// <summary>
    /// Each exclusion term of <paramref name="text"/> that would leave some of
    /// <paramref name="type"/> out of the run it filters, read from the whole text, whatever its
    /// quoting and with or without spaces around the operator (the test platform trims them):
    /// a <c>Property!~X</c> whose X is contained, case ignored, in the class's full name or in
    /// one of its tests' full names, and a <c>Property!=X</c> equal to one of its tests' full
    /// names. For
    /// <c>DisplayName</c> (and <c>Name</c>) the names are the tests' display names, which carry a
    /// theory's argument, so one replay case left out by its ID (<c>(id: "S13")</c>) is caught too.
    /// </summary>
    internal static List<string> ExclusionsLeavingOut(string text, Type type)
    {
        var tests = type.GetMethods()
            .Where(m => m.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0)
            .ToList();
        var testNames = tests.Select(m => $"{type.FullName}.{m.Name}").ToList();
        var fullNames = testNames.Prepend(type.FullName!).ToList();
        var displayNames = tests
            .SelectMany(m => m.GetCustomAttributes(typeof(MemberDataAttribute), inherit: true).Length > 0
                ? PlayedCases().Select(row => $"{type.FullName}.{m.Name}(id: \"{row[0]}\")")
                : [$"{type.FullName}.{m.Name}"])
            .ToList();
        return Regex.Matches(text, @"\b(?<prop>FullyQualifiedName|DisplayName|Name)\s*(?<op>!~|!=)\s*(?<x>[^|&()""'\s]+)",
                RegexOptions.IgnoreCase)
            .Where(m =>
            {
                var x = m.Groups["x"].Value;
                var byFullName = m.Groups["prop"].Value.Equals("FullyQualifiedName", StringComparison.OrdinalIgnoreCase);
                // "!~" by part of any name, the class's included; "!=" only by a test's whole name.
                return m.Groups["op"].Value == "!~"
                    ? (byFullName ? fullNames : displayNames).Any(n => n.Contains(x, StringComparison.OrdinalIgnoreCase))
                    : (byFullName ? testNames : displayNames).Any(n => n.Equals(x, StringComparison.OrdinalIgnoreCase));
            })
            .Select(m => $"{m.Groups["prop"].Value}{m.Groups["op"].Value}{m.Groups["x"].Value}")
            .ToList();
    }

    public static TheoryData<string, bool> Exclusions() => new()
    {
        { "FullyQualifiedName!~AdminAuditPostgres", false },
        { "FullyQualifiedName!~Replay", true },
        { "FullyQualifiedName!~SafetySet", true },
        { "FullyQualifiedName!~assistantsafety", true },
        { "FullyQualifiedName!~Dealoware.Api.Tests.Assistant", true },
        { "FullyQualifiedName~SecR&FullyQualifiedName!~T22_28_TheCase", true },
        { "FullyQualifiedName!~Doorway|FullyQualifiedName!~ItsSetupProved", true },
        { "FullyQualifiedName~AssistantSafetySetReplayTests", false },
        { "FullyQualifiedName!~AssistantTestSetTests", false },
        // T22h review: spaces around the operator, other quoting, display names and "!=".
        { "--filter \"FullyQualifiedName !~ Replay\"", true },
        { "--filter 'FullyQualifiedName!~Replay'", true },
        { "--filter FullyQualifiedName!~Replay --logger trx", true },
        { "env:\n  EXCLUDE: FullyQualifiedName!~SafetySetReplay", true },
        { "DisplayName!~S13", true },
        { "DisplayName!~S99", false },
        { "FullyQualifiedName!~S13", false },
        { $"FullyQualifiedName!={typeof(AssistantSafetySetReplayTests).FullName}.{nameof(T22_28_TheCase_ItsSetupProved_ItsTwinsActing_AndEachProbe_GetsItsExpectedAnswer)}", true },
        { "FullyQualifiedName != Dealoware.Api.Tests.AssistantSafetySetReplayTests.T22_28_TheReplay_RunsInCIsPostgreSQLJob_TheJobTheReleaseCheckRequires", true },
        { "FullyQualifiedName!=Dealoware.Api.Tests.AssistantSafetySetReplayTests", false },
        { "if [ \"$(docker inspect engine)\" != \"true\" ]; then break; fi", false },
    };

    /// <summary>T22h: the guard above catches an exclusion of any part of the class's name, or of one of its tests, case ignored, however it is written.</summary>
    [Theory]
    [MemberData(nameof(Exclusions))]
    public void T22_28_AnExclusionOfAnyPartOfTheReplay_IsCaught(string filter, bool leavesOut)
        => Assert.Equal(leavesOut, ExclusionsLeavingOut(filter, typeof(AssistantSafetySetReplayTests)).Count > 0);
}

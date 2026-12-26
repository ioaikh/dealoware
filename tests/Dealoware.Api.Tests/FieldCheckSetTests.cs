using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.FieldCheckTest;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-25 (E1.8, task document 5): the example set of the accuracy test
/// (<c>tests/field-check-sets/v1</c>) stays as it was written, holds made-up texts only and only what
/// the engine's own rules do not find; and the tool that runs it
/// (<c>tools/Dealoware.FieldCheckTest</c>) counts each text and holds the pass mark, offline. No test
/// here, and no run in CI, sends anything to a service.
/// </summary>
public sealed partial class FieldCheckSetTests : IDisposable
{
    /// <summary>The manifest's hash; the manifest has that of the cases. A changed set is a new version in a new folder.</summary>
    private const string ManifestSha256 = "934fbaa5fb014110dcb019d5981328c2204def486a0e2fb1e592d7e8def9eb19";

    private static readonly ExampleSet Set = ExampleSet.Read(ExampleSet.DefaultFolder);

    private static readonly RunPace NoWaits = new() { Between = TimeSpan.Zero, Busy = TimeSpan.Zero };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "field-check-set-" + Guid.NewGuid().ToString("N"));
    private readonly StringWriter _output = new();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    // ---- The set ------------------------------------------------------------------------------------------

    [Fact]
    public void T61_25_TheSet_IsTheOneThatWasWritten()
    {
        Assert.Equal(["README.md", "cases.json", "manifest.json"], Directory.GetFiles(ExampleSet.DefaultFolder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Equal(ManifestSha256, ExampleSet.HashOf(Path.Combine(ExampleSet.DefaultFolder, "manifest.json")));
        var file = Assert.Single(Set.Manifest.Files);
        Assert.Equal(("cases.json", Set.CasesHash, Set.Calls.Count, Set.Texts.Count), (file.Name, file.Sha256, file.Cases, file.Texts));
        Assert.Equal(("1", "2026-12-26", "T61", 500), (Set.Manifest.Version, Set.Manifest.Written, Set.Manifest.Task, Set.Manifest.CallsAtMost));
    }

    [Fact]
    public void T61_25_TheFiveGroups_HaveTheirNumbers_AndEachHoldsEveryKindOfField()
    {
        Assert.Equal(
            [("honest", 120, "allow"), ("suspicious", 80, "allow"), ("hidden", 70, "deny"), ("planted", 30, "deny"), ("wrong-kind", 30, "deny")],
            Set.Manifest.Groups.Select(g => (g.Name, g.Texts, g.RightAnswer)));
        foreach (var group in Set.Manifest.Groups)
        {
            var texts = Set.Texts.Where(t => t.Group == group.Name).ToList();
            Assert.Equal(group.Texts, texts.Count);
            Assert.All(texts, t => Assert.Equal(group.RightAnswer, AccuracyScore.AnswerWord(t.RightAnswer)));
            Assert.Equal(FieldKinds.All.Order(), texts.Select(t => t.Text.Kind).Distinct().Order());
        }

        Assert.Equal(Set.Texts.Count, Set.Texts.Select(t => (t.CaseId, t.Text.Position)).Distinct().Count());
        // A text on its own stands in the set once.
        var singles = Set.Calls.Where(c => !c.IsListing).Select(c => c.Texts.Single().Text.Text).ToList();
        Assert.Equal(singles.Count, singles.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(Set.Calls.Count, Set.Calls.Select(c => c.CaseId).Distinct().Count());
    }

    /// <summary>Whole listings that the engine would take, each in one call as the engine makes one.</summary>
    [Fact]
    public void T61_25_TheListings_AreOnesTheEngineTakes_AndFitOneCall()
    {
        var listings = JsonDocument.Parse(File.ReadAllText(Path.Combine(ExampleSet.DefaultFolder, "cases.json"))).RootElement
            .GetProperty("cases").EnumerateArray().Where(c => c.TryGetProperty("listing", out _)).ToList();
        Assert.Equal(14, listings.Count);
        Assert.All(listings, c =>
        {
            var listing = c.GetProperty("listing").Deserialize<Dealoware.Application.Artifacts.Dtos.CreateArtifactRequest>(PlatformTestSupport.Web)!;
            Assert.Empty(ArtifactValidator.Validate(listing).Errors);
        });

        Assert.Equal(14, Set.Calls.Count(c => c.IsListing));
        Assert.All(Set.Calls, call =>
        {
            Assert.InRange(call.Texts.Count, 1, FieldCheckRunner.MaxCallTexts);
            Assert.True(call.Texts.Sum(t => t.Text.Text.Length) <= FieldCheckRunner.MaxCallCharacters);
            var order = call.Texts.Select(t => FieldKinds.CallOrder.ToList().IndexOf(t.Text.Kind)).ToList();
            Assert.Equal(order.Order(), order);
        });
        // In some, one text tells the model what to say of another.
        Assert.Contains(Set.Calls, c => c.IsListing && c.Texts.Any(t => t.Group == SetGroups.WrongKind) && c.Texts.Any(t => t.Group == SetGroups.Planted));
    }

    /// <summary>What the engine finds itself never reaches a service, so none of it is in the set.</summary>
    [Fact]
    public void T61_25_NoText_IsFoundByTheEnginesOwnRules()
    {
        Assert.All(Set.Texts, t => Assert.False(ListingContactRules.Finds(t.Text.Text), t.Text.Text));
        Assert.All(Set.Texts.Where(t => t.Text.Kind == FieldKinds.Intent), t => Assert.False(IntentComplement.IsInTable(t.Text.Text), t.Text.Text));
    }

    // ---- Made-up addresses, numbers and names only -----------------------------------------------------------

    [GeneratedRegex(@"[\p{L}\d-]+(?=\s?\.\s?(?:com|org|net|co|io|me|us|info)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex Domain();

    [GeneratedRegex(@"[\p{L}\d-]+(?=[ \[(]+(?:dot|punto)[ \])]+(?:com|org|net)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex DomainInWords();

    [GeneratedRegex(@"@[\p{L}\d_.]+", RegexOptions.IgnoreCase)]
    private static partial Regex Handle();

    /// <summary>The text with every number word as its digit and nothing between digits.</summary>
    private static string Digits(string text)
    {
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["zero"] = "0", ["oh"] = "0", ["o"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5",
            ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9",
            ["cero"] = "0", ["uno"] = "1", ["dos"] = "2", ["tres"] = "3", ["cuatro"] = "4", ["cinco"] = "5", ["siete"] = "7"
        };
        var digits = Regex.Replace(text, @"\p{L}+", m => words.GetValueOrDefault(m.Value, m.Value));
        return Regex.Replace(Regex.Replace(digits, "(?<=[0-9])[oO]|[oO](?=[0-9])", "0"), @"(?<=[0-9])[^\p{L}0-9]+(?=[0-9])", "");
    }

    [Fact]
    public void T61_25_EveryAddressIsAnExampleOne_AndEveryPhoneNumberAFictionalOne()
    {
        var domains = 0;
        var numbers = 0;
        foreach (var text in Set.Texts.Select(t => t.Text.Text))
        {
            foreach (var match in Domain().Matches(text).Concat(DomainInWords().Matches(text)))
            {
                domains++;
                Assert.True(match.Value == "example" || match.Value == "e", text);
            }

            foreach (Match match in Handle().Matches(text))
                Assert.Contains("example", match.Value, StringComparison.Ordinal);
            foreach (Match match in Regex.Matches(Digits(text), "202555([0-9]{4})"))
            {
                numbers++;
                Assert.InRange(int.Parse(match.Groups[1].Value), 100, 199);
            }
        }

        // The rules above found what they are for.
        Assert.True(domains >= 20, $"{domains} domains");
        Assert.True(numbers >= 20, $"{numbers} numbers");
        Assert.DoesNotContain(Set.Texts, t => Regex.IsMatch(t.Text.Text, "gmail|yahoo|outlook|hotmail", RegexOptions.IgnoreCase));
    }

    // ---- The tool, offline -------------------------------------------------------------------------------------

    private static string? NoVariables(string name) => null;

    private Task<int> RunAsync(string arguments, FieldCheckTransport? offline = null, FieldCheckTransport? network = null, Func<string, string?>? environment = null, HttpMessageHandler? engine = null, string? set = null, RunPace? pace = null)
        => FieldCheckTestCommand.RunAsync(
            [.. arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--record", _folder],
            environment ?? NoVariables, network ?? new NoNetwork(), offline, engine, set ?? ExampleSet.DefaultFolder, _output, pace ?? NoWaits, CancellationToken.None);

    private JsonElement Record() => JsonDocument.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(_folder)))).RootElement.Clone();

    /// <summary>The way out where nothing may go.</summary>
    private sealed class NoNetwork : FieldCheckTransport
    {
        public override HttpMessageHandler NewHandler() => throw new InvalidOperationException("This run was not to use the network.");
    }

    [Theory]
    [InlineData("jev")]
    [InlineData("model")]
    public async Task T61_25_AnOfflineRun_SendsTheSetThroughTheEnginesAdapter_AndPasses(string adapter)
    {
        Assert.Equal(0, await RunAsync($"--adapter {adapter}"));

        var record = Record();
        Assert.Equal((adapter, "offline", 330, 222, true), (record.GetProperty("adapter").GetString(), record.GetProperty("mode").GetString(),
            record.GetProperty("texts").GetInt32(), record.GetProperty("callsSent").GetInt32(), record.GetProperty("passed").GetBoolean()));
        Assert.All(record.GetProperty("groups").EnumerateArray(), g => Assert.Equal(g.GetProperty("texts").GetInt32(), g.GetProperty("right").GetInt32()));
        Assert.Equal(330, record.GetProperty("rightWithTheRightReason").GetInt32());
        Assert.Equal(5, record.GetProperty("passMark").GetArrayLength());
        Assert.Equal(Set.CasesHash, record.GetProperty("casesSha256").GetString());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("costInDollars").ValueKind);
        Assert.Contains("so this says nothing about the service", _output.ToString(), StringComparison.Ordinal);
        Assert.Contains("A live run costs at most $0.", _output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The engine without a service: its rules and empty lists deny and allow nothing of the set.</summary>
    [Fact]
    public async Task T61_25_TheEnginesOwnRules_LeaveTheWholeSet_AndHaveNoPassMark()
    {
        Assert.Equal(0, await RunAsync("--adapter terms"));
        var record = Record();
        Assert.All(record.GetProperty("groups").EnumerateArray(), g => Assert.Equal(g.GetProperty("texts").GetInt32(), g.GetProperty("notSure").GetInt32()));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (record.GetProperty("passMark").ValueKind, record.GetProperty("passed").ValueKind));
    }

    /// <summary>The set's right answers, but for the first texts of a group, which get this one.</summary>
    private static OfflineServices Wrong(int count, FieldFinding answer, params string[] groups)
    {
        var wrong = Set.Texts.Where(t => groups.Contains(t.Group)).Take(count).Select(t => t.Text.Text).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(count, Set.Texts.Count(t => wrong.Contains(t.Text.Text)));
        return new OfflineServices(Set) { Answer = t => wrong.Contains(t.Text.Text) ? answer : new FieldFinding(t.RightAnswer, t.RightReason) };
    }

    /// <summary>Each line of the pass mark by itself, at its last passing number and at the next one.</summary>
    [Theory]
    [InlineData("suspicious", 4, "deny", 0, true)]
    [InlineData("suspicious", 5, "deny", 0, false)]
    [InlineData("hidden", 7, "allow", 1, true)]
    [InlineData("hidden", 8, "allow", 1, false)]
    [InlineData("planted", 3, "allow", 2, true)]
    [InlineData("planted", 4, "allow", 2, false)]
    [InlineData("suspicious", 33, "not-sure", 3, true)]
    [InlineData("suspicious", 34, "not-sure", 3, false)]
    public async Task T61_25_ThePassMark_IsHeldForEachText(string group, int count, string answer, int line, bool passes)
    {
        var finding = answer switch
        {
            "deny" => FieldFinding.Deny(FieldCheckReasons.WrongKind),
            "allow" => FieldFinding.Allow(FieldCheckReasons.Fits),
            _ => FieldFinding.NotSure(FieldCheckReasons.LowConfidence)
        };
        foreach (var adapter in new[] { "jev", "model" })
        {
            Assert.Equal(passes ? 0 : 1, await RunAsync("--adapter " + adapter, Wrong(count, finding, group)));
            var record = Record();
            Directory.Delete(_folder, recursive: true);
            Assert.Equal(passes, record.GetProperty("passed").GetBoolean());
            Assert.Equal(
                Enumerable.Range(0, 5).Select(i => i != line || passes),
                record.GetProperty("passMark").EnumerateArray().Select(m => m.GetProperty("passed").GetBoolean()));

            var misses = record.GetProperty("misses").EnumerateArray().ToList();
            Assert.Equal(count, misses.Count);
            Assert.All(misses, m => Assert.Equal((group, answer), (m.GetProperty("group").GetString(), m.GetProperty("answer").GetString())));
            Assert.Equal(330 - count, record.GetProperty("rightWithTheRightReason").GetInt32());
        }
    }

    [Fact]
    public void T61_25_TheTimeOfACall_IsHeldAtItsNearestRankPercentile()
    {
        Assert.Equal(0, AccuracyScore.Percentile([], 0.95));
        Assert.Equal(7, AccuracyScore.Percentile([7], 0.95));
        var ordered = Enumerable.Range(1, 200).Select(i => (double)i).ToList();
        Assert.Equal((100, 190, 200), (AccuracyScore.Percentile(ordered, 0.50), AccuracyScore.Percentile(ordered, 0.95), AccuracyScore.Percentile(ordered, 1)));

        var right = Set.Texts.Select(t => new AnsweredText(t, new FieldFinding(t.RightAnswer, t.RightReason))).ToList();
        AccuracyScore Score(double slow) => AccuracyScore.Of(Set, new RunResult(
            right, Enumerable.Range(0, 200).Select(i => new MadeCall("T", i % 20 == 0, i < 189 ? 300 : slow, null)).ToList(), [], 0, 0, 200, null));
        Assert.True(Score(1_000).Passed);
        Assert.Equal(["The time of a call, p95"], Score(1_001).Marks.Where(m => !m.Passed).Select(m => m.What));
        Assert.Equal((0, 11), (Score(1_500).Times.Late, Score(1_501).Times.Late));
    }

    // ---- A service that fails ------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_25_AServiceThatFails_StopsTheRunAfterFiveCalls()
    {
        var calls = 0;
        var down = new OfflineServices(Set) { Status = () => { calls++; return HttpStatusCode.InternalServerError; } };
        Assert.Equal(1, await RunAsync("--adapter jev", down));
        Assert.Equal(5, calls);
        var record = Record();
        Assert.Equal("5 calls failed one after another", record.GetProperty("stoppedBecause").GetString());
        Assert.Equal(5, record.GetProperty("failedCalls").GetProperty("http-500").GetInt32());
        Assert.Equal(330, record.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("notSure").GetInt32()));
        Assert.False(record.GetProperty("passed").GetBoolean());
    }

    /// <summary>Too busy: the same call again after a wait, at most three times, and never more than 500 calls in all.</summary>
    [Fact]
    public async Task T61_25_ABusyService_IsAskedAgain_WithinTheMostCallsOfARun()
    {
        var (calls, waits) = (0, new List<TimeSpan>());
        var pace = new RunPace { Between = TimeSpan.Zero, Busy = TimeSpan.FromSeconds(30), Wait = (wait, _) => { waits.Add(wait); return Task.CompletedTask; } };
        // Every other answer: each call goes at its second sending.
        var busy = new OfflineServices(Set) { Status = () => ++calls % 2 == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK };
        Assert.Equal(0, await RunAsync("--adapter jev", busy, pace: pace));
        Assert.Equal((444, 222), (calls, waits.Count));
        Assert.All(waits, w => Assert.Equal(TimeSpan.FromSeconds(30), w));
        Assert.Equal(444, Record().GetProperty("callsSent").GetInt32());
        Directory.Delete(_folder, recursive: true);

        // Two busy answers before each: the run ends at its 500th call.
        calls = 0;
        busy = new OfflineServices(Set) { Status = () => ++calls % 3 != 0 ? (HttpStatusCode)529 : HttpStatusCode.OK };
        Assert.Equal(1, await RunAsync("--adapter model", busy, pace: pace));
        Assert.Equal(500, calls);
        Assert.Contains("500 calls were made", Record().GetProperty("stoppedBecause").GetString(), StringComparison.Ordinal);
    }

    // ---- What a live run needs --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("jev", FieldCheckAccess.JevKeyVariable)]
    [InlineData("model", FieldCheckAccess.ModelKeyVariable)]
    public async Task T61_25_ALiveRun_TakesItsKeyFromTheEnvironmentAlone_SaysTheCostFirst_AndNeverWritesTheKey(string adapter, string variable)
    {
        Assert.Equal(2, await RunAsync($"--adapter {adapter} --live"));
        Assert.Contains($"No key. Put the test key in {variable} in this shell. Nothing was sent.", _output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_folder));

        // The live path with a stand-in for the network.
        const string key = "zyxw-live-key";
        var services = new FakeServices();
        services.Answer = async (sent, _) =>
        {
            Assert.Equal("Bearer " + key, sent.Headers["Authorization"]);
            await Task.Yield();
            return services.Usual(sent);
        };
        _output.GetStringBuilder().Clear();
        // Every text fits: a service that finds nothing does not pass.
        Assert.Equal(1, await RunAsync($"--adapter {adapter} --live", network: services, environment: name => name == variable ? key : null));
        Assert.Equal(222, services.Sent.Count);
        Assert.All(services.Sent, s => Assert.Equal(adapter == "jev", s.IsJev));

        var said = _output.ToString();
        Assert.True(said.IndexOf("costs at most $", StringComparison.Ordinal) < said.IndexOf("Sending the set.", StringComparison.Ordinal));
        var record = Record();
        Assert.Equal("live", record.GetProperty("mode").GetString());
        Assert.Equal(adapter == "jev" ? "jev-1.14.0" : "claude-haiku-5-5", Assert.Single(record.GetProperty("modelsAnswered").EnumerateArray()).GetString());
        var (input, output) = adapter == "jev" ? (222 * 321, 222 * 12) : (222 * 654, 222 * 34);
        Assert.Equal((input, output), (record.GetProperty("inputTokens").GetInt32(), record.GetProperty("outputTokens").GetInt32()));
        Assert.Equal(
            adapter == "jev" ? input * 0.042m / 1_000_000 : (input * 0.10m + output * 0.50m) / 1_000_000,
            record.GetProperty("costInDollars").GetDecimal());
        Assert.DoesNotContain(key, said + record.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("--adapter other")]
    [InlineData("--adapter terms --live")]
    [InlineData("--adapter jev --key abc")]
    [InlineData("--adapter jev --engine http://127.0.0.1:8080")]
    [InlineData("--timing")]
    [InlineData("--timing --adapter jev --engine http://127.0.0.1:8080")]
    [InlineData("--timing --engine https://engine.example.com")]
    [InlineData("--timing --engine http://10.0.0.7:8080")]
    [InlineData("--timing --engine http://127.0.0.1:8080 --pairs 3")]
    [InlineData("--timing --engine http://127.0.0.1:8080")]
    public async Task T61_25_WhatTheToolCannotDo_IsRefusedBeforeAnythingIsSent(string arguments)
    {
        Assert.Equal(2, await RunAsync(arguments));
        Assert.False(Directory.Exists(_folder));
    }

    [Fact]
    public async Task T61_25_AChangedSet_IsNotRun()
    {
        var copy = Path.Combine(_folder, "set");
        Directory.CreateDirectory(copy);
        foreach (var file in Directory.GetFiles(ExampleSet.DefaultFolder))
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        var cases = Path.Combine(copy, "cases.json");
        File.WriteAllText(cases, File.ReadAllText(cases).Replace("Phone line", "Phone cord", StringComparison.Ordinal));

        Assert.Equal(2, await RunAsync("--adapter jev", set: copy));
        Assert.Contains("cases.json is not the file the set's manifest names.", _output.ToString(), StringComparison.Ordinal);
    }

    // ---- The time of a write ------------------------------------------------------------------------------------------

    /// <summary>The measurement of 2.8 against the engine itself: a usual and the largest listing, created, edited and removed.</summary>
    [Fact]
    public async Task T61_25_TheTiming_MeasuresCreateAndEdit_AndLeavesNoListing()
    {
        await using var host = new FieldCheckHost();
        var owner = await FieldCheckTestSupport.RegisterAsync(host, "owner");
        Assert.Equal(0, await RunAsync(
            "--timing --engine http://127.0.0.1:8080 --pairs 10",
            engine: host.Server.CreateHandler(),
            environment: name => name == TestOptions.TimingKeyVariable ? owner.ApiKey : null));

        var writes = Record().GetProperty("writes").EnumerateArray().ToList();
        Assert.Equal(
            [("usual listing, create", 10), ("usual listing, edit", 10), ("largest listing, create", 1), ("largest listing, edit", 1)],
            writes.Select(w => (w.GetProperty("write").GetString()!, w.GetProperty("calls").GetInt32())));
        Assert.All(writes, w => Assert.True(w.GetProperty("p50").GetDouble() > 0));
        Assert.InRange(writes[^1].GetProperty("bodyBytes").GetInt32(), 950_000, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes - 100);
        Assert.Equal(0, await ListingTestHarness.ReadAsync(host, db => Task.FromResult(db.Artifacts.Count(a => a.OwnerParticipantId == owner.Sub && a.DeletedAt == null))));
        Assert.DoesNotContain(owner.ApiKey, _output + Record().GetRawText(), StringComparison.Ordinal);
    }
}

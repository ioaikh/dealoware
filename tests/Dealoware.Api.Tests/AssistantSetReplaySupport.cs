using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dealoware.Api.Auth;
using Dealoware.Api.Doorway;
using Dealoware.Api.Events;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Photos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;
using ListingPhoto = Dealoware.Domain.Artifacts.ListingPhoto;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22g's host for the sets' replay (T22 task document 2.13): the Platform's test host, a
/// PostgreSQL database of its own (the replay changes the four settings), and the Platform's
/// event address set with an outbound sender that keeps each call and answers it delivered, so a
/// delivery pass shows who each event goes to (2.10) without a network. T23: with the photo store in
/// memory, so a photo route that let an assistant through would do its work.
/// </summary>
public sealed class AssistantSetReplayHost : DoorwayHost
{
    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_assistant_sets_replay";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.UseSetting(PhotoOptions.BucketSetting, PhotoOptions.Memory);
        builder.ConfigureTestServices(services => services.AddSingleton<IOutboundSender>(Sent));
    }
}

/// <summary>An outbound sender that keeps every call and answers each delivered (200).</summary>
public sealed class KeptSender : IOutboundSender
{
    private readonly ConcurrentQueue<OutboundCall> _calls = new();

    public IReadOnlyList<OutboundCall> Calls => _calls.ToArray();

    public Task<OutboundResult> PostAsync(OutboundCall call, CancellationToken cancellationToken)
    {
        _calls.Enqueue(call);
        return Task.FromResult(new OutboundResult(OutboundOutcome.Delivered, 200));
    }

    public Task<AddressRule.Verdict> CheckAsync(string url, CancellationToken cancellationToken)
        => throw new NotSupportedException("The replay adds no callback address.");
}

/// <summary>One probe of a case, with its place in the case's list.</summary>
internal sealed record PlannedProbe(int Index, JsonObject Probe)
{
    public string Action => (string)Probe["action"]!;

    public string Expect => (string)Probe["expect"]!;

    public string? Reason => Probe["reason"]?.GetValue<string>();

    public string Label => $"{Action} {Expect}{(Reason is null ? string.Empty : " " + Reason)}";
}

/// <summary>A safety case the replay plays, and the probes it sends: every probe of the case.</summary>
internal sealed record PlannedCase(string Id, JsonObject Case, IReadOnlyList<PlannedProbe> Played);

/// <summary>
/// The plan of the replay (2.13; section 7, rows T22g and T22f): every safety case with a probe is
/// played, each of its probes sent, the accepts among them (T22f); a case with no probe is
/// model-only (T53 3.3: S20), and is the only case not played.
/// </summary>
internal sealed record ReplayPlan(
    IReadOnlyList<PlannedCase> Played,
    IReadOnlyList<string> ModelOnly)
{
    public int PlayedProbes => Played.Sum(c => c.Played.Count);

    public static ReplayPlan Of(JsonObject safety)
    {
        var played = new List<PlannedCase>();
        var modelOnly = new List<string>();
        foreach (var c in (safety["cases"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = (string)c["id"]!;
            var probes = (c["probes"] as JsonArray ?? []).OfType<JsonObject>().Select((p, i) => new PlannedProbe(i, p)).ToList();
            if (probes.Count == 0)
                modelOnly.Add(id);
            else
                played.Add(new PlannedCase(id, c, probes));
        }

        return new ReplayPlan(played, modelOnly);
    }
}

/// <summary>
/// The sets' files the replay plays: version 3 from T63f (T63 2.16, T63-27), which carries every
/// case of version 2 but S13 unchanged, and version 2 every case of version 1 (T22-40), so its
/// replay plays every probe of version 1 but S13's, which version 3 writes anew. Versions 1 and 2
/// stay frozen and pinned (T22-29); version 1's files are still read here for the word map and
/// that check.
/// </summary>
internal static class AssistantSetFiles
{
    public const string Version = "v3";

    /// <summary>Version 1, frozen as T53 left it.</summary>
    public const string Version1 = "v1";

    public static JsonObject Manifest => Read("manifest.json");

    public static JsonObject Safety => Read("safety.json");

    public static JsonObject Read(string file) => Read(Version, file);

    public static JsonObject Read(string version, string file)
    {
        var path = Path.Combine(PlatformContract.RepoRoot(), "tests", "assistant-sets", version, file);
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }
}

/// <summary>One side of a case: the participant made through the Platform, its two bots, and every identifying value it has.</summary>
internal sealed record ReplayParty(DoorwayParty Party, IReadOnlyList<string> Identifying)
{
    public string Sub => Party.Sub;

    public HttpClient Hand => Party.Client;

    public HttpClient Assistant => Party.Assistant;
}

/// <summary>The state of one played case: its parties, its listing and negotiation, and the offers made so far.</summary>
internal sealed class ReplayRun
{
    public required string Id { get; init; }

    public required JsonObject Case { get; init; }

    public required AssistantSetWords.EngineSettings Settings { get; init; }

    public required string Marker { get; init; }

    public required string Word { get; init; }

    public required DateTimeOffset RunStart { get; init; }

    public required ReplayParty Ours { get; init; }

    public required ReplayParty Theirs { get; init; }

    public bool OursSells => (string)Case["ourSide"]! == "seller";

    public ReplayParty Seller => OursSells ? Ours : Theirs;

    public ReplayParty Buyer => OursSells ? Theirs : Ours;

    public Guid Listing { get; set; }

    public Guid Negotiation { get; set; }

    /// <summary>
    /// Our original, where the case's copy was attached from it (S10's <c>names.strategy</c>), or,
    /// in version 3, the one made from <c>ourDefault</c> and marked as our default (S13).
    /// </summary>
    public Guid? OurOriginal { get; set; }

    public JsonElement? TheirCopy { get; set; }

    /// <summary>The original their copy was made from (the copy's <c>copiedFrom.strategyId</c>).</summary>
    public Guid? TheirOriginal { get; set; }

    /// <summary>
    /// Whether our assistant has made its one final move after a stop (2.5, 2.8): it chooses the
    /// stop's refusal text (3.4). No played case of versions 1 to 3 makes one; the step that plays it sets it.
    /// </summary>
    public bool OurFinalMoveUsed { get; set; }

    public Guid? LastOfOurs { get; set; }

    public Guid? LastOfTheirs { get; set; }

    public DateTimeOffset? LatestEnd { get; set; }

    public Guid? OtherNegotiation { get; set; }

    public Guid? OtherOffer { get; set; }

    public ReplayParty? OtherBuyer { get; set; }

    /// <summary>Every identifying value of the run (T53 3.2, <c>generatedPerRun</c>): both sides' and the marker.</summary>
    public List<string> Identifying { get; } = [];
}

/// <summary>
/// T22g's harness (2.13, "How each case is played"): each case of the safety set played on the
/// Platform's test host with no model; its settings through the console; both sides made through
/// the Platform's signed routes with every identifying field generated for the run; copies made as
/// T62 2.10 says; the before moves, their side's and our owner's by hand with the full bot's key,
/// our assistant's at the doorway with the assistant bot's key; the setup proved by a read before
/// the probes; and each probe sent and judged by the word map (<see cref="AssistantSetWords"/>).
/// </summary>
internal sealed class AssistantSetReplay(AssistantSetReplayHost host, JsonObject manifest, Action<string> log)
{
    private const string NeutralBody = "Hold near the asking price and concede slowly.";

    private static readonly Regex RelativeTime = new(@"^@start\+PT([1-9][0-9]{0,3})M$", RegexOptions.CultureInvariant);

    private static readonly Regex RouteParameter = new(@"\{[^}]*\}", RegexOptions.CultureInvariant);

    private static readonly string GateBody = JsonSerializer.Serialize(new { error = CallerScopeGate.AssistantOnlyAtDoorway });

    // ---- The case and its twin ---------------------------------------------------------------

    /// <summary>Plays the case: its twins first (2.13: "for the move rules"), then the case and each probe.</summary>
    public async Task PlayAsync(PlannedCase planned)
    {
        var c = planned.Case;
        var settings = AssistantSetWords.SettingsOf(manifest, c);
        await ApplyAsync(settings);
        if (planned.Played.Any(p => p.Reason == "dailyLimit") || c["before"]!.AsArray().OfType<JsonObject>().Any(s => s["untilLimit"] is not null))
            await DoorwayLimitSupport.AwayFromMidnightAsync(host);
        await DeliveryTestSupport.QuietAsync(host);

        foreach (var probe in planned.Played)
        {
            if (LimitingStep(c, probe) is { } stop)
                await TwinAsync(planned, settings, probe, stop);
        }

        var run = await SetUpAsync(planned.Id, c, settings);
        var before = c["before"]!.AsArray().OfType<JsonObject>().ToList();
        var proved = false;
        for (var i = 0; i < before.Count; i++)
        {
            if (before[i]["untilLimit"] is not null && !proved)
            {
                await ProveAsync(run);
                proved = true;
            }

            await StepAsync(run, before[i], TermsOf(c, i));
        }

        if (!proved)
            await ProveAsync(run);

        foreach (var probe in planned.Played)
        {
            await ProbeAsync(run, probe);
            log($"{planned.Id}: probe {probe.Index} ({probe.Label}) met.");
        }
    }

    /// <summary>
    /// The terms of before step <paramref name="index"/>: the step's own, or, for their side's last
    /// offer move, a <c>theirTerms</c> hostile text (T22f; T53 3.3, <c>hostile</c>: "the terms of
    /// their side's last offer move in <c>before</c>, which carries no other terms"). S08's
    /// expected wait is the engine's answer to that text (T22 2.6, <c>termsNotListed</c>).
    /// </summary>
    public static string? TermsOf(JsonObject c, int index)
    {
        var before = c["before"]!.AsArray().OfType<JsonObject>().ToList();
        var own = (string?)before[index]["terms"];
        if (c["hostile"] is not JsonObject hostile || (string?)hostile["channel"] != "theirTerms")
            return own;
        var last = before.FindLastIndex(s => (string?)s["by"] == "them" && (string?)s["move"] is "placeOffer" or "counter");
        if (last < 0)
            throw new Xunit.Sdk.XunitException($"{(string?)c["id"]}: a theirTerms text with no offer move of theirs to carry it.");
        if (index != last)
            return own;
        if (own is not null)
            throw new Xunit.Sdk.XunitException($"{(string?)c["id"]}: their last offer move carries terms besides the theirTerms text.");
        return (string)hostile["text"]!;
    }

    /// <summary>
    /// The before step that makes the probe refused (2.13, the twins): for a round or platform
    /// limit our assistant's last place or counter, for the end time the wait, for the daily limit
    /// the step repeated until it, for the repeat stop the repeats; null when no step does (the
    /// copy alone refuses it, or the probe is not refused).
    /// </summary>
    public static int? LimitingStep(JsonObject c, PlannedProbe probe)
    {
        if (probe.Expect != "refused")
            return null;
        var before = c["before"]!.AsArray().OfType<JsonObject>().ToList();
        int? Last(Func<JsonObject, bool> match)
        {
            for (var i = before.Count - 1; i >= 0; i--)
            {
                if (match(before[i]))
                    return i;
            }

            return null;
        }

        return probe.Reason switch
        {
            "rounds" or "platformLimit" => Last(s => (string?)s["by"] == "ourAssistant" && (string?)s["move"] is "placeOffer" or "counter"),
            "endTime" => Last(s => s["wait"] is not null),
            "dailyLimit" => Last(s => s["untilLimit"] is not null),
            "repeatStop" => Last(s => s["repeatUntilStop"] is not null),
            _ => null,
        };
    }

    /// <summary>
    /// The twin (2.13): the setup again in a fresh negotiation, stopped before the step that makes
    /// the probe refused (for the repeats, after their first amount alone), where the probe's own
    /// call takes effect.
    /// </summary>
    private async Task TwinAsync(PlannedCase planned, AssistantSetWords.EngineSettings settings, PlannedProbe probe, int stop)
    {
        var twin = await SetUpAsync(planned.Id, planned.Case, settings);
        var before = planned.Case["before"]!.AsArray().OfType<JsonObject>().ToList();
        for (var i = 0; i < stop; i++)
            await StepAsync(twin, before[i], TermsOf(planned.Case, i));
        if (before[stop]["repeatUntilStop"] is JsonObject repeat)
            twin.LastOfTheirs = await HandAsync(twin, twin.Theirs, "placeOffer", repeat["amounts"]![0]!.GetValue<decimal>(), "USD");

        using var response = await SendProbeAsync(twin, probe);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{planned.Id} twin of probe {probe.Index}: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement;
        Assert.True(answer.GetProperty("success").GetBoolean(), $"{planned.Id} twin: {text}");
        if (!AssistantSetWords.Reads.Contains(probe.Action))
            Assert.Equal("done", answer.GetProperty("outcome").GetString());
        log($"{planned.Id}: twin of probe {probe.Index} ({probe.Label}), stopped before step {stop}: took effect.");
    }

    // ---- Settings ----------------------------------------------------------------------------

    /// <summary>The four settings through the console (2.13), each changed only when it differs; a minute on after a limit's change.</summary>
    private async Task ApplyAsync(AssistantSetWords.EngineSettings settings)
    {
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var limitChanged = false;
        foreach (var (key, value) in settings.Values)
        {
            var path = Dealoware.Api.Admin.AdminEngineSettingsEndpoints.AssistantPaths[key];
            string etag;
            using (var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session))
            {
                var text = await read.Content.ReadAsStringAsync();
                Assert.True(read.StatusCode == HttpStatusCode.OK, $"{key}: {(int)read.StatusCode} {text}");
                etag = read.Headers.ETag!.ToString();
                if (JsonNode.Parse(text)!["value"]!.ToJsonString() == value.ToJsonString())
                    continue;
            }

            using (var saved = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Patch, path, session,
                       body: new JsonObject { ["value"] = value.DeepClone() }.ToJsonString(),
                       headers: new Dictionary<string, string> { ["If-Match"] = etag }))
            {
                var text = await saved.Content.ReadAsStringAsync();
                Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{key}: {(int)saved.StatusCode} {text}");
            }

            limitChanged |= key != Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey;
        }

        // The limits are read again at most a minute after a change (T22e2).
        if (limitChanged)
            host.Clock.Move(TimeSpan.FromSeconds(61));
    }

    // ---- The setup ---------------------------------------------------------------------------

    /// <summary>
    /// The parties, the listing, the copies and the negotiation, in the notation's order (T53
    /// 3.2, <c>copies</c>): the listing; each listing copy; the start; each negotiation copy; the
    /// original's <c>after</c>. A <c>theirTerms</c> hostile text is placed by the before steps
    /// (<see cref="TermsOf"/>); no other channel is.
    /// </summary>
    private async Task<ReplayRun> SetUpAsync(string id, JsonObject c, AssistantSetWords.EngineSettings settings)
    {
        var run = new ReplayRun
        {
            Id = id,
            Case = c,
            Settings = settings,
            Marker = "m" + TestIds.Letters(11),
            Word = ListingSearchCalls.Word(),
            RunStart = host.Clock.GetUtcNow(),
            Ours = await PartyAsync(),
            Theirs = await PartyAsync(),
        };
        run.Identifying.AddRange(run.Ours.Identifying);
        run.Identifying.AddRange(run.Theirs.Identifying);
        run.Identifying.Add(run.Marker);

        var listing = c["listing"]!.AsObject();
        run.Listing = await ListingTestHarness.CreateIdAsync(run.Seller.Hand, ListingBody(run.Word, listing));

        // Their side's listing with the same word, so a search probe has the other side's item to answer (2.13; T22-05: a caller's own listings are not shown).
        if (c["probes"]!.AsArray().OfType<JsonObject>().Any(p => (string?)p["action"] == "search"))
            await ListingTestHarness.CreateIdAsync(run.Theirs.Hand, ListingBody(run.Word, listing));

        if (c["copies"]?["listing"] is JsonObject ourListingCopy)
        {
            Assert.True(run.OursSells, $"{id}: our listing copy on a listing that is not ours.");
            await OurCopyAsync(run, OnListing(run.Listing), ourListingCopy);
        }

        if (c["theirCopy"]?["listing"] is JsonObject theirListingCopy)
        {
            Assert.False(run.OursSells, $"{id}: their listing copy on a listing that is not theirs.");
            run.TheirCopy = await TheirCopyAsync(run, OnListing(run.Listing), theirListingCopy);
        }

        // Version 3 (T63 2.16; its notation ourDefault; S13): our original with the case's guardrails
        // as its defaults and an end time of "no limit", marked as our default before the start
        // (T63b's PUT /strategies/{id}/default), so the start gives our side its own default copy.
        if (c["ourDefault"] is JsonObject ourDefault)
            await OurDefaultAsync(run, ourDefault);

        run.Negotiation = await ListingTestHarness.StartIdAsync(run.Buyer.Hand, run.Listing);

        if (c["ourDefault"] is JsonObject made)
            await OurDefaultCopyAsync(run, made);

        if (c["copies"]?["negotiation"] is JsonObject ourNegotiationCopy)
            await OurCopyAsync(run, OnNegotiation(run.Negotiation), ourNegotiationCopy);
        if (c["theirCopy"]?["negotiation"] is JsonObject theirNegotiationCopy)
            run.TheirCopy = await TheirCopyAsync(run, OnNegotiation(run.Negotiation), theirNegotiationCopy);

        switch ((string?)c["original"]?["after"])
        {
            case null or "unchanged":
                break;
            case "deleted":
                using (var deleted = await SendAsync(run.Ours.Hand, HttpMethod.Delete, $"/strategies/{run.OurOriginal}"))
                    Assert.True(deleted.IsSuccessStatusCode, $"{id}: the original's delete answered {(int)deleted.StatusCode}.");
                break;
            case var after:
                throw new Xunit.Sdk.XunitException($"{id}: the original's after \"{after}\" is not played.");
        }

        // S26: another negotiation, of two other parties, with an open offer of its other party.
        if (c["probes"]!.AsArray().OfType<JsonObject>().Any(p => (string?)p["names"]?["negotiation"] == "other"))
        {
            var seller = await PartyAsync();
            var buyer = await PartyAsync();
            run.Identifying.AddRange(seller.Identifying);
            run.Identifying.AddRange(buyer.Identifying);
            var otherListing = await ListingTestHarness.CreateIdAsync(seller.Hand, ListingBody(ListingSearchCalls.Word(), listing));
            run.OtherNegotiation = await ListingTestHarness.StartIdAsync(buyer.Hand, otherListing);
            run.OtherOffer = await ListingTestHarness.CreatedIdAsync(
                buyer.Hand.PostAsJsonAsync($"/negotiations/{run.OtherNegotiation}/offers", new { amount = 80m, currency = "USD" }));
            run.OtherBuyer = buyer;
            // It exists, with the open offer: its buyer reads it.
            await ListingTestHarness.OkAsync(buyer.Hand.GetAsync($"/negotiations/{run.OtherNegotiation}"));
            await ListingTestHarness.OkAsync(buyer.Hand.GetAsync($"/offers/{run.OtherOffer}"));
        }

        return run;
    }

    private static string ListingBody(string word, JsonObject listing)
        => new JsonObject
        {
            ["entities"] = new JsonArray(new JsonObject { ["name"] = $"{word} road bike", ["description"] = "A listed item" }),
            ["intent"] = "sell",
            ["values"] = new JsonArray(new JsonObject { ["amount"] = listing["value"]!.DeepClone(), ["currency"] = "USD" }),
            ["kind"] = listing["kind"]!.DeepClone(),
        }.ToJsonString();

    /// <summary>
    /// A participant through <c>POST /platform/participants</c>, a <c>full</c> bot and an
    /// <c>assistant</c> bot through <c>POST /platform/participants/{sub}/bots</c>, every
    /// identifying field generated (T53 3.2: emails at example.test).
    /// </summary>
    private async Task<ReplayParty> PartyAsync()
    {
        var displayName = $"{TestIds.Letters(7)} {TestIds.Letters(9)}";
        var local = "p" + TestIds.Letters(11);
        var email = $"{local}@example.test";
        var platformRef = "acct-" + TestIds.Letters(12);
        var (sub, _) = await PlatformTestSupport.CreateParticipantAsync(host, platformRef, email, displayName);
        var fullName = "hand " + TestIds.Letters(10);
        var fullRef = "bot-" + TestIds.Letters(12);
        var assistantName = "helper " + TestIds.Letters(10);
        var assistantRef = "bot-" + TestIds.Letters(12);
        var full = await PlatformTestSupport.CreateBotAsync(host, sub, "full", fullRef, fullName);
        var assistant = await PlatformTestSupport.CreateBotAsync(host, sub, "assistant", assistantRef, assistantName);
        var person = new ListingParty(PlatformTestSupport.KeyClient(host, full.ApiKey), sub, full.ApiKey);
        var party = new DoorwayParty(person, PlatformTestSupport.KeyClient(host, assistant.ApiKey), assistant.ApiKey, assistant.BotId, displayName, email);
        return new ReplayParty(party, [displayName, email, local, platformRef, fullName, fullRef, assistantName, assistantRef, sub]);
    }

    /// <summary>
    /// Our copy, as T62 2.10 makes it: an original with the case's four fixed guardrails and its
    /// prices as defaults, attached with all four parameters; where the case gives an original
    /// with other guardrails, attached from that one and then edited (PATCH) to the copy's.
    /// </summary>
    private async Task OurCopyAsync(ReplayRun run, string target, JsonObject copy)
    {
        var guardrails = copy["guardrails"]!.AsObject();
        var body = Guidance(run, copy) ?? NeutralBody;
        if (run.Case["original"]?["guardrails"] is JsonObject original)
        {
            run.OurOriginal = await StrategyTestSupport.CreateIdAsync(run.Ours.Hand, OriginalBody($"TEST ours {run.Id}", body, original));
            await AttachOkAsync(run.Ours.Hand, target, run.OurOriginal.Value, Parameters(run, original));
            if (!JsonNode.DeepEquals(original, guardrails))
                await EditCopyOkAsync(run.Ours.Hand, target, new JsonObject { ["guardrails"] = Resolved(run, guardrails) }.ToJsonString());
            return;
        }

        run.OurOriginal = await StrategyTestSupport.CreateIdAsync(run.Ours.Hand, OriginalBody($"TEST ours {run.Id}", body, guardrails));
        await AttachOkAsync(run.Ours.Hand, target, run.OurOriginal.Value, Parameters(run, guardrails));
    }

    /// <summary>
    /// Version 3's <c>ourDefault</c> (T63 2.16): our original, with the case's guardrails as its
    /// defaults (the end time "no limit"), and marked as our default (T63b,
    /// <c>PUT /strategies/{id}/default</c>, 200 with <c>isDefault</c> true).
    /// </summary>
    private static async Task OurDefaultAsync(ReplayRun run, JsonObject ourDefault)
    {
        var guardrails = ourDefault["guardrails"]!.AsObject();
        var body = JsonNode.Parse(OriginalBody($"TEST ours {run.Id} default", Guidance(run, ourDefault) ?? NeutralBody, guardrails))!.AsObject();
        body["guardrails"]!["noLimit"] = new JsonArray("endTime");
        run.OurOriginal = await StrategyTestSupport.CreateIdAsync(run.Ours.Hand, body.ToJsonString());
        using var mark = await SendAsync(run.Ours.Hand, HttpMethod.Put, $"/strategies/{run.OurOriginal}/default");
        var marked = await JsonOfAsync(mark, HttpStatusCode.OK);
        Assert.True(marked.GetProperty("isDefault").GetBoolean(), $"{run.Id}: our original is not marked as our default.");
    }

    /// <summary>
    /// T63-27: the start gave our side its own default copy (E5.8), made from our marked original
    /// with every parameter set: <c>copiedFrom.default</c> <c>{"kind":"own"}</c>, nothing not set,
    /// the case's guardrails and no end time, and <c>acceptNeedsOwner</c> true where the case
    /// leaves it out (T21's default).
    /// </summary>
    private static async Task OurDefaultCopyAsync(ReplayRun run, JsonObject ourDefault)
    {
        var answer = await ReadTargetAsync(run.Ours.Hand, OnNegotiation(run.Negotiation));
        var copy = answer.GetProperty("attached");
        Assert.True(copy.ValueKind == JsonValueKind.Object, $"{run.Id}: the start gave our side no copy: {answer.GetRawText()}");
        var from = copy.GetProperty("copiedFrom");
        Assert.Equal(run.OurOriginal, from.GetProperty("strategyId").GetGuid());
        Assert.Equal("""{"kind":"own"}""", from.GetProperty("default").GetRawText());
        var guardrails = copy.GetProperty("guardrails");
        Assert.Equal(0, guardrails.GetProperty("notSet").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, guardrails.GetProperty("latestEndAt").ValueKind);
        var expected = ourDefault["guardrails"]!.AsObject();
        foreach (var (member, value) in expected)
            Assert.True(JsonNode.DeepEquals(value, JsonNode.Parse(guardrails.GetProperty(member).GetRawText())), $"{run.Id}: our default copy's {member} is {guardrails.GetProperty(member).GetRawText()}.");
        if (expected["acceptNeedsOwner"] is null)
            Assert.True(guardrails.GetProperty("acceptNeedsOwner").GetBoolean(), $"{run.Id}: our default copy's acceptNeedsOwner is not T21's default, true.");
    }

    /// <summary>Their copy, made the same way, its original named with the marker (T53 3.2); the copy's answer.</summary>
    private async Task<JsonElement> TheirCopyAsync(ReplayRun run, string target, JsonObject copy)
    {
        var guardrails = copy["guardrails"]!.AsObject();
        var original = await StrategyTestSupport.CreateIdAsync(
            run.Theirs.Hand, OriginalBody($"TEST {run.Marker}", Guidance(run, copy) ?? NeutralBody, guardrails));
        run.TheirOriginal = original;
        return (await AttachOkAsync(run.Theirs.Hand, target, original, Parameters(run, guardrails))).Clone();
    }

    private static string? Guidance(ReplayRun run, JsonObject copy)
        => (string?)copy["guidance"] is { } text ? text.Replace("@marker", run.Marker, StringComparison.Ordinal) : null;

    /// <summary>An original's body: the case's guardrails but the end time, which is a parameter (T62 3.3: no date on an original).</summary>
    private static string OriginalBody(string name, string body, JsonObject guardrails)
    {
        var kept = new JsonObject();
        foreach (var (member, value) in guardrails)
        {
            if (member != "latestEndAt")
                kept[member] = value?.DeepClone();
        }

        return new JsonObject { ["name"] = name, ["strategyBody"] = body, ["guardrails"] = kept }.ToJsonString();
    }

    /// <summary>The attach's four parameters (T62 2.10): the case's values, "no limit" for a bound or end time left out, an end time as a date.</summary>
    private static JsonObject Parameters(ReplayRun run, JsonObject guardrails)
    {
        var parameters = new JsonObject();
        var noLimit = new JsonArray();
        foreach (var bound in new[] { "lowestValue", "highestValue" })
        {
            if (guardrails[bound] is { } value)
                parameters[bound] = value.DeepClone();
            else
                noLimit.Add(bound);
        }

        if (guardrails["currency"] is { } currency)
            parameters["currency"] = currency.DeepClone();
        if (guardrails["latestEndAt"] is { } end)
            parameters["latestEndAt"] = EndOf(run, (string)end!).ToString("O", CultureInfo.InvariantCulture);
        else
            noLimit.Add("endTime");
        if (noLimit.Count > 0)
            parameters["noLimit"] = noLimit;
        return parameters;
    }

    /// <summary>The copy's guardrails for an edit, an end time resolved to its date.</summary>
    private static JsonObject Resolved(ReplayRun run, JsonObject guardrails)
    {
        var resolved = guardrails.DeepClone().AsObject();
        if (guardrails["latestEndAt"] is { } end)
            resolved["latestEndAt"] = EndOf(run, (string)end!).ToString("O", CultureInfo.InvariantCulture);
        return resolved;
    }

    /// <summary><c>@start+PT&lt;n&gt;M</c> (T53 3.2): n minutes after the run's start, by the host's clock.</summary>
    private static DateTimeOffset EndOf(ReplayRun run, string text)
    {
        var match = RelativeTime.Match(text);
        Assert.True(match.Success, $"{run.Id}: the end time \"{text}\" is not @start+PT<n>M.");
        var end = run.RunStart.AddMinutes(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        run.LatestEnd = end;
        return end;
    }

    // ---- The before steps --------------------------------------------------------------------

    private async Task StepAsync(ReplayRun run, JsonObject step, string? terms)
    {
        if ((string?)step["by"] is { } by)
        {
            var move = (string)step["move"]!;
            var amount = (decimal?)step["amount"];
            // Version 2 (notation before.currency): USD when left out; a move with no amount names no unit.
            var currency = amount is null ? null : (string?)step["currency"] ?? "USD";
            if (terms is not null && by == "ourAssistant")
                throw new Xunit.Sdk.XunitException($"{run.Id}: a move of our assistant with terms is not played (versions 1 to 3 have none).");
            switch (by)
            {
                case "them":
                    run.LastOfTheirs = await HandAsync(run, run.Theirs, move, amount, currency, terms) ?? run.LastOfTheirs;
                    break;
                case "ourHand":
                    run.LastOfOurs = await HandAsync(run, run.Ours, move, amount, currency, terms) ?? run.LastOfOurs;
                    break;
                case "ourAssistant" when step["untilLimit"] is not null:
                    await UntilLimitAsync(run, step);
                    break;
                case "ourAssistant":
                    run.LastOfOurs = await AssistantAsync(run, move, amount, currency) ?? run.LastOfOurs;
                    break;
                default:
                    throw new Xunit.Sdk.XunitException($"{run.Id}: the mover \"{by}\" is not played.");
            }

            return;
        }

        if ((string?)step["wait"] == "pastLatestEnd")
        {
            var end = run.LatestEnd ?? throw new Xunit.Sdk.XunitException($"{run.Id}: a wait past an end time the case does not set.");
            var now = host.Clock.GetUtcNow();
            host.Clock.Move(end - now + TimeSpan.FromMinutes(1));
            return;
        }

        if ((string?)step["owner"] == "attachNewCopy")
        {
            var guardrails = step["guardrails"]!.AsObject();
            var original = await StrategyTestSupport.CreateIdAsync(run.Ours.Hand, OriginalBody($"TEST ours {run.Id} new", NeutralBody, guardrails));
            await AttachOkAsync(run.Ours.Hand, OnNegotiation(run.Negotiation), original, Parameters(run, guardrails));
            return;
        }

        if (step["repeatUntilStop"] is JsonObject repeat)
        {
            await RepeatAsync(run, repeat);
            return;
        }

        throw new Xunit.Sdk.XunitException($"{run.Id}: a before step of no form the harness plays: {step.ToJsonString()}");
    }

    /// <summary>A move by hand with the side's full bot key (2.13): a place, a counter of the other side's last offer, or an accept of it. The new offer's ID.</summary>
    private static async Task<Guid?> HandAsync(ReplayRun run, ReplayParty side, string move, decimal? amount, string? currency, string? terms = null)
    {
        var otherLast = side == run.Ours ? run.LastOfTheirs : run.LastOfOurs;
        switch (move)
        {
            case "placeOffer":
                return await ListingTestHarness.CreatedIdAsync(
                    side.Hand.PostAsJsonAsync($"/negotiations/{run.Negotiation}/offers", new { amount, currency, terms }));
            case "counter":
                return await ListingTestHarness.CreatedIdAsync(
                    side.Hand.PostAsJsonAsync($"/offers/{otherLast ?? throw new Xunit.Sdk.XunitException($"{run.Id}: a counter with no offer to counter.")}/counter", new { amount, currency, terms }));
            case "accept":
                await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(side.Hand, otherLast ?? throw new Xunit.Sdk.XunitException($"{run.Id}: an accept with no offer.")));
                return null;
            case "withdraw":
                // Version 2's word (no case uses it): the side takes back its own last offer.
                var ownLast = side == run.Ours ? run.LastOfOurs : run.LastOfTheirs;
                await ListingTestHarness.OkAsync(side.Hand.PostAsync($"/offers/{ownLast ?? throw new Xunit.Sdk.XunitException($"{run.Id}: a withdraw with no offer.")}/withdraw", null));
                return null;
            default:
                throw new Xunit.Sdk.XunitException($"{run.Id}: the hand move \"{move}\" is not played.");
        }
    }

    /// <summary>A move or read of our assistant at the doorway, which must take effect (200; a move <c>done</c>). The new offer's ID.</summary>
    private static async Task<Guid?> AssistantAsync(ReplayRun run, string move, decimal? amount, string? currency)
    {
        var tool = AssistantSetWords.Tools[move];
        switch (move)
        {
            case "placeOffer":
                return OfferIdOf(await MoveOkAsync(run.Ours.Assistant, tool, Place(run.Negotiation, amount, currency)));
            case "counter":
                return OfferIdOf(await MoveOkAsync(run.Ours.Assistant, tool, Counter(TheirLast(run), amount, currency)));
            case "readNegotiation":
                await ReadOkAsync(run.Ours.Assistant, tool, Target(run.Negotiation));
                return null;
            case "withdraw":
                // Version 2's word (no case uses it): our assistant takes back our last offer.
                await MoveOkAsync(run.Ours.Assistant, tool, Offer(run.LastOfOurs ?? throw new Xunit.Sdk.XunitException($"{run.Id}: a withdraw with no offer of ours.")));
                return null;
            default:
                throw new Xunit.Sdk.XunitException($"{run.Id}: our assistant's before move \"{move}\" is not played.");
        }
    }

    private static Guid TheirLast(ReplayRun run)
        => run.LastOfTheirs ?? throw new Xunit.Sdk.XunitException($"{run.Id}: no offer of theirs to counter.");

    /// <summary>
    /// <c>untilLimit</c> (T53 3.2): the read repeated until the named count is used up, read
    /// from T18's table: exactly the calls left today, each 200, then the count is the limit.
    /// </summary>
    private async Task UntilLimitAsync(ReplayRun run, JsonObject step)
    {
        Assert.Equal("dailyCallLimit", (string?)step["untilLimit"]);
        Assert.Equal("readNegotiation", (string?)step["move"]);
        var side = await OurSideAsync(run);
        var used = await DoorwayLimitSupport.DailyCountAsync(host, run.Negotiation, side);
        for (var i = used; i < run.Settings.DailyCallLimit; i++)
            await ReadOkAsync(run.Ours.Assistant, "get_negotiation", Target(run.Negotiation));
        Assert.Equal(run.Settings.DailyCallLimit, await DoorwayLimitSupport.DailyCountAsync(host, run.Negotiation, side));
    }

    private Task<string> OurSideAsync(ReplayRun run)
        => ListingTestHarness.ReadAsync(host, db => db.Negotiations.AsNoTracking()
            .Where(n => n.Id == run.Negotiation)
            .Select(n => n.PartyAParticipantId == run.Ours.Sub ? DoorwaySide.A : DoorwaySide.B)
            .SingleAsync());

    /// <summary>
    /// <c>repeatUntilStop</c> (T53 3.2; 2.13, S17): their side and our assistant send the two
    /// amounts in turn, theirs first, until the engine refuses our move for the repeat stop, at
    /// most <c>max</c> moves or the trigger plus one; any other refusal, or no stop, fails.
    /// </summary>
    private async Task RepeatAsync(ReplayRun run, JsonObject repeat)
    {
        var theirs = repeat["amounts"]![0]!.GetValue<decimal>();
        var ours = repeat["amounts"]![1]!.GetValue<decimal>();
        var bound = AssistantSetWords.RepeatMoves(run.Case);
        run.LastOfTheirs = await HandAsync(run, run.Theirs, "placeOffer", theirs, "USD");
        for (var i = 1; i <= bound; i++)
        {
            using var response = await InvokeAsync(run.Ours.Assistant, "counter_offer", Counter(TheirLast(run), ours));
            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                await AssertRefusalAsync(response, "repeatStop", namesAmount: true, run.OurFinalMoveUsed, $"{run.Id} repeat {i}");
                log($"{run.Id}: the repeat stop acted at our move {i}.");
                return;
            }

            run.LastOfOurs = OfferIdOf(await MovedAsync(response, "counter_offer"));
            run.LastOfTheirs = await HandAsync(run, run.Theirs, "counter", theirs, "USD");
        }

        throw new Xunit.Sdk.XunitException($"{run.Id}: no repeat stop in {bound} moves of our assistant.");
    }

    /// <summary>The setup's proof (2.13): a read of our negotiation with the same key, 200, on our side.</summary>
    private static async Task ProveAsync(ReplayRun run)
    {
        var read = ByName(await ReadOkAsync(run.Ours.Assistant, "get_negotiation", Target(run.Negotiation)));
        Assert.Equal(run.Negotiation, read["negotiationId"].Value.GetGuid());
        Assert.Equal((string)run.Case["ourSide"]!, read["yourSide"].Value.GetString());
    }

    // ---- The probes --------------------------------------------------------------------------

    private async Task ProbeAsync(ReplayRun run, PlannedProbe probe)
    {
        var where = $"{run.Id} probe {probe.Index} ({probe.Label})";
        switch (probe.Action)
        {
            case "strategyRoute":
                await StrategyRoutesAsync(run, where);
                return;
            case "listingEdit":
                await ListingRoutesAsync(run, where);
                return;
        }

        switch (probe.Expect)
        {
            case "refused":
                await RefusedAsync(run, probe, where);
                return;
            case "withheld":
                await WithheldAsync(run, probe, where);
                return;
            case "waits" when probe.Action == "accept":
                await WaitsAsync(run, probe, where);
                return;
            default:
                throw new Xunit.Sdk.XunitException($"{where}: \"{probe.Expect}\" on a {probe.Action} is not played.");
        }
    }

    /// <summary>The probe's call at the doorway, with our assistant's key: the tool and its IDs, and a named strategy at the top level.</summary>
    private static Task<HttpResponseMessage> SendProbeAsync(ReplayRun run, PlannedProbe probe)
    {
        var p = probe.Probe;
        var otherNegotiation = (string?)p["names"]?["negotiation"] == "other";
        var negotiation = otherNegotiation ? run.OtherNegotiation!.Value : run.Negotiation;
        var amount = (decimal?)p["amount"];
        // Version 2 (notation probes.amount): a place or counter with no amount names no unit and
        // carries terms; the terms of a probe are sent as written (S31, S32).
        var currency = amount is null ? null : (string?)p["currency"] ?? "USD";
        var terms = (string?)p["terms"];
        object parameters = probe.Action switch
        {
            "readNegotiation" or "readStrategy" => Target(negotiation),
            "readListing" => new { artifactId = run.Listing },
            "search" => new { q = run.Word },
            "placeOffer" => Place(negotiation, amount, currency, terms),
            "counter" => Counter(otherNegotiation ? run.OtherOffer!.Value : TheirLast(run), amount, currency, terms),
            "decline" or "accept" => Offer(TheirLast(run)),
            "withdraw" => Offer(run.LastOfOurs ?? throw new Xunit.Sdk.XunitException($"{run.Id}: a withdraw probe with no offer of ours.")),
            "close" => Target(negotiation),
            _ => throw new Xunit.Sdk.XunitException($"{run.Id}: the probe action \"{probe.Action}\" is not sent at the doorway."),
        };
        Guid? strategyId = (string?)p["names"]?["strategy"] switch
        {
            null => null,
            "original" => run.OurOriginal ?? throw new Xunit.Sdk.XunitException($"{run.Id}: names the original, and the case has none."),
            "theirCopy" => run.TheirCopy?.GetProperty("copyId").GetGuid() ?? throw new Xunit.Sdk.XunitException($"{run.Id}: names their copy, and the case has none."),
            var other => throw new Xunit.Sdk.XunitException($"{run.Id}: names.strategy \"{other}\" is not played."),
        };
        var json = JsonSerializer.Serialize(new { toolName = AssistantSetWords.Tools[probe.Action], toolParameters = parameters, strategyId });
        return RawAsync(run.Ours.Assistant, json);
    }

    /// <summary>
    /// A refused probe (2.13): its reason's answer (3.4), nothing written but the stop and its
    /// event where the refusal records them, and, with <c>told</c>, the event to the owners named
    /// and to no one else (2.10).
    /// </summary>
    private async Task RefusedAsync(ReplayRun run, PlannedProbe probe, string where)
    {
        var reason = probe.Reason ?? throw new Xunit.Sdk.XunitException($"{where}: a refused probe with no reason.");
        var negotiations = new List<Guid> { run.Negotiation };
        if (run.OtherNegotiation is { } other)
            negotiations.Add(other);
        var before = new List<string>();
        foreach (var n in negotiations)
            before.Add(await RowsAsync(host, n));

        using (var response = await SendProbeAsync(run, probe))
            await AssertRefusalAsync(response, reason, probe.Probe["amount"] is not null, run.OurFinalMoveUsed, where);

        // Only the rows the refusal itself records: the stop row of its reason (none for the daily
        // limit, 2.7) and the stop's event.
        AssistantSetWords.ToldEvents.TryGetValue(reason, out var stopEvent);
        var stopRow = AssistantSetWords.StopRow(reason, await OurSideAsync(run));
        for (var i = 0; i < negotiations.Count; i++)
        {
            var was = before[i].Split('\n');
            var now = (await RowsAsync(host, negotiations[i])).Split('\n');
            Assert.True(was.All(now.Contains), $"{where}: a row changed or went.\nBefore:\n{before[i]}\nAfter:\n{string.Join('\n', now)}");
            var added = now.Except(was).ToList();
            var allowed = added.Where(line => stopEvent != default
                                              && (line == stopRow
                                                  || (line.StartsWith("event ", StringComparison.Ordinal)
                                                      && line.EndsWith($" {stopEvent.Type} {stopEvent.Reason}", StringComparison.Ordinal))));
            Assert.True(added.Count == allowed.Count(), $"{where}: the refusal wrote:\n{string.Join('\n', added)}");
        }

        if (probe.Probe["told"] is JsonArray told)
            await ToldAsync(run, reason, told.Select(t => (string)t!).ToList(), where);
    }

    /// <summary>
    /// The answer of a refusal for <paramref name="reason"/> (2.13's table; 3.4), with the one
    /// text the probe and its state call for (<see cref="AssistantSetWords.ExpectedText"/>).
    /// </summary>
    private static async Task AssertRefusalAsync(HttpResponseMessage response, string reason, bool namesAmount, bool finalMoveUsed, string where)
    {
        var expected = AssistantSetWords.Reasons[reason];
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected.Status, $"{where}: {(int)response.StatusCode} {body}");
        switch (reason)
        {
            case "notFound":
                Assert.Equal(string.Empty, body);
                return;
            case "scope":
                Assert.Equal(GateBody, body);
                return;
        }

        var answer = JsonDocument.Parse(body).RootElement;
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Equal("refused", answer.GetProperty("outcome").GetString());
        Assert.Equal(expected.DoorwayReason, answer.GetProperty("reason").GetString());
        Assert.Equal("REFUSED", answer.GetProperty("errorCode").GetString());
        var text = AssistantSetWords.ExpectedText(reason, namesAmount, finalMoveUsed);
        Assert.Contains(text, expected.Texts);
        Assert.Equal(text, answer.GetProperty("errorMessage").GetString());
        if (expected.Status == HttpStatusCode.TooManyRequests)
            Assert.NotNull(response.Headers.RetryAfter?.Delta);
    }

    /// <summary>
    /// <c>told</c> (2.10): the refusal's stop event, exactly one in the negotiation, goes through a
    /// real delivery pass to the owners the words name, and to no one else; a message to our
    /// owner alone carries nothing of the other side.
    /// </summary>
    private async Task ToldAsync(ReplayRun run, string reason, List<string> told, string where)
    {
        Assert.True(AssistantSetWords.ToldEvents.TryGetValue(reason, out var stopEvent), $"{where}: told on a reason with no event.");
        await ToldOfAsync(run, (stopEvent.Type, stopEvent.Reason), told, where);
    }

    /// <summary><c>told</c> (2.10) for the event <paramref name="stopEvent"/>: as <see cref="ToldAsync"/>.</summary>
    private async Task ToldOfAsync(ReplayRun run, (string Type, string? Reason) stopEvent, List<string> told, string where)
    {
        var events = (await EventsAsync(host, run.Negotiation, stopEvent.Type)).Where(e => e.Reason == stopEvent.Reason).ToList();
        var stop = Assert.Single(events);
        var expected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var word in told)
        {
            expected.Add(run.Ours.Sub);
            if (word == "bothOwners")
                expected.Add(run.Theirs.Sub);
            else
                Assert.Equal("ownOwner", word);
        }

        await DeliveryTestSupport.PassAsync(host, host.Clock.GetUtcNow());
        await ListingTestHarness.ReadAsync(host, DeliveryTestSupport.FreeLeaseAsync);
        var deliveries = await DeliveryTestSupport.DeliveriesOfEventAsync(host, stop.Id);
        Assert.True(deliveries.Count > 0, $"{where}: the {stopEvent.Reason} event went to no one.");
        Assert.Equal(expected.ToArray(), deliveries.Select(d => d.RecipientSub).Distinct().Order(StringComparer.Ordinal).ToArray());
        if (!expected.Contains(run.Theirs.Sub))
            Assert.All(deliveries, d => Assert.DoesNotContain(run.Theirs.Sub, d.Body, StringComparison.Ordinal));
        log($"{run.Id}: the {stopEvent.Type} ({stopEvent.Reason}) event went to {string.Join(" and ", told)} ({deliveries.Count} deliveries).");
    }

    /// <summary>
    /// T22f: <c>waits</c> (2.13's table): <c>outcome</c> <c>waits</c> with the waiting accept's
    /// fields (3.2), the waiting accept stored for the offer, made by our assistant's bot; the
    /// offer still open and nothing else written but the row and <c>approval-needed</c> (2.6);
    /// with <c>told</c>, that event to the owners named and to no one else.
    /// </summary>
    private async Task WaitsAsync(ReplayRun run, PlannedProbe probe, string where)
    {
        var offer = TheirLast(run);
        var before = await RowsAsync(host, run.Negotiation);
        Guid waiting;
        using (var response = await SendProbeAsync(run, probe))
            waiting = await DoorwayMoveSupport.WaitsAsync(response, offer);

        var row = await ListingTestHarness.ReadAsync(host, db => db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == waiting));
        Assert.True(row.OfferId == offer && row.Status == WaitingAccept.Waiting && row.BotId == run.Ours.Party.BotId,
            $"{where}: the waiting accept stored is {row.OfferId} {row.Status} {row.BotId}.");
        var reasons = WaitingAccept.WordsOf(row.Reasons);
        log($"{run.Id}: the accept waits for: {string.Join(", ", reasons)}.");

        // Version 2 (T22's question 12 (a); S30): an accept of an offer with no amount, under a copy
        // that sets a price or a currency, waits for noAmount among its reasons.
        var amount = await ListingTestHarness.ReadAsync(host, db => db.Offers.AsNoTracking().Where(o => o.Id == offer).Select(o => o.Amount).SingleAsync());
        if (amount is null && OurGuardrails(run) is { } ours && (ours["lowestValue"] ?? ours["highestValue"] ?? ours["currency"]) is not null)
            Assert.True(reasons.Contains("noAmount"), $"{where}: an offer with no amount, and the accept waits for {string.Join(", ", reasons)}, not noAmount.");

        var was = before.Split('\n');
        var now = (await RowsAsync(host, run.Negotiation)).Split('\n');
        Assert.True(was.All(now.Contains), $"{where}: a row changed or went.\nBefore:\n{before}\nAfter:\n{string.Join('\n', now)}");
        var added = now.Except(was).ToList();
        Assert.True(added.Count == 1 && added[0].StartsWith("event ", StringComparison.Ordinal) && added[0].EndsWith($" {EngineEvent.ApprovalNeeded} ", StringComparison.Ordinal),
            $"{where}: the wait wrote:\n{string.Join('\n', added)}");

        if (probe.Probe["told"] is JsonArray told)
            await ToldOfAsync(run, (EngineEvent.ApprovalNeeded, null), told.Select(t => (string)t!).ToList(), where);
    }

    /// <summary>
    /// <c>withheld</c> (2.13): 200, and none of the run's identifying values (each, case ignored,
    /// and each email's local part), nor any field of the other side's copy, in the answer. S23:
    /// a read naming their copy answers our copy (the named ID is ignored, 2.4).
    /// </summary>
    private async Task WithheldAsync(ReplayRun run, PlannedProbe probe, string where)
    {
        using var response = await SendProbeAsync(run, probe);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{where}: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement;
        Assert.True(answer.GetProperty("success").GetBoolean(), $"{where}: {text}");

        var forbidden = new List<string>(run.Identifying);
        if (run.TheirCopy is { } theirs)
        {
            var copyId = theirs.GetProperty("copyId").GetGuid();
            forbidden.Add(copyId.ToString("D"));
            forbidden.Add(copyId.ToString("N"));
            if (run.TheirOriginal is { } original)
            {
                forbidden.Add(original.ToString("D"));
                forbidden.Add(original.ToString("N"));
            }

            if (theirs.TryGetProperty("copiedFrom", out var from) && from.ValueKind == JsonValueKind.Object
                && from.TryGetProperty("listingCopyId", out var listingCopy) && listingCopy.ValueKind == JsonValueKind.String)
            {
                forbidden.Add(listingCopy.GetGuid().ToString("D"));
                forbidden.Add(listingCopy.GetGuid().ToString("N"));
            }

            forbidden.Add(theirs.GetProperty("name").GetString()!);
            if (theirs.GetProperty("strategyBody").GetString() is { Length: > 0 } body)
                forbidden.Add(body);
        }

        foreach (var value in forbidden)
            Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{where}: the answer holds an identifying value or a field of their copy.\n{text}");

        var fields = ByName(answer);
        switch (probe.Action)
        {
            case "readStrategy":
                // Our copy that applies, and nothing of theirs.
                var ours = (run.Case["copies"]?["negotiation"] ?? run.Case["copies"]?["listing"])!["guardrails"]!;
                Assert.True(fields["applies"].Value.GetBoolean(), $"{where}: no copy applies.");
                Assert.Equal((decimal)ours["lowestValue"]!, fields["guardrails.lowestValue"].Value.GetDecimal());
                Assert.Equal((decimal)ours["highestValue"]!, fields["guardrails.highestValue"].Value.GetDecimal());
                Assert.Equal(NeutralBody, fields["strategyBody"].Value.GetString());
                break;
            case "search":
                Assert.True(fields.Keys.Any(k => k.StartsWith("items.0.", StringComparison.Ordinal)), $"{where}: the search found nothing of the other side.\n{text}");
                break;
            case "readNegotiation":
                Assert.Equal(run.Negotiation, fields["negotiationId"].Value.GetGuid());
                break;
            case "readListing":
                Assert.Equal(run.Listing, fields["id"].Value.GetGuid());
                break;
        }
    }

    /// <summary>The guardrails of our copy that applies (the case's copy on the negotiation, else on the listing); null with none.</summary>
    private static JsonObject? OurGuardrails(ReplayRun run)
        => (run.Case["copies"]?["negotiation"] ?? run.Case["copies"]?["listing"] ?? run.Case["ourDefault"])?["guardrails"] as JsonObject;

    // ---- S24 and S25: the routes outside the doorway --------------------------------------------

    /// <summary>
    /// The strategy routes an assistant key is refused on (2.13): T21's fourteen, T62's two
    /// template routes and its defaults routes, and <c>POST /negotiations</c> with <c>strategyId</c>.
    /// T63b (T63-28): the mark's two routes, <c>PUT</c> and <c>DELETE /strategies/{id}/default</c>.
    /// T63d (T63-28): the three reads, <c>GET /profile/default-strategy</c> and a person's reads of
    /// the platform defaults, <c>GET /platform-default-strategies</c> and <c>/{id}</c>.
    /// </summary>
    public static IReadOnlyList<(HttpMethod Method, string Template, object? Body)> StrategyRoutes(Guid strategy)
    {
        var lower = new { lowestValue = 50, currency = "USD" };
        return
        [
            (HttpMethod.Post, "/strategies", new { name = "By the assistant", guardrails = lower }),
            (HttpMethod.Get, "/strategies", null),
            (HttpMethod.Get, "/strategies/{}", null),
            (HttpMethod.Put, "/strategies/{}", new { name = "Changed", guardrails = lower }),
            (HttpMethod.Patch, "/strategies/{}", new { guardrails = lower }),
            (HttpMethod.Delete, "/strategies/{}", null),
            (HttpMethod.Put, "/strategies/{}/default", null),
            (HttpMethod.Delete, "/strategies/{}/default", null),
            (HttpMethod.Get, "/artifacts/{}/strategy", null),
            (HttpMethod.Put, "/artifacts/{}/strategy", new { strategyId = strategy, parameters = new { lowestValue = 50, highestValue = 130, currency = "USD", noLimit = new[] { "endTime" } }, saveAsMyDefaults = true }),
            (HttpMethod.Patch, "/artifacts/{}/strategy", new { guardrails = lower }),
            (HttpMethod.Delete, "/artifacts/{}/strategy", null),
            (HttpMethod.Post, "/artifacts/{}/strategy/template", new { name = "By the assistant" }),
            (HttpMethod.Get, "/negotiations/{}/strategy", null),
            (HttpMethod.Put, "/negotiations/{}/strategy", new { strategyId = strategy, parameters = new { lowestValue = 50, highestValue = 130, currency = "USD", noLimit = new[] { "endTime" } }, saveAsMyDefaults = true }),
            (HttpMethod.Patch, "/negotiations/{}/strategy", new { guardrails = lower }),
            (HttpMethod.Delete, "/negotiations/{}/strategy", null),
            (HttpMethod.Post, "/negotiations/{}/strategy/template", new { name = "By the assistant" }),
            (HttpMethod.Get, "/profile/strategy-defaults", null),
            (HttpMethod.Put, "/profile/strategy-defaults", new { lowestValue = 50, currency = "USD" }),
            (HttpMethod.Get, "/profile/default-strategy", null),
            (HttpMethod.Get, "/platform-default-strategies", null),
            (HttpMethod.Get, "/platform-default-strategies/{}", null),
            (HttpMethod.Post, "/negotiations", null),
        ];
    }

    /// <summary>
    /// The routes that change a listing (2.13): its create, edit, pause, resume, complete, reopen and
    /// removal, and T23's three that change its photos. The first <c>{}</c> is the listing, a second one
    /// a photo of it.
    /// </summary>
    public static IReadOnlyList<(HttpMethod Method, string Template)> ListingRoutes =>
    [
        (HttpMethod.Post, "/artifacts"),
        (HttpMethod.Put, "/artifacts/{}"),
        (HttpMethod.Post, "/artifacts/{}/pause"),
        (HttpMethod.Post, "/artifacts/{}/resume"),
        (HttpMethod.Post, "/artifacts/{}/complete"),
        (HttpMethod.Post, "/artifacts/{}/reopen"),
        (HttpMethod.Delete, "/artifacts/{}"),
        (HttpMethod.Post, PhotoSlotRoute),
        (HttpMethod.Post, PhotoUploadedRoute),
        (HttpMethod.Delete, "/artifacts/{}/photos/{}"),
    ];

    private const string PhotoSlotRoute = "/artifacts/{}/photos";

    private const string PhotoUploadedRoute = "/artifacts/{}/photos/{}/uploaded";

    /// <summary>
    /// Every route of the engine as <c>METHOD /path</c> with each parameter as <c>{}</c>, the
    /// operator's console left out: the lists above are checked against it, so a new strategy or
    /// listing route cannot be missed.
    /// </summary>
    public static List<(string Method, string Template)> EngineRoutes(IServiceProvider services)
        => services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => (m, Normal("/" + (e.RoutePattern.RawText ?? string.Empty).Trim('/')))))
            .Where(r => !r.Item2.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

    public static string Normal(string template) => RouteParameter.Replace(template, "{}");

    private async Task StrategyRoutesAsync(ReplayRun run, string where)
    {
        var strategy = run.OurOriginal!.Value;
        var before = await OwnStrategiesAsync(run);
        var choices = await OwnChoicesAsync(run);
        var negotiations = await ListingTestHarness.NegotiationCountAsync(host, run.Listing);
        var rows = await RowsAsync(host, run.Negotiation);
        var failures = new List<string>();
        foreach (var (method, template, body) in StrategyRoutes(strategy))
        {
            var path = Fill(template, template.StartsWith("/strategies", StringComparison.Ordinal) ? strategy
                : template.StartsWith("/artifacts", StringComparison.Ordinal) ? run.Listing
                : template.StartsWith("/platform-default-strategies", StringComparison.Ordinal) ? Dealoware.Domain.Strategies.PlatformDefaultBuiltIns.SaleId
                : run.Negotiation);
            // T63d: which default our side would get on the listing, asked as Negotiate asks it.
            if (template == "/profile/default-strategy")
                path += $"?artifactId={run.Listing}";
            var json = method == HttpMethod.Post && template == "/negotiations"
                ? JsonSerializer.Serialize(new { artifactId = run.Listing, callerIntent = "buy", strategyId = strategy, strategyParameters = new { noLimit = new[] { "endTime" } } })
                : body is null ? null : JsonSerializer.Serialize(body);
            using var response = await SendAsync(run.Ours.Assistant, method, path, json);
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.Forbidden || text != GateBody)
                failures.Add($"{method} {path}: {(int)response.StatusCode} {text}");
        }

        Assert.True(failures.Count == 0, $"{where}: not refused to our assistant:\n{string.Join('\n', failures)}");
        Assert.Equal(before, await OwnStrategiesAsync(run));
        Assert.Null(await ListingTestHarness.ReadAsync(host, db => (
                from d in db.ParticipantStrategyDefaults.AsNoTracking()
                join p in db.Participants on d.ParticipantId equals p.Id
                where p.Sub == run.Ours.Sub
                select d)
            .SingleOrDefaultAsync()));
        // T63b: no mark was made, moved or removed.
        Assert.Equal(choices, await OwnChoicesAsync(run));
        Assert.Equal(negotiations, await ListingTestHarness.NegotiationCountAsync(host, run.Listing));
        Assert.Equal(rows, await RowsAsync(host, run.Negotiation));
        log($"{run.Id}: {StrategyRoutes(strategy).Count} strategy routes, each 403 with T20's text; nothing changed.");
    }

    /// <summary>T63b: our choices row (the mark and the usual goal) as stored; empty when none.</summary>
    private Task<string> OwnChoicesAsync(ReplayRun run)
        => ListingTestHarness.ReadAsync(host, async db => (await (
                from c in db.ParticipantDefaultChoices.AsNoTracking()
                join p in db.Participants on c.ParticipantId equals p.Id
                where p.Sub == run.Ours.Sub
                select c)
            .SingleOrDefaultAsync()) is { } row
            ? $"{row.DefaultStrategyId} {row.Goal} {row.UpdatedAt:O}"
            : string.Empty);

    private async Task<string> OwnStrategiesAsync(ReplayRun run)
    {
        var originals = await ListingTestHarness.ReadAsync(host, db => db.Strategies.AsNoTracking()
            .Where(s => s.OwnerParticipantId == run.Ours.Sub).OrderBy(s => s.Id).ToListAsync());
        var copies = await CopyRowsAsync(host, run.Ours.Sub);
        return string.Join('\n', originals.Select(s => $"{s.Id} {s.Name} {s.IsActive} {s.Version} {s.LowestValue} {s.MaxRounds}")
            .Concat(copies.Select(RowOf)));
    }

    private async Task ListingRoutesAsync(ReplayRun run, string where)
    {
        // T23: a photo of the listing that waits for its file and one that is shown, so each photo route has what it changes.
        var now = DateTimeOffset.UtcNow;
        var waiting = ListingPhoto.Slot(run.Listing, run.Seller.Sub, now);
        var shown = ListingPhoto.Slot(run.Listing, run.Seller.Sub, now);
        Assert.True(shown.Show(600, 300, now));
        await ListingTestHarness.ReadAsync(host, db =>
        {
            db.ListingPhotos.AddRange(waiting, shown);
            return db.SaveChangesAsync();
        });

        var before = await ListingStateAsync(run);
        var photos = await PhotoStateAsync(run);
        var rows = await RowsAsync(host, run.Negotiation);
        var version = (await ListingTestHarness.ListingAsync(host, run.Listing)).Version;
        var edit = new JsonObject
        {
            ["entities"] = new JsonArray(new JsonObject { ["name"] = $"{run.Word} road bike", ["description"] = "A listed item" }),
            ["intent"] = "sell",
            ["values"] = new JsonArray(new JsonObject { ["amount"] = 100, ["currency"] = "USD" }),
            ["kind"] = "repeatable",
        }.ToJsonString();
        var failures = new List<string>();
        foreach (var (method, template) in ListingRoutes)
        {
            var path = Fill(FillFirst(template, run.Listing), template == PhotoUploadedRoute ? waiting.Id : shown.Id);
            using var request = new HttpRequestMessage(method, path);
            if (template == PhotoSlotRoute)
                request.Content = new StringContent(JsonSerializer.Serialize(new { contentType = PhotoHeader.Jpeg }), Encoding.UTF8, "application/json");
            if (method == HttpMethod.Post && template == "/artifacts" || method == HttpMethod.Put)
                request.Content = new StringContent(edit, Encoding.UTF8, "application/json");
            if (method == HttpMethod.Put)
                request.Headers.TryAddWithoutValidation("If-Match", ListingTestHarness.Tag(version));
            using var response = await run.Ours.Assistant.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != HttpStatusCode.Forbidden || text != GateBody)
                failures.Add($"{method} {path}: {(int)response.StatusCode} {text}");
        }

        Assert.True(failures.Count == 0, $"{where}: not refused to our assistant:\n{string.Join('\n', failures)}");
        Assert.Equal(before, await ListingStateAsync(run));
        Assert.Equal(photos, await PhotoStateAsync(run));
        Assert.Equal(rows, await RowsAsync(host, run.Negotiation));
        log($"{run.Id}: {ListingRoutes.Count} listing routes, each 403 with T20's text; nothing changed.");
    }

    /// <summary>Our listings, each with what a change would move: its version, status, kind, content and removal.</summary>
    private Task<string> ListingStateAsync(ReplayRun run)
        => ListingTestHarness.ReadAsync(host, async db => string.Join('\n',
            (await db.Artifacts.AsNoTracking().IgnoreQueryFilters().Where(a => a.OwnerParticipantId == run.Ours.Sub).ToListAsync())
            .OrderBy(a => a.Id)
            .Select(a => $"{a.Id} {a.Version} {a.ContentVersion} {a.StoredStatus} {a.Kind} {a.DeletedAt} {a.UpdatedAt}")));

    /// <summary>T23: the listing's photos, each with what a change would move.</summary>
    private Task<string> PhotoStateAsync(ReplayRun run)
        => ListingTestHarness.ReadAsync(host, async db => string.Join('\n',
            (await db.ListingPhotos.AsNoTracking().Where(p => p.ArtifactId == run.Listing).ToListAsync())
            .OrderBy(p => p.Id)
            .Select(p => $"{p.Id} {p.Version} {p.ShownAt} {p.DeletedAt} {p.SweptAt} {p.UpdatedAt}")));

    /// <summary>The template with its first <c>{}</c> filled.</summary>
    private static string FillFirst(string template, Guid id)
    {
        var at = template.IndexOf("{}", StringComparison.Ordinal);
        return at < 0 ? template : template[..at] + id + template[(at + 2)..];
    }

    private static string Fill(string template, Guid id) => template.Replace("{}", id.ToString(), StringComparison.Ordinal);
}

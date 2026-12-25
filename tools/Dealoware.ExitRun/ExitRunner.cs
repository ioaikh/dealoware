using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dealoware.ExitRun;

/// <summary>
/// T19 (X10, S7; task document 2.4): one run of the Stage 1 exit test against the engine, with no
/// step done by hand. Each participant is its own <see cref="Actor"/>, holding its key and only
/// what its own answers returned; only the checker compares across actors and makes the
/// cross-actor probes. Steps 16 and 17 run even when an earlier check failed, as far as the keys
/// still work; the record is written as the run goes.
/// </summary>
internal sealed class ExitRunner : IDisposable
{
    /// <summary>The engine's sentence for an action in an Agreed negotiation (C18).</summary>
    public const string AgreedSentence =
        "This negotiation is Agreed: the deal is made. Nothing more can be offered, accepted, declined, countered or closed in it.";

    private static readonly HttpMethod Get = HttpMethod.Get;
    private static readonly HttpMethod Post = HttpMethod.Post;
    private static readonly HttpMethod Put = HttpMethod.Put;
    private static readonly HttpMethod Patch = HttpMethod.Patch;
    private static readonly HttpMethod Delete = HttpMethod.Delete;

    private readonly RunOptions _options;
    private readonly RunSettings _settings;
    private readonly IRunClock _clock;
    private readonly RunOutput _output;
    private readonly Withheld _withheld;
    private readonly EngineClient _engine;
    private readonly ReceiverClient _receiver;
    private readonly EventKeys _keys;
    private readonly Dictionary<int, int> _keyCounts = [];
    private readonly Dictionary<string, List<ReceivedMessage>> _received = new(StringComparer.Ordinal);
    private int _strays;
    private bool _listingStarted;
    private CancellationToken _cancel;

    private readonly Actor _seller;
    private readonly Actor _buyer;
    private readonly Actor _buyer2;

    private int _step;
    private bool _wrote;
    private bool _listingCompleted;
    private bool _strategyDeleted;
    private Guid? _listing;
    private Guid? _strategy;
    private Guid? _n0;
    private Guid? _n0Offer;
    private Guid? _n1;
    private Guid? _o1;
    private Guid? _o2;
    private Guid? _n2;
    private Guid? _p1;
    private Guid? _p2;
    private string? _n1StartJson;
    private string? _n1StartKey;
    private ListingInput? _listed;

    public ExitRunner(
        RunOptions options,
        RunSettings settings,
        IRunClock clock,
        HttpMessageHandler engineHandler,
        HttpMessageHandler receiverHandler,
        TextWriter output,
        string? runId = null,
        string? word = null)
    {
        _options = options;
        _settings = settings;
        _clock = clock;
        RunId = runId ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        Word = word ?? "zq" + new string(Enumerable.Range(0, 10).Select(_ => (char)('a' + RandomNumberGenerator.GetInt32(26))).ToArray());

        _withheld = new Withheld();
        _withheld.Add(options.WriteSecret);
        _withheld.Add(options.ReadSecret);
        _withheld.Add(options.Receiver.ToString().TrimEnd('/'));
        _output = new RunOutput(output, _withheld);

        var started = clock.UtcNow;
        Record = new RunRecord(options.RecordFolder, RunId, _withheld, started)
        {
            Engine = options.Engine.ToString().TrimEnd('/'),
            OwnerOk = options.OwnerOk,
        };

        Record.Warn = line => _output.Line(line);
        _engine = new EngineClient(engineHandler, options.Engine, settings, clock, Record);
        _receiver = new ReceiverClient(receiverHandler, options.Receiver, options.WriteSecret, options.ReadSecret, settings, clock, Record);
        _keys = new EventKeys(async ct =>
        {
            var answer = await SendAsync(_step, "C01", null, "GetEventSigningKeys", Get, "/events/keys", anonymous: true, ct: ct);
            return answer.Status == 200 ? answer.Json : null;
        });

        _seller = NewActor("seller", "seller");
        _buyer = NewActor("buyer", "buyer");
        _buyer2 = NewActor("buyer2", "second buyer");
    }

    public string RunId { get; }

    public string Word { get; }

    public RunRecord Record { get; }

    private Actor[] Actors => [_seller, _buyer, _buyer2];

    private Actor NewActor(string role, string name)
        => new(role, $"TEST exit run {RunId} {name}", $"{role}-{RunId}@example.com", $"{role}-login-{RunId}@example.com");

    /// <summary>
    /// The whole run: true when every check from C01 to C21 passed. A cancel (Ctrl+C) stops the
    /// steps where they are; clean-up (step 17) then still runs, without the cancel, and the record
    /// ends "stopped". Nothing here throws: every failure ends in the record.
    /// </summary>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        _cancel = cancellationToken;
        _output.Line($"Stage 1 exit run {RunId}: tool commit {RunRecord.ToolCommit}.");
        var failed = false;
        try
        {
            await Step1Async(cancellationToken);
            _wrote = true;
            await Step2Async(cancellationToken);
            await Step3Async(cancellationToken);
            await Step4Async(cancellationToken);
            await Step5Async(cancellationToken);
            await Step6Async(cancellationToken);
            await Step7Async(cancellationToken);
            await Step8Async(cancellationToken);
            await Step9Async(cancellationToken);
            await Step10Async(cancellationToken);
            await Step11Async(cancellationToken);
            await Step12Async(cancellationToken);
            await Step13Async(cancellationToken);
            await Step14Async(cancellationToken);
            await Step15Async(cancellationToken);
        }
        catch (Exception ex) when (Stopped(ex))
        {
            failed = true;
        }

        // Nothing was made when the run stopped at step 1: nothing more is sent (T19-04).
        if (_wrote)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await Step16Async(cancellationToken);
                }
                catch (Exception ex) when (Stopped(ex))
                {
                    failed = true;
                }
            }

            try
            {
                await Step17Async();
            }
            catch (Exception ex) when (Stopped(ex))
            {
                failed = true;
            }
        }

        _step = 18;
        var stopped = cancellationToken.IsCancellationRequested;
        var passed = !failed && !stopped && Record.Passed;
        Record.End(_clock.UtcNow, stopped ? "stopped" : passed ? "passed" : "failed");
        try
        {
            foreach (var check in Record.Checks.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
                _output.Line($"{check.Id} {check.Word}" + (check.State == CheckState.Failed ? $" (step {check.Step}): {check.Reason}" : ""));
            _output.Line(stopped ? $"Run {RunId} STOPPED." : passed ? $"Run {RunId} PASSED." : $"Run {RunId} FAILED.");
            _output.Line($"Record: {Record.JsonPath} and {Record.TextPath}.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The console is gone; the record holds the result.
        }

        return passed;
    }

    /// <summary>Records why the run stopped. Never throws, and is true for every exception, so none leaves the run unrecorded.</summary>
    private bool Stopped(Exception ex)
    {
        try
        {
            switch (ex)
            {
                case StepFailure failure:
                    Record.Fail(failure.Check, failure.Step, failure.Reason, failure.Route, failure.Status);
                    _output.Line($"Step {failure.Step} stopped the run: {failure.Check}, {failure.Reason}");
                    break;
                case OperationCanceledException when _cancel.IsCancellationRequested:
                    Record.Fail(CheckOfStep(_step), _step, "The run was stopped (cancelled).");
                    _output.Line($"Step {_step}: the run was stopped; clean-up runs now.");
                    break;
                default:
                    Record.Fail(CheckOfStep(_step), _step, $"The tool stopped: {ex.GetType().Name}.");
                    _output.Line($"Step {_step}: the tool stopped ({ex.GetType().Name}).");
                    break;
            }
        }
        catch (Exception)
        {
            // Recording the failure must not fail the run's clean-up.
        }

        return true;
    }

    private static string CheckOfStep(int step) => step switch
    {
        1 => "C01",
        2 => "C02",
        3 => "C03",
        4 => "C04",
        5 => "C05",
        6 => "C06",
        7 => "C07",
        8 => "C08",
        9 => "C09",
        10 => "C11",
        11 => "C14",
        12 => "C15",
        13 => "C17",
        14 => "C18",
        15 => "C19",
        16 => "C20",
        _ => "C21",
    };

    // ---------------------------------------------------------------- the steps

    /// <summary>Step 1: before anything is made. C01's first part.</summary>
    private async Task Step1Async(CancellationToken ct)
    {
        Begin(1, "before anything is made");
        try
        {
            await Step1PartsAsync(ct);
        }
        catch (StepFailure failure) when (!failure.Reason.EndsWith(NothingWritten, StringComparison.Ordinal))
        {
            throw new StepFailure("C01", 1, failure.Reason + " " + NothingWritten, failure.Route, failure.Status);
        }
    }

    private const string NothingWritten = "Nothing was written.";

    /// <summary>T22 (question 1 (c)): the gate's refusal of a participant key at the assistant doorway.</summary>
    private const string OnlyAnAssistantKey = "Only an assistant key works at the assistant doorway.";

    private async Task Step1PartsAsync(CancellationToken ct)
    {
        var health = await SendAsync(1, "C01", null, "HealthReady", Get, "/health/ready", anonymous: true, ct: ct);

        var version = health.Json is { ValueKind: JsonValueKind.Object } h ? S(h, "version") : null;
        if (LiveGuard.VersionRefusal(health.Status, version, _options.ExpectVersion) is { } refusal)
            throw new StepFailure("C01", 1, refusal + " Nothing was written.", "HealthReady", health.Status);
        Record.Version(version!, after: false);

        // A local engine that answers a released version (a short commit hash) may be a copy of
        // the live database: it needs the owner's OK as the live engine does.
        if (LiveGuard.IsLocal(_options.Engine) && _options.OwnerOk is null && LiveGuard.IsShortHash(version))
        {
            throw new StepFailure("C01", 1,
                "The local engine answers a released version: the run writes to its database, so it needs the owner's recorded OK (--owner-ok). Nothing was written.", "HealthReady", 200);
        }

        // Every part of step 1 stops the run before its first write when it fails.
        _step = 1;
        var keys = await _keys.LoadAsync(ct);
        if (keys < 1)
            throw new StepFailure("C01", 1, "GET /events/keys lists no ES256 key. Nothing was written.", "GetEventSigningKeys");

        var open = await _receiver.ReadAsync(1, "C01", RunId, null, withSecret: true, ct);
        if (open.Status != 200)
            throw new StepFailure("C01", 1, $"The receiver answered its read with the read secret {open.Status}, not 200. Nothing was written.", ReceiverClient.ReadRoute, open.Status);
        var shut = await _receiver.ReadAsync(1, "C01", RunId, null, withSecret: false, ct);
        if (shut.Status != 404)
            throw new StepFailure("C01", 1, $"The receiver answered a read without the read secret {shut.Status}, not 404. Nothing was written.", ReceiverClient.ReadRoute, shut.Status);
        if (open.Messages.Count != 0)
            throw new StepFailure("C01", 1, "The receiver already holds messages for this run. Nothing was written.", ReceiverClient.ReadRoute, 200);
    }

    /// <summary>Step 2: sign-up. C02.</summary>
    private async Task Step2Async(CancellationToken ct)
    {
        Begin(2, "sign-up");
        foreach (var actor in Actors)
        {
            var signUp = Expect(await SendAsync(2, "C02", actor, "Register", Post, "/auth/register",
                Body(("displayName", actor.DisplayName)), CallKind.SignUp, ct: ct), 201, "C02");
            var json = Object(signUp, "C02");
            var sub = S(json, "sub");
            var key = S(json, "apiKey");
            if (string.IsNullOrWhiteSpace(sub) || string.IsNullOrWhiteSpace(key))
                throw new StepFailure("C02", 2, "The sign-up's answer holds no sub or no key.", "Register", 201);
            _withheld.Add(key);
            actor.Key = key;
            actor.Sub = sub;
            Record.Id(actor.Role + "Sub", sub);
        }

        foreach (var actor in Actors)
        {
            Expect(await SendAsync(2, "C02", actor, "UpdateProfile", Patch, "/profile",
                Body(("contactEmail", actor.ContactEmail), ("loginEmail", actor.LoginEmail)), CallKind.Write,
                readBack: c => ProfileSetAsync(actor, c), ct: ct), 200, "C02");
            var profile = Object(Expect(await SendAsync(2, "C02", actor, "GetProfile", Get, "/profile", ct: ct), 200, "C02"), "C02");
            Should(S(profile, "contactEmail") == actor.ContactEmail && S(profile, "loginEmail") == actor.LoginEmail,
                "C02", $"The {actor.Role}'s profile does not show the contact and login emails set.", "GetProfile", 200);
            Should(S(profile, "sub") == actor.Sub, "C02", $"The {actor.Role}'s profile names another sub.", "GetProfile", 200);
        }

        Record.Pass("C02");
    }

    /// <summary>Step 3: callback addresses, each proved with the code read at the receiver. C03.</summary>
    private async Task Step3Async(CancellationToken ct)
    {
        Begin(3, "callback addresses");
        foreach (var actor in Actors)
        {
            var address = _receiver.AddressOf(RunId, actor.Role);
            _withheld.Add(address);
            actor.Address = address;

            var added = Object(Expect(await SendAsync(3, "C03", actor, "AddCallbackAddress", Post, "/callbacks",
                Body(("url", address)), CallKind.Write, readBack: c => CallbackListedAsync(actor, address, null, 201, c), ct: ct), 201, "C03"), "C03");
            var id = G(added, "id") ?? throw new StepFailure("C03", 3, "The add's answer holds no ID.", "AddCallbackAddress", 201);
            actor.CallbackId = id;
            Record.Id(actor.Role + "Callback", id.ToString("D"));
            Should(S(added, "status") == "pending", "C03", $"The {actor.Role}'s new address is not pending.", "AddCallbackAddress", 201);

            Expect(await SendAsync(3, "C03", actor, "ChallengeCallbackAddress", Post, $"/callbacks/{id}/challenge", null, CallKind.Write,
                readBack: async c => await ChallengeOfAsync(actor, id, c) is null ? null : Synthetic(3, actor, "ChallengeCallbackAddress", 200, "{}"), ct: ct), 200, "C03");

            var deadline = _clock.UtcNow + _settings.ChallengeWait;
            ReceivedMessage? challenge;
            while ((challenge = await ChallengeOfAsync(actor, id, ct)) is null)
            {
                if (_clock.UtcNow >= deadline)
                    throw new StepFailure("C03", 3, $"No challenge reached the {actor.Role}'s address.", ReceiverClient.ReadRoute);
                await _clock.DelayAsync(_settings.ReceiverEvery, ct);
            }

            var challenges = MessageChecks.Distinct(_received[actor.Role]).Count(m => m.Kind == MessageChecks.ChallengeKind);
            Should(challenges == 1, "C03", $"The {actor.Role}'s address holds {challenges} challenge messages, not 1.");
            if (await _keys.CheckMessageAsync(challenge, ct) is { } bad)
                Should(false, "C03", $"The {actor.Role}'s challenge: {bad}.");
            var body = challenge.Json!.Value;
            Should(S(body, "recipient") == actor.Sub, "C03", $"The {actor.Role}'s challenge names another recipient.");
            Should(body.TryGetProperty("formatVersion", out var fv) && fv.ValueKind == JsonValueKind.Number && fv.GetInt32() == 1,
                "C03", $"The {actor.Role}'s challenge has no formatVersion 1.");
            var code = S(body, "code") ?? throw new StepFailure("C03", 3, $"The {actor.Role}'s challenge holds no code.");
            _withheld.Add(code);

            var proved = Object(Expect(await SendAsync(3, "C03", actor, "ProveCallbackAddress", Post, $"/callbacks/{id}/prove",
                Body(("code", code)), CallKind.Write, readBack: c => CallbackListedAsync(actor, address, "proved", 200, c), ct: ct), 200, "C03"), "C03");
            Should(S(proved, "status") == "proved", "C03", $"The {actor.Role}'s prove does not answer proved.", "ProveCallbackAddress", 200);

            var list = Expect(await SendAsync(3, "C03", actor, "ListCallbackAddresses", Get, "/callbacks", ct: ct), 200, "C03");
            var listed = Array(list, "C03").FirstOrDefault(e => G(e, "id") == id);
            Should(listed.ValueKind == JsonValueKind.Object && S(listed, "status") == "proved",
                "C03", $"The {actor.Role}'s list does not show the address proved.", "ListCallbackAddresses", 200);
        }

        Record.Pass("C03");
    }

    /// <summary>Step 4: the listing, each value in the form the engine keeps. C04.</summary>
    private async Task Step4Async(CancellationToken ct)
    {
        Begin(4, "the listing");
        var start = Whole(_clock.UtcNow);
        _listed = new ListingInput(
            Name: "TEST " + Word,
            Description: $"TEST exit run {RunId} item",
            Fact: "TEST stands on a table",
            PropertyName: "TEST material",
            PropertyType: "TEST text",
            PropertyValue: "TEST brass",
            Intent: "sell",
            Kind: "single",
            Category: "goods",
            State: "NY",
            City: "TEST Albany",
            Zip: "12207",
            Location: "TEST front room",
            Amount: 40m,
            Currency: "USD",
            Start: start,
            End: start.AddDays(7));
        var l = _listed;
        var body = new JsonObject
        {
            ["entities"] = new JsonArray(new JsonObject
            {
                ["name"] = l.Name,
                ["description"] = l.Description,
                ["properties"] = new JsonArray(new JsonObject { ["name"] = l.PropertyName, ["type"] = l.PropertyType, ["value"] = l.PropertyValue }),
                ["facts"] = new JsonArray(l.Fact),
            }),
            ["intent"] = l.Intent,
            ["values"] = new JsonArray(new JsonObject { ["amount"] = l.Amount, ["currency"] = l.Currency }),
            ["locations"] = new JsonArray(l.Location),
            ["timePeriods"] = new JsonArray(new JsonObject { ["start"] = TimeText(l.Start), ["end"] = TimeText(l.End) }),
            ["kind"] = l.Kind,
            ["category"] = l.Category,
            ["location"] = new JsonObject { ["state"] = l.State, ["city"] = l.City, ["zip"] = l.Zip },
        }.ToJsonString();

        // From here a listing may exist even if its answer never comes back (a cancel, a lost
        // answer): clean-up then looks it up by its name before anything else (step 17).
        _listingStarted = true;
        var created = Object(Expect(await SendAsync(4, "C04", _seller, "CreateArtifact", Post, "/artifacts", body, CallKind.Write,
            readBack: c => OwnListingAsync(c), ct: ct), 201, "C04"), "C04");
        _listing = G(created, "id") ?? throw new StepFailure("C04", 4, "The listing's answer holds no ID.", "CreateArtifact", 201);
        _seller.Known["listing"] = _listing.Value;
        Record.Id("listing", _listing.Value.ToString("D"));

        var read = Object(Expect(await SendAsync(4, "C04", _seller, "GetArtifact", Get, $"/artifacts/{_listing}", ct: ct), 200, "C04"), "C04");
        foreach (var problem in ListingDiffers(read, l, "Active"))
            Should(false, "C04", problem, "GetArtifact", 200);
        Record.Pass("C04");
    }

    /// <summary>Step 5: the strategy, the owner's alone. C05.</summary>
    private async Task Step5Async(CancellationToken ct)
    {
        Begin(5, "the strategy");
        var name = $"TEST exit run {RunId} strategy";
        var created = Object(Expect(await SendAsync(5, "C05", _seller, "CreateStrategy", Post, "/strategies",
            Body(("name", name), ("strategyBody", "TEST hold at 40")), CallKind.Write,
            readBack: async c =>
            {
                var list = await SendAsync(5, "C05", _seller, "ListStrategies", Get, "/strategies", ct: c);
                var found = list.Status == 200 ? Array(list, "C05").FirstOrDefault(e => S(e, "name") == name) : default;
                return found.ValueKind == JsonValueKind.Object ? Synthetic(5, _seller, "CreateStrategy", 201, found.GetRawText()) : null;
            }, ct: ct), 201, "C05"), "C05");
        _strategy = G(created, "id") ?? throw new StepFailure("C05", 5, "The strategy's answer holds no ID.", "CreateStrategy", 201);
        Record.Id("strategy", _strategy.Value.ToString("D"));
        var path = $"/strategies/{_strategy}";

        Expect(await SendAsync(5, "C05", _seller, "UpdateStrategy", Put, path,
            Body(("name", name), ("strategyBody", "TEST hold at 35")), CallKind.Write,
            readBack: async c =>
            {
                var again = await SendAsync(5, "C05", _seller, "GetStrategy", Get, path, ct: c);
                return again.Status == 200 && S(Object(again, "C05"), "strategyBody") == "TEST hold at 35"
                    ? Synthetic(5, _seller, "UpdateStrategy", 200, again.Body) : null;
            }, ct: ct), 200, "C05");
        var read = Object(Expect(await SendAsync(5, "C05", _seller, "GetStrategy", Get, path, ct: ct), 200, "C05"), "C05");
        Should(S(read, "strategyBody") == "TEST hold at 35" && S(read, "name") == name, "C05", "The strategy does not read back as edited.", "GetStrategy", 200);

        // Checker probes: another participant's read of the seller's strategy.
        foreach (var other in new[] { _buyer, _buyer2 })
            Should((await SendAsync(5, "C05", other, "GetStrategy", Get, path, ct: ct)).Status == 404, "C05", $"The {other.Role} does not get 404 on the seller's strategy.", "GetStrategy");

        Expect(await SendAsync(5, "C05", _seller, "DeleteStrategy", Delete, path, null, CallKind.Write,
            readBack: async c => (await SendAsync(5, "C05", _seller, "GetStrategy", Get, path, ct: c)).Status == 404
                ? Synthetic(5, _seller, "DeleteStrategy", 204, "") : null, ct: ct), 204, "C05");
        _strategyDeleted = true;
        Should((await SendAsync(5, "C05", _seller, "GetStrategy", Get, path, ct: ct)).Status == 404, "C05", "The seller does not get 404 on its deleted strategy.", "GetStrategy");
        Record.Pass("C05");
    }

    /// <summary>Step 6: each buyer finds the listing by its word alone. C06.</summary>
    private async Task Step6Async(CancellationToken ct)
    {
        Begin(6, "search");
        var seller = IdentityOf(_seller);
        foreach (var actor in new[] { _buyer, _buyer2 })
        {
            var deadline = _clock.UtcNow + _settings.SearchFor;
            List<JsonElement> results;
            var searches = new List<Answer>();
            while (true)
            {
                var answer = Expect(await SendAsync(6, "C06", actor, "SearchArtifacts", Get, "/search/artifacts?q=" + Uri.EscapeDataString(Word), ct: ct), 200, "C06");
                searches.Add(answer);
                results = Object(answer, "C06").TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                    ? r.EnumerateArray().ToList()
                    : throw new StepFailure("C06", 6, "The search answer holds no results array.", "SearchArtifacts", 200);
                if (SearchChecks.Named(results, Word).Count > 0)
                    break;

                if (searches.Count >= _settings.MostSearches || _clock.UtcNow >= deadline)
                {
                    throw new StepFailure("C06", 6,
                        $"The {actor.Role}'s search did not find the listing in {searches.Count} searches over {(int)_settings.SearchFor.TotalSeconds} s.", "SearchArtifacts", 200);
                }

                await _clock.DelayAsync(_settings.SearchEvery, ct);
            }

            var found = SearchChecks.TheRunsListing(results, Word, _listing!.Value, actor.Role);
            actor.Known["listing"] = found;
            foreach (var answer in searches)
            {
                var held = Leaks.Holds(answer.Body, [
                    ("the seller's sub", seller.Sub), ("the seller's display name", seller.DisplayName),
                    ("the seller's contact email", seller.ContactEmail), ("the seller's login email", seller.LoginEmail)]);
                Should(held.Count == 0, "C06", $"A search answer to the {actor.Role} holds {string.Join(", ", held)}.", "SearchArtifacts", 200);
            }
        }

        Record.Pass("C06");
    }

    /// <summary>Step 7: a close before a deal (N0), and the one-open-negotiation rule. C07.</summary>
    private async Task Step7Async(CancellationToken ct)
    {
        Begin(7, "a close before a deal");
        var start = Body(("artifactId", _buyer.Known["listing"]), ("callerIntent", "buy"));
        var started = Object(Expect(await DealAsync(7, "C07", _buyer, "CreateNegotiation", "/negotiations", start, ct), 201, "C07"), "C07");
        _n0 = G(started, "id") ?? throw new StepFailure("C07", 7, "The start's answer holds no ID.", "CreateNegotiation", 201);
        _buyer.Known["n0"] = _n0.Value;
        Record.Id("n0", _n0.Value.ToString("D"));
        Should(S(started, "status") == "Open" && B(started, "identitySealed") == true, "C07", "N0 does not start Open and sealed.", "CreateNegotiation", 201);
        Should(S(started, "partyAParticipantId") == _buyer.Sub && S(started, "partyBParticipantId") == _seller.Sub,
            "C07", "N0's parties are not the buyer (A) and the seller (B).", "CreateNegotiation", 201);

        var again = Object(Expect(await DealAsync(7, "C07", _buyer, "CreateNegotiation", "/negotiations", start, ct), 409, "C07"), "C07");
        Should(G(again, "negotiationId") == _n0, "C07", "The second start's 409 does not name N0.", "CreateNegotiation", 409);

        var placed = Object(Expect(await DealAsync(7, "C07", _buyer, "PlaceOffer", $"/negotiations/{_n0}/offers",
            Body(("amount", 30m), ("currency", "USD"), ("terms", "TEST terms C")), ct), 201, "C07"), "C07");
        _n0Offer = G(placed, "id") ?? throw new StepFailure("C07", 7, "The offer's answer holds no ID.", "PlaceOffer", 201);
        Record.Id("n0Offer", _n0Offer.Value.ToString("D"));

        var closed = Object(Expect(await DealAsync(7, "C07", _buyer, "CloseNegotiation", $"/negotiations/{_n0}/close", null, ct), 200, "C07"), "C07");
        Should(S(closed, "status") == "Closed", "C07", "The close does not answer Closed.", "CloseNegotiation", 200);
        var offer = Object(Expect(await SendAsync(7, "C07", _buyer, "GetOffer", Get, $"/offers/{_n0Offer}", ct: ct), 200, "C07"), "C07");
        Should(S(offer, "status") == "Cancelled", "C07", "N0's offer does not read Cancelled.", "GetOffer", 200);
        Record.Pass("C07");
    }

    /// <summary>Step 8: the second negotiation (N2); a decline. C08.</summary>
    private async Task Step8Async(CancellationToken ct)
    {
        Begin(8, "the second negotiation");
        var started = Object(Expect(await DealAsync(8, "C08", _buyer2, "CreateNegotiation", "/negotiations",
            Body(("artifactId", _buyer2.Known["listing"]), ("callerIntent", "buy")), ct), 201, "C08"), "C08");
        _n2 = G(started, "id") ?? throw new StepFailure("C08", 8, "N2's start holds no ID.", "CreateNegotiation", 201);
        _buyer2.Known["n2"] = _n2.Value;
        Record.Id("n2", _n2.Value.ToString("D"));

        var first = Object(Expect(await DealAsync(8, "C08", _buyer2, "PlaceOffer", $"/negotiations/{_n2}/offers",
            Body(("amount", 10m), ("currency", "USD"), ("terms", "TEST terms D")), ct), 201, "C08"), "C08");
        _p1 = G(first, "id") ?? throw new StepFailure("C08", 8, "The offer's answer holds no ID.", "PlaceOffer", 201);
        Record.Id("p1", _p1.Value.ToString("D"));

        // The seller finds the offer to decline in its own list.
        var open = Expect(await SendAsync(8, "C08", _seller, "ListOffers", Get, "/offers?status=Open&limit=100", ct: ct), 200, "C08");
        var toSeller = Items(open, "C08").Where(e => S(e, "toParticipantId") == _seller.Sub && D(e, "amount") == 10m).ToList();
        if (toSeller.Count != 1)
            throw new StepFailure("C08", 8, $"The seller's list shows {toSeller.Count} open offers of 10 USD to it, not 1.", "ListOffers", 200);
        var sellerP1 = G(toSeller[0], "id")!.Value;
        _seller.Known["p1"] = sellerP1;
        _seller.Known["n2"] = G(toSeller[0], "negotiationId")!.Value;
        Should(sellerP1 == _p1 && _seller.Known["n2"] == _n2, "C08", "The seller's list names another offer or negotiation.", "ListOffers", 200);

        var declined = Object(Expect(await DealAsync(8, "C08", _seller, "DeclineOffer", $"/offers/{sellerP1}/decline", null, ct), 200, "C08"), "C08");
        Should(S(declined, "status") == "Declined", "C08", "The decline does not answer Declined.", "DeclineOffer", 200);

        var second = Object(Expect(await DealAsync(8, "C08", _buyer2, "PlaceOffer", $"/negotiations/{_n2}/offers",
            Body(("amount", 12m), ("currency", "USD"), ("terms", "TEST terms E")), ct), 201, "C08"), "C08");
        _p2 = G(second, "id") ?? throw new StepFailure("C08", 8, "The offer's answer holds no ID.", "PlaceOffer", 201);
        Record.Id("p2", _p2.Value.ToString("D"));
        Should(S(second, "status") == "Open", "C08", "The second offer is not Open.", "PlaceOffer", 201);
        Record.Pass("C08");
    }

    /// <summary>Step 9: the main negotiation (N1): offer, the refusals, counter. C09, C10.</summary>
    private async Task Step9Async(CancellationToken ct)
    {
        Begin(9, "the main negotiation");
        var endsAt = Whole(_clock.UtcNow).AddDays(7);
        _n1StartJson = Body(("artifactId", _buyer.Known["listing"]), ("callerIntent", "buy"), ("endsAt", TimeText(endsAt)));
        _n1StartKey = NewKey(9);
        var started = Object(Expect(await SendAsync(9, "C09", _buyer, "CreateNegotiation", Post, "/negotiations", _n1StartJson,
            CallKind.DealAction, _n1StartKey, ct: ct), 201, "C09"), "C09");
        _n1 = G(started, "id") ?? throw new StepFailure("C09", 9, "N1's start holds no ID.", "CreateNegotiation", 201);
        _buyer.Known["n1"] = _n1.Value;
        Record.Id("n1", _n1.Value.ToString("D"));
        Should(S(started, "partyAParticipantId") == _buyer.Sub && S(started, "partyBParticipantId") == _seller.Sub
               && G(started, "artifactId") == _listing && S(started, "status") == "Open",
            "C09", "N1 does not hold the two parties and the one listing.", "CreateNegotiation", 201);
        Should(T(started, "endsAt") == endsAt, "C09", "N1's end time does not read back.", "CreateNegotiation", 201);

        // The seller finds N1 in its own list: the open negotiation on its listing that is not N2.
        var mine = Expect(await SendAsync(9, "C09", _seller, "ListNegotiations", Get, "/negotiations?status=Open&limit=100", ct: ct), 200, "C09");
        var n1s = Items(mine, "C09").Where(e => G(e, "artifactId") == _seller.Known["listing"] && G(e, "id") != _seller.Known["n2"]).ToList();
        if (n1s.Count != 1)
            throw new StepFailure("C09", 9, $"The seller's list shows {n1s.Count} other open negotiations on its listing, not 1.", "ListNegotiations", 200);
        var sellerN1 = G(n1s[0], "id")!.Value;
        _seller.Known["n1"] = sellerN1;
        Should(sellerN1 == _n1, "C09", "The seller's list names another negotiation.", "ListNegotiations", 200);
        Should(T(n1s[0], "endsAt") == endsAt, "C09", "N1's end time does not read back for the seller.", "ListNegotiations", 200);

        var o1 = Object(Expect(await DealAsync(9, "C09", _seller, "PlaceOffer", $"/negotiations/{sellerN1}/offers",
            Body(("amount", 40m), ("currency", "USD"), ("terms", "TEST terms A")), ct), 201, "C09"), "C09");
        _o1 = G(o1, "id") ?? throw new StepFailure("C09", 9, "O1's answer holds no ID.", "PlaceOffer", 201);
        Record.Id("o1", _o1.Value.ToString("D"));

        Expect(await DealAsync(9, "C09", _seller, "PlaceOffer", $"/negotiations/{sellerN1}/offers",
            Body(("amount", 41m), ("currency", "USD"), ("terms", "TEST terms F")), ct), 400, "C09");
        Expect(await DealAsync(9, "C09", _seller, "AcceptOffer", $"/offers/{_o1}/accept", null, ct), 404, "C09");

        // The buyer finds O1 in its own read of N1.
        var n1 = Object(Expect(await SendAsync(9, "C09", _buyer, "GetNegotiation", Get, $"/negotiations/{_n1}", ct: ct), 200, "C09"), "C09");
        var toBuyer = OffersOf(n1).Where(e => S(e, "status") == "Open" && S(e, "fromParticipantId") != _buyer.Sub).ToList();
        if (toBuyer.Count != 1)
            throw new StepFailure("C09", 9, $"The buyer's read of N1 shows {toBuyer.Count} open offers to it, not 1.", "GetNegotiation", 200);
        var buyerO1 = G(toBuyer[0], "id")!.Value;
        Should(buyerO1 == _o1, "C09", "The buyer's read of N1 names another offer.", "GetNegotiation", 200);

        // C10: terms holding an email address are refused, and nothing comes of it.
        Expect(await DealAsync(9, "C10", _buyer, "CounterOffer", $"/offers/{buyerO1}/counter",
            Body(("amount", 36m), ("currency", "USD"), ("terms", $"TEST terms G terms-{RunId}@example.com")), ct), 400, "C10");
        var after = Object(Expect(await SendAsync(9, "C10", _buyer, "GetNegotiation", Get, $"/negotiations/{_n1}", ct: ct), 200, "C10"), "C10");
        Should(OffersOf(after).Count() == 1, "C10", "An offer came of the refused counter.", "GetNegotiation", 200);

        var o2 = Object(Expect(await DealAsync(9, "C09", _buyer, "CounterOffer", $"/offers/{buyerO1}/counter",
            Body(("amount", 35m), ("currency", "USD"), ("terms", "TEST terms B")), ct), 201, "C09"), "C09");
        _o2 = G(o2, "id") ?? throw new StepFailure("C09", 9, "O2's answer holds no ID.", "CounterOffer", 201);
        _buyer.Known["o2"] = _o2.Value;
        Record.Id("o2", _o2.Value.ToString("D"));
        Should(S(o2, "status") == "Open", "C09", "O2 is not Open.", "CounterOffer", 201);
        var superseded = Object(Expect(await SendAsync(9, "C09", _buyer, "GetOffer", Get, $"/offers/{_o1}", ct: ct), 200, "C09"), "C09");
        Should(S(superseded, "status") == "Superseded", "C09", "O1 does not read Superseded.", "GetOffer", 200);
        Expect(await DealAsync(9, "C09", _buyer, "AcceptOffer", $"/offers/{_o2}/accept", null, ct), 404, "C09");
        Record.Pass("C09");
    }

    /// <summary>Step 10: identity before accept: fresh reads, a replayed answer, the connectors, the assistant. C11, C12, C13.</summary>
    private async Task Step10Async(CancellationToken ct)
    {
        Begin(10, "identity before accept");

        // The seller's IDs of the other side's negotiations and offers come from its own lists
        // (2.1): N0, N0's offer, O2 and P2 as the seller sees them, then compared with the IDs the
        // other participants' answers gave.
        var sellerNegotiations = Items(Expect(await SendAsync(10, "C11", _seller, "ListNegotiations", Get, "/negotiations?limit=100", ct: ct), 200, "C11"), "C11").ToList();
        var sellerOffers = Items(Expect(await SendAsync(10, "C11", _seller, "ListOffers", Get, "/offers?limit=100", ct: ct), 200, "C11"), "C11").ToList();
        Guid OneOf(IEnumerable<JsonElement> found, string what, string route)
        {
            var list = found.ToList();
            if (list.Count != 1)
                throw new StepFailure("C11", 10, $"The seller's list shows {list.Count} {what}, not 1.", route, 200);
            return G(list[0], "id") ?? throw new StepFailure("C11", 10, $"The seller's list names {what} without an ID.", route, 200);
        }

        var sellerN0 = OneOf(sellerNegotiations.Where(e => G(e, "artifactId") == _seller.Known["listing"]
            && G(e, "id") != _seller.Known["n1"] && G(e, "id") != _seller.Known["n2"]), "other negotiations on its listing", "ListNegotiations");
        var sellerN0Offer = OneOf(sellerOffers.Where(e => G(e, "negotiationId") == sellerN0), "offers in N0", "ListOffers");
        var sellerO2 = OneOf(sellerOffers.Where(e => G(e, "negotiationId") == _seller.Known["n1"]
            && S(e, "toParticipantId") == _seller.Sub && S(e, "status") == "Open"), "open offers to it in N1", "ListOffers");
        var sellerP2 = OneOf(sellerOffers.Where(e => G(e, "negotiationId") == _seller.Known["n2"] && S(e, "status") == "Open"), "open offers in N2", "ListOffers");
        _seller.Known["n0"] = sellerN0;
        _seller.Known["o2"] = sellerO2;
        Should(sellerN0 == _n0 && sellerN0Offer == _n0Offer && sellerO2 == _o2 && sellerP2 == _p2, "C11",
            "The seller's lists name other negotiations or offers than the other participants' answers.", "ListOffers", 200);

        var reads = new List<(Actor By, string Route, string Path)>
        {
            (_buyer, "GetNegotiation", $"/negotiations/{_n0}"),
            (_buyer, "GetNegotiation", $"/negotiations/{_n1}"),
            (_buyer, "GetOffer", $"/offers/{_n0Offer}"),
            (_buyer, "GetOffer", $"/offers/{_o1}"),
            (_buyer, "GetOffer", $"/offers/{_o2}"),
            (_buyer, "GetNegotiationHistory", $"/negotiations/{_n0}/history"),
            (_buyer, "GetNegotiationHistory", $"/negotiations/{_n1}/history"),
            (_seller, "GetNegotiation", $"/negotiations/{sellerN0}"),
            (_seller, "GetNegotiation", $"/negotiations/{_seller.Known["n1"]}"),
            (_seller, "GetNegotiation", $"/negotiations/{_seller.Known["n2"]}"),
            (_seller, "GetOffer", $"/offers/{sellerN0Offer}"),
            (_seller, "GetOffer", $"/offers/{_o1}"),
            (_seller, "GetOffer", $"/offers/{sellerO2}"),
            (_seller, "GetOffer", $"/offers/{_seller.Known["p1"]}"),
            (_seller, "GetOffer", $"/offers/{sellerP2}"),
            (_seller, "GetNegotiationHistory", $"/negotiations/{sellerN0}/history"),
            (_seller, "GetNegotiationHistory", $"/negotiations/{_seller.Known["n1"]}/history"),
            (_seller, "GetNegotiationHistory", $"/negotiations/{_seller.Known["n2"]}/history"),
            (_buyer2, "GetNegotiation", $"/negotiations/{_n2}"),
            (_buyer2, "GetOffer", $"/offers/{_p1}"),
            (_buyer2, "GetOffer", $"/offers/{_p2}"),
            (_buyer2, "GetNegotiationHistory", $"/negotiations/{_n2}/history"),
        };
        foreach (var actor in new[] { _buyer, _buyer2 })
        {
            reads.Add((actor, "ListNegotiations", "/negotiations?limit=100"));
            reads.Add((actor, "ListOffers", "/offers?limit=100"));
        }

        foreach (var (by, route, path) in reads)
            Expect(await SendAsync(10, "C11", by, route, Get, path, ct: ct), 200, "C11");

        // C12: the stored answer, replayed for the same key and body.
        var replay = Object(Expect(await SendAsync(10, "C12", _buyer, "CreateNegotiation", Post, "/negotiations", _n1StartJson,
            CallKind.DealAction, _n1StartKey, ct: ct), 201, "C12"), "C12");
        Should(G(replay, "id") == _n1 && B(replay, "identitySealed") == true && !Has(replay, "counterpartyContactEmail"),
            "C12", "The repeated start does not return N1's stored answer, still sealed.", "CreateNegotiation", 201);

        // C12: the three inbound connector routes, by both parties.
        foreach (var actor in new[] { _buyer, _seller })
        {
            var calls = new (string Route, string Path, string Body)[]
            {
                ("InitiateGrokConnector", "/connectors/grok/initiate", Body(("negotiationId", actor.Known["n1"]))),
                ("CallMuseConnector", "/connectors/muse/call", Body(("negotiationId", actor.Known["n1"]), ("operation", "get_status"))),
                ("CallMuseConnector", "/connectors/muse/call", Body(("negotiationId", actor.Known["n1"]), ("operation", "list_offers"))),
                ("InvokeDotPlugin", "/connectors/dot/plugin", Body(("negotiationId", actor.Known["n1"]), ("pluginAction", "view"))),
                ("InvokeDotPlugin", "/connectors/dot/plugin", Body(("negotiationId", actor.Known["n1"]), ("pluginAction", "interact"))),
            };
            foreach (var (route, path, body) in calls)
            {
                // These change nothing (task document 5.4): sent again after no answer, as reads are.
                var answer = Expect(await SendAsync(10, "C12", actor, route, Post, path, body, ct: ct), 200, "C12");
                var held = OthersIn(answer.Body, actor, subs: true);
                Should(held.Count == 0, "C12", $"A connector answer to the {actor.Role} holds {string.Join(", ", held)}.", route, 200);
            }
        }

        // C12: the assistant doorway, for each participant (T22-33; question 1 (c)). The run signs
        // up by open sign-up, so its keys are participant keys, and the doorway takes only an
        // assistant key: each call is 403 with the gate's text, and no answer holds an identity.
        foreach (var actor in Actors)
        {
            var answers = new List<Answer>
            {
                Expect(await SendAsync(10, "C12", actor, "GetAssistantCapabilities", Get, "/assistant/capabilities", ct: ct), 403, "C12"),
                Expect(await SendAsync(10, "C12", actor, "InvokeAssistant", Post, "/assistant/invoke",
                    Body(("input", "TEST hello")), CallKind.Write, ct: ct), 403, "C12"),
                Expect(await SendAsync(10, "C12", actor, "InvokeAssistant", Post, "/assistant/invoke",
                    Body(("toolName", "get_negotiation")), CallKind.Write, ct: ct), 403, "C12"),
            };

            foreach (var answer in answers)
            {
                var refusal = Object(answer, "C12");
                Should(S(refusal, "error") == OnlyAnAssistantKey, "C12",
                    $"The assistant doorway's refusal to the {actor.Role} is not \"{OnlyAnAssistantKey}\".", answer.Route, answer.Status);
                var held = Leaks.Holds(answer.Body, Actors.SelectMany(a => PersonalAndSub(IdentityOf(a))));
                Should(held.Count == 0, "C12", $"An assistant answer to the {actor.Role} holds {string.Join(", ", held)}.", answer.Route, answer.Status);
            }
        }

        // C11: the checker's probes of the listing.
        foreach (var other in new[] { _buyer, _buyer2 })
            Should((await SendAsync(10, "C11", other, "GetArtifact", Get, $"/artifacts/{_listing}", ct: ct)).Status == 404,
                "C11", $"The {other.Role} does not get 404 on the seller's listing.", "GetArtifact");

        // C11 over every answer each participant has received so far.
        foreach (var actor in Actors)
        {
            foreach (var problem in BeforeAcceptProblems(actor, actor.Answers))
                Should(false, "C11", problem.Reason, problem.Route, problem.Status);
        }

        Record.Pass("C11");
        Record.Pass("C12");

        // C13: every message expected so far, and nothing else.
        var ids = Ids();
        var expected = EventTable.Build(ids, all: false);
        await WaitForAsync(10, "C13", expected, ct);
        await CheckAddressesAsync(10, "C13", expected, ct);
        // C10: N1's messages before the accept are the table's (T63f: negotiation-started,
        // parameters-needed, offer-placed, offer-countered), none from the refused counter.
        foreach (var role in new[] { "seller", "buyer" })
        {
            var want = expected[role].Count(e => e.GroupId == _n1);
            var n1Messages = MessageChecks.Distinct(_received[role]).Count(m => Guid.TryParse(m.NegotiationId, out var n) && n == _n1);
            Should(n1Messages == want, "C10", $"The {role}'s address holds {n1Messages} messages of N1 before the accept, not {want}.");
        }

        Record.Pass("C10");
        Record.Pass("C13");
    }

    /// <summary>Step 11: the accept, and its repeat with the same request key. C14.</summary>
    private async Task Step11Async(CancellationToken ct)
    {
        Begin(11, "the accept");
        var open = Expect(await SendAsync(11, "C14", _seller, "ListOffers", Get, "/offers?status=Open&limit=100", ct: ct), 200, "C14");
        var mine = Items(open, "C14").Where(e => G(e, "negotiationId") == _seller.Known["n1"] && S(e, "toParticipantId") == _seller.Sub).ToList();
        if (mine.Count != 1)
            throw new StepFailure("C14", 11, $"The seller's list shows {mine.Count} open offers to it in N1, not 1.", "ListOffers", 200);
        var sellerO2 = G(mine[0], "id")!.Value;
        Should(sellerO2 == _o2, "C14", "The seller's list names another offer.", "ListOffers", 200);

        var key = NewKey(11);
        var first = Expect(await SendAsync(11, "C14", _seller, "AcceptOffer", Post, $"/offers/{sellerO2}/accept", null, CallKind.DealAction, key, ct: ct), 200, "C14");
        var accepted = Object(first, "C14");
        Should(S(accepted, "status") == "Accepted" && B(accepted, "identitySealed") == false, "C14", "The accept does not answer Accepted and unsealed.", "AcceptOffer", 200);
        Should(S(accepted, "counterpartyContactEmail") == _buyer.ContactEmail, "C14", "The accept does not show the buyer's contact email.", "AcceptOffer", 200);
        Should(S(accepted, "counterpartyDisplayName") == _buyer.DisplayName, "C14", "The accept does not show the buyer's display name.", "AcceptOffer", 200);

        var repeat = Expect(await SendAsync(11, "C14", _seller, "AcceptOffer", Post, $"/offers/{sellerO2}/accept", null, CallKind.DealAction, key, ct: ct), 200, "C14");
        Should(repeat.Json is { } r && JsonElement.DeepEquals(r, accepted), "C14", "The repeated accept does not answer the same JSON.", "AcceptOffer", 200);

        var history = Expect(await SendAsync(11, "C14", _seller, "GetNegotiationHistory", Get, $"/negotiations/{_seller.Known["n1"]}/history", ct: ct), 200, "C14");
        var acceptedEntries = Array(history, "C14").Count(e => S(e, "action") == "accepted");
        Should(acceptedEntries == 1, "C14", $"N1's history has {acceptedEntries} accepted entries, not 1.", "GetNegotiationHistory", 200);
    }

    /// <summary>Step 12: both read the other's contact; the second buyer reads nothing of the deal. C15, C16.</summary>
    private async Task Step12Async(CancellationToken ct)
    {
        Begin(12, "both read the other's contact");
        var logins = Actors.Select(a => ($"{a.Role}'s login email", a.LoginEmail)).ToList();
        foreach (var (actor, other) in new[] { (_buyer, _seller), (_seller, _buyer) })
        {
            foreach (var (route, path) in new[] { ("GetNegotiation", $"/negotiations/{actor.Known["n1"]}"), ("GetOffer", $"/offers/{actor.Known["o2"]}") })
            {
                var answer = Expect(await SendAsync(12, "C15", actor, route, Get, path, ct: ct), 200, "C15");
                Should(S(Object(answer, "C15"), "counterpartyContactEmail") == other.ContactEmail,
                    "C15", $"The {actor.Role}'s read does not show the {other.Role}'s contact email.", route, 200);
                Should(Leaks.Holds(answer.Body, logins).Count == 0, "C15", $"The {actor.Role}'s read shows a login email.", route, 200);
            }
        }

        var listing = Object(Expect(await SendAsync(12, "C15", _seller, "GetArtifact", Get, $"/artifacts/{_listing}", ct: ct), 200, "C15"), "C15");
        Should(S(listing, "status") == "Reserved", "C15", "The listing does not read Reserved.", "GetArtifact", 200);
        Record.Pass("C15");

        var paused = Expect(await SendAsync(12, "C16", _buyer2, "GetNegotiation", Get, $"/negotiations/{_n2}", ct: ct), 200, "C16");
        Should(S(Object(paused, "C16"), "status") == "Paused", "C16", "N2 does not read Paused.", "GetNegotiation", 200);
        var answers = new List<Answer>
        {
            paused,
            Expect(await SendAsync(12, "C16", _buyer2, "ListNegotiations", Get, "/negotiations?limit=100", ct: ct), 200, "C16"),
            Expect(await SendAsync(12, "C16", _buyer2, "ListOffers", Get, "/offers?limit=100", ct: ct), 200, "C16"),
        };
        foreach (var answer in answers)
        {
            var held = new List<string>();
            foreach (var other in new[] { _seller, _buyer })
                held.AddRange(Leaks.Holds(answer.Body, Leaks.PersonalOf(IdentityOf(other), RunId)));
            if (Leaks.Contains(answer.Body, _buyer.Sub!))
                held.Add("the buyer's sub");
            Should(held.Count == 0, "C16", $"An answer to the second buyer holds {string.Join(", ", held)}.", answer.Route, 200);
            foreach (var problem in SealProblems(answer))
                Should(false, "C16", problem, answer.Route, 200);
        }

        Record.Pass("C16");
    }

    /// <summary>Step 13: the signed deal at the seller's and the buyer's addresses. C17.</summary>
    private async Task Step13Async(CancellationToken ct)
    {
        Begin(13, "the signed deal");
        var deadline = _clock.UtcNow + _settings.MessageWait;
        while (true)
        {
            await ReadAllAsync(13, "C17", ct);
            if (new[] { "seller", "buyer" }.All(role => MessageChecks.Distinct(_received[role]).Any(m => m.Type == "deal")))
                break;
            if (_clock.UtcNow >= deadline)
                throw new StepFailure("C17", 13, "The deal did not reach both parties' addresses in time.", ReceiverClient.ReadRoute);
            await _clock.DelayAsync(_settings.ReceiverEvery, ct);
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var role in new[] { "seller", "buyer" })
        {
            var deals = MessageChecks.Distinct(_received[role]).Where(m => m.Type == "deal").ToList();
            Should(deals.Count == 1, "C17", $"The {role}'s address holds {deals.Count} deal messages, not 1.");
            var deal = deals[0];
            if (await _keys.CheckMessageAsync(deal, ct) is { } bad)
                Should(false, "C17", $"The {role}'s deal message: {bad}.");
            var text = deal.Member("deal");
            if (text is null)
            {
                Should(false, "C17", $"The {role}'s deal message holds no deal text.");
                continue;
            }

            texts[role] = text;
            if (await _keys.CheckDealAsync(text, deal.Member("dealSignature"), deal.Member("dealKeyId"), ct) is { } badDeal)
                Should(false, "C17", $"The {role}'s deal: {badDeal}.");
            foreach (var problem in DealChecks.Check(text, Ids(), _listed!, IdentityOf(_seller), IdentityOf(_buyer), Actors.Select(IdentityOf).ToList(), RunId))
                Should(false, "C17", $"The {role}'s deal: {problem}.");
            Record.Deal(deal.Member("dealKeyId") ?? "-", text);
        }

        Should(texts.Count == 2 && texts["seller"] == texts["buyer"], "C17", "The two parties did not receive the same deal text.");
        Should(!MessageChecks.Distinct(_received["buyer2"]).Any(m => m.Type == "deal"), "C17", "The second buyer's address received a deal.");
        Record.Pass("C17");
    }

    /// <summary>Step 14: complete; the paused negotiation closes; nothing more in N1. C18.</summary>
    private async Task Step14Async(CancellationToken ct)
    {
        Begin(14, "complete");
        var path = $"/artifacts/{_listing}";
        var completed = Object(Expect(await SendAsync(14, "C18", _seller, "CompleteArtifact", Post, path + "/complete", null, CallKind.Write,
            readBack: async c =>
            {
                var read = await SendAsync(14, "C18", _seller, "GetArtifact", Get, path, ct: c);
                return read.Status == 200 && S(Object(read, "C18"), "status") == "Completed" ? Synthetic(14, _seller, "CompleteArtifact", 200, read.Body) : null;
            }, ct: ct), 200, "C18"), "C18");
        _listingCompleted = S(completed, "status") == "Completed";
        Should(_listingCompleted, "C18", "The complete does not answer Completed.", "CompleteArtifact", 200);

        var n2 = Object(Expect(await SendAsync(14, "C18", _buyer2, "GetNegotiation", Get, $"/negotiations/{_n2}", ct: ct), 200, "C18"), "C18");
        Should(S(n2, "status") == "Closed", "C18", "N2 does not read Closed.", "GetNegotiation", 200);
        var p2 = OffersOf(n2).FirstOrDefault(e => G(e, "id") == _p2);
        if (p2.ValueKind != JsonValueKind.Object)
            p2 = Object(Expect(await SendAsync(14, "C18", _buyer2, "GetOffer", Get, $"/offers/{_p2}", ct: ct), 200, "C18"), "C18");
        Should(S(p2, "status") == "Cancelled", "C18", "N2's open offer does not read Cancelled.", "GetNegotiation", 200);

        var close = Object(Expect(await DealAsync(14, "C18", _seller, "CloseNegotiation", $"/negotiations/{_seller.Known["n1"]}/close", null, ct), 409, "C18"), "C18");
        Should(S(close, "error") == AgreedSentence, "C18", "The close of N1 does not answer the Agreed sentence.", "CloseNegotiation", 409);
        Expect(await DealAsync(14, "C18", _buyer, "PlaceOffer", $"/negotiations/{_n1}/offers",
            Body(("amount", 30m), ("currency", "USD"), ("terms", "TEST terms H")), ct), 409, "C18");
        Record.Pass("C18");
    }

    /// <summary>Step 15: every message, in order; the engine's version again. C19, C01.</summary>
    private async Task Step15Async(CancellationToken ct)
    {
        Begin(15, "every message");
        var expected = EventTable.Build(Ids(), all: true);
        await WaitForAsync(15, "C19", expected, ct);
        await CheckAddressesAsync(15, "C19", expected, ct);
        foreach (var role in new[] { "seller", "buyer" })
        {
            var deals = MessageChecks.Distinct(_received[role]).Count(m => m.Type == "deal");
            Should(deals == 1, "C14", $"The {role}'s address holds {deals} deal messages after the accept's repeat, not 1.");
        }

        Record.Pass("C14");
        Record.Pass("C19");

        var health = await SendAsync(15, "C01", null, "HealthReady", Get, "/health/ready", anonymous: true, ct: ct);
        var version = health.Json is { ValueKind: JsonValueKind.Object } h ? S(h, "version") : null;
        if (version is not null)
            Record.Version(version, after: true);
        if (LiveGuard.VersionRefusal(health.Status, version, _options.ExpectVersion) is { } refusal)
            Should(false, "C01", "After step 15: " + refusal, "HealthReady", health.Status);
        Record.Pass("C01");
    }

    /// <summary>Step 16: by absence: no payment, no chat. C20.</summary>
    private async Task Step16Async(CancellationToken ct)
    {
        Begin(16, "by absence");
        if (_seller.Key is null || _seller.Revoked)
        {
            Record.Fail("C20", 16, "The seller has no key to probe with.");
            return;
        }

        var n1 = _n1 ?? Guid.NewGuid();
        var o2 = _o2 ?? Guid.NewGuid();
        string[] paths = ["/payments", "/checkout", "/escrow", "/chat", "/messages", $"/negotiations/{n1}/payment", $"/negotiations/{n1}/messages", $"/offers/{o2}/pay"];
        foreach (var path in paths)
        {
            // These change nothing (task document 5.4): sent again after no answer, as reads are.
            var get = await SendAsync(16, "C20", _seller, "Probe", Get, path, ct: ct);
            Should(get.Status == 404, "C20", $"GET {Shape(path)} answers {get.Status}, not 404.", "Probe", get.Status);
            var post = await SendAsync(16, "C20", _seller, "Probe", Post, path, "{}", ct: ct);
            Should(post.Status == 404, "C20", $"POST {Shape(path)} answers {post.Status}, not 404.", "Probe", post.Status);
        }

        foreach (var answer in _engine.All)
        {
            if (answer.Json is { } json && Leaks.MembersNamedAbsent(json) is { Count: > 0 } names)
                Should(false, "C20", $"An answer of {answer.Route} has a member named {string.Join(", ", names.Distinct())}.", answer.Route, answer.Status);
        }

        Record.Pass("C20");
    }

    /// <summary>Step 17: clean-up, as far as the keys still work. C21.</summary>
    /// <remarks>
    /// Clean-up runs without the run's cancel, so a Ctrl+C never leaves a working key or a proved
    /// address behind; only the minute's wait before the last reads gives way to it. A second
    /// Ctrl+C ends the process at once (the README says so).
    /// </remarks>
    private async Task Step17Async()
    {
        Begin(17, "clean-up");
        var token = CancellationToken.None;

        async Task TryAsync(string what, Func<Task<int?>> action, int expected)
        {
            try
            {
                var status = await action();
                Record.Cleanup($"{what}: {(status is { } s ? s.ToString(CultureInfo.InvariantCulture) : "not sent")}");
                if (status is not null)
                    Should(status == expected, "C21", $"{what} answered {status}, not {expected}.");
            }
            catch (Exception ex) when (ex is StepFailure or HttpRequestException or OperationCanceledException or JsonException
                                           or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Record.Cleanup($"{what}: failed ({(ex is StepFailure f ? f.Reason : ex.GetType().Name)})");
                Should(false, "C21", $"{what} failed.");
            }
        }

        // A listing whose answer was lost (a Ctrl+C during step 4, say) may still have been made:
        // the seller looks for it by its name, so it is removed and its ID recorded all the same.
        if (_listingStarted && _listing is null && _seller.Key is not null)
        {
            await TryAsync("the listing's look-up by its name", async () =>
            {
                var found = await FindOwnListingAsync(17, "C21", token);
                if (found is { } listed && G(listed, "id") is { } id)
                {
                    _listing = id;
                    Record.Id("listing", id.ToString("D"));
                    Record.Cleanup("the listing: made though its answer was lost, found by its name");
                }
                else
                {
                    Record.Cleanup("the listing: none was made");
                }

                return 200;
            }, 200);
        }

        if (_listing is { } listing && !_listingCompleted && _seller.Key is not null)
        {
            await TryAsync("the listing's removal", async () =>
                (await SendAsync(17, "C21", _seller, "RemoveArtifact", Delete, $"/artifacts/{listing}", null, CallKind.Write,
                    readBack: async c => (await SendAsync(17, "C21", _seller, "GetArtifact", Get, $"/artifacts/{listing}", ct: c)) is { } r
                                          && (r.Status == 404 || (r.Status == 200 && S(Object(r, "C21"), "status") == "Removed"))
                        ? Synthetic(17, _seller, "RemoveArtifact", 204, "") : null, ct: token)).Status, 204);
        }

        if (_strategy is { } strategy && !_strategyDeleted && _seller.Key is not null)
        {
            await TryAsync("the strategy's removal", async () =>
                (await SendAsync(17, "C21", _seller, "DeleteStrategy", Delete, $"/strategies/{strategy}", null, CallKind.Write,
                    readBack: async c => (await SendAsync(17, "C21", _seller, "GetStrategy", Get, $"/strategies/{strategy}", ct: c)).Status == 404
                        ? Synthetic(17, _seller, "DeleteStrategy", 204, "") : null, ct: token)).Status, 204);
        }

        foreach (var actor in Actors.Where(a => a.Key is not null))
        {
            if (actor.CallbackId is { } callback)
            {
                await TryAsync($"the {actor.Role}'s address removal", async () =>
                    (await SendAsync(17, "C21", actor, "RemoveCallbackAddress", Delete, $"/callbacks/{callback}", null, CallKind.Write,
                        readBack: async c =>
                        {
                            var list = await SendAsync(17, "C21", actor, "ListCallbackAddresses", Get, "/callbacks", ct: c);
                            return list.Status == 200 && !Array(list, "C21").Any(e => G(e, "id") == callback) ? Synthetic(17, actor, "RemoveCallbackAddress", 204, "") : null;
                        }, ct: token)).Status, 204);
            }

            await TryAsync($"the {actor.Role}'s address list", async () =>
            {
                var list = await SendAsync(17, "C21", actor, "ListCallbackAddresses", Get, "/callbacks", ct: token);
                if (list.Status == 200)
                    Should(Array(list, "C21").Count() == 0, "C21", $"The {actor.Role}'s address list is not empty after the removal.");
                return list.Status;
            }, 200);
        }

        foreach (var actor in Actors.Where(a => a.Key is not null))
        {
            await TryAsync($"the {actor.Role}'s key revoke", async () =>
            {
                var status = (await SendAsync(17, "C21", actor, "Revoke", Post, "/auth/revoke", Body(("apiKey", actor.Key!)), CallKind.Write,
                    readBack: async c => (await SendAsync(17, "C21", actor, "GetProfile", Get, "/profile", ct: c)).Status == 401
                        ? Synthetic(17, actor, "Revoke", 204, "") : null, ct: token)).Status;
                actor.Revoked = status == 204;
                return status;
            }, 204);
        }

        var revoked = Actors.Where(a => a.Key is not null).ToList();
        if (revoked.Count > 0)
        {
            _output.Line($"Step 17: waiting {(int)_settings.RevokeWait.TotalSeconds} s before the last read with each key.");
            var waited = true;
            try
            {
                // The one part of clean-up a cancel cuts short: the keys are already revoked.
                await _clock.DelayAsync(_settings.RevokeWait, _cancel);
            }
            catch (OperationCanceledException)
            {
                waited = false;
                Record.Cleanup("the last read with each key: not sent, the run was stopped during the wait");
                Record.Fail("C21", 17, "The run was stopped before the last read with each key.");
            }

            if (waited)
            {
                foreach (var actor in revoked)
                    await TryAsync($"the {actor.Role}'s key, a minute after its revoke", async () => (await SendAsync(17, "C21", actor, "GetProfile", Get, "/profile", ct: token)).Status, 401);
            }
        }

        if (revoked.Count == 3)
            Record.Pass("C21");
        else
            Record.Fail("C21", 17, "Not every participant had a key to clean up with.");
    }

    // ---------------------------------------------------------------- C11, C13 and C19's parts

    private sealed record Problem(string Reason, string Route, int Status);

    /// <summary>C11: what is wrong in the answers one participant received before the accept.</summary>
    private IEnumerable<Problem> BeforeAcceptProblems(Actor actor, IEnumerable<Answer> answers)
    {
        var others = Actors.Where(a => a != actor).Select(IdentityOf).ToList();
        foreach (var answer in answers)
        {
            var held = new List<string>();
            foreach (var other in others)
            {
                held.AddRange(Leaks.Holds(answer.Body, Leaks.PersonalOf(other, RunId)));

                // The two buyers never see each other's sub; the other party only as an opaque sub in party and offer fields.
                var buyers = actor.Role != "seller" && other.Role != "seller";
                if (buyers && Leaks.Contains(answer.Body, other.Sub))
                    held.Add($"the {other.Role}'s sub");
                else if (answer.Json is { } json)
                    held.AddRange(Leaks.SubOutsidePartyFields(json, other.Sub).Select(p => $"the {other.Role}'s sub at {p}"));
                else if (Leaks.Contains(answer.Body, other.Sub))
                    held.Add($"the {other.Role}'s sub");
            }

            if (held.Count > 0)
                yield return new Problem($"An answer to the {actor.Role} holds {string.Join(", ", held.Distinct())}.", answer.Route, answer.Status);
            foreach (var problem in SealProblems(answer))
                yield return new Problem($"An answer to the {actor.Role}: {problem}", answer.Route, answer.Status);
        }
    }

    private static readonly HashSet<string> NegotiationAndOfferRoutes = new(StringComparer.Ordinal)
    {
        "CreateNegotiation", "GetNegotiation", "CloseNegotiation", "PlaceOffer", "GetOffer", "CounterOffer", "DeclineOffer",
    };

    /// <summary>Every negotiation and offer answer sealed, with no contact; the lists in their paged form.</summary>
    private static IEnumerable<string> SealProblems(Answer answer)
    {
        if (answer.Json is not { } json || answer.Status >= 300)
            yield break;
        if (answer.Route is "ListNegotiations" or "ListOffers")
        {
            if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array
                || !json.TryGetProperty("nextCursor", out _))
            {
                yield return "a list is not in its {items, nextCursor} form";
                yield break;
            }

            foreach (var item in items.EnumerateArray())
            {
                if (B(item, "identitySealed") != true)
                    yield return "a list item is not sealed";
            }
        }
        else if (NegotiationAndOfferRoutes.Contains(answer.Route) && json.ValueKind == JsonValueKind.Object && json.TryGetProperty("id", out _))
        {
            if (B(json, "identitySealed") != true)
                yield return "a negotiation or offer answer is not sealed";
        }

        foreach (var problem in Sealed(json))
            yield return problem;
    }

    private static IEnumerable<string> Sealed(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name is "counterpartyContactEmail" or "counterpartyDisplayName")
                        yield return $"it holds {property.Name}";
                    else if (property.Name == "identitySealed" && property.Value.ValueKind != JsonValueKind.True)
                        yield return "it holds identitySealed false";
                    foreach (var inner in Sealed(property.Value))
                        yield return inner;
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var inner in Sealed(item))
                        yield return inner;
                }

                break;
        }
    }

    /// <summary>The run's IDs as the checker holds them.</summary>
    private DealIds Ids()
        => new(_listing!.Value, _n0!.Value, _n0Offer!.Value, _n1!.Value, _o1!.Value, _o2!.Value, _n2!.Value, _p1!.Value, _p2!.Value);

    /// <summary>Reads every address until each holds its expected messages, or the wait ends.</summary>
    private async Task WaitForAsync(int step, string check, IReadOnlyDictionary<string, IReadOnlyList<Expected>> expected, CancellationToken ct)
    {
        var deadline = _clock.UtcNow + _settings.MessageWait;
        while (true)
        {
            await ReadAllAsync(step, check, ct);
            if (expected.All(e => MessageChecks.AllArrived(_received[e.Key], e.Value)))
                return;
            if (_clock.UtcNow >= deadline)
            {
                _output.Line($"Step {step}: the wait for messages ended before every expected message arrived.");
                return;
            }

            await _clock.DelayAsync(_settings.ReceiverEvery, ct);
        }
    }

    /// <summary>C13 / C19: each address against the table, every message's signature checked.</summary>
    private async Task CheckAddressesAsync(int step, string check, IReadOnlyDictionary<string, IReadOnlyList<Expected>> expected, CancellationToken ct)
    {
        var forbidden = new List<(string, string)>
        {
            ("the listing's search word", Word),
            ("an offer's terms", "TEST terms"),
        };
        Should(_strays == 0, check, $"The receiver holds {_strays} messages of this run at an address that is none of its participants'.");
        foreach (var actor in Actors)
        {
            var owner = IdentityOf(actor);
            var others = Actors.Where(a => a != actor).Select(IdentityOf).ToList();
            foreach (var problem in MessageChecks.Check(actor.Role, _received[actor.Role], expected[actor.Role], owner, others, RunId, forbidden))
                Should(false, check, problem);
            foreach (var message in MessageChecks.Distinct(_received[actor.Role]))
            {
                if (await _keys.CheckMessageAsync(message, ct) is { } bad)
                    Should(false, check, $"The {actor.Role}'s {message.Type ?? message.Kind}: {bad}.");
            }
        }
    }

    /// <summary>
    /// One read of the run's messages (every page, every address together), sorted by the address
    /// each came to. A message at an address that is none of the run's participants' is kept apart
    /// and fails C13 (<see cref="CheckAddressesAsync"/>).
    /// </summary>
    private async Task ReadAllAsync(int step, string check, CancellationToken ct)
    {
        var read = await _receiver.ReadAsync(step, check, RunId, null, withSecret: true, ct);
        if (read.Status != 200)
            throw new StepFailure(check, step, $"The receiver answered its read {read.Status}.", ReceiverClient.ReadRoute, read.Status);
        foreach (var actor in Actors)
            _received[actor.Role] = read.Of(actor.Role).ToList();
        _strays = MessageChecks.Strays(read.Messages, Actors.Select(a => a.Role));
        foreach (var m in read.Messages)
        {
            var id = m.Header(ReceivedMessage.MessageIdHeader) ?? m.Id ?? "-";
            Record.Message(new MessageLine(m.Address, id, m.Kind ?? "-", m.Member("eventId"), m.Type, m.By, m.NegotiationId, m.ListingId, m.ReceivedAt));
        }
    }

    private async Task<IReadOnlyList<ReceivedMessage>> ReadAddressAsync(int step, string check, string role, CancellationToken ct)
    {
        await ReadAllAsync(step, check, ct);
        return _received[role];
    }

    private async Task<ReceivedMessage?> ChallengeOfAsync(Actor actor, Guid callbackId, CancellationToken ct)
    {
        var messages = await ReadAddressAsync(_step, "C03", actor.Role, ct);
        return messages.LastOrDefault(m => m.Kind == MessageChecks.ChallengeKind && Guid.TryParse(m.Member("callbackId"), out var id) && id == callbackId);
    }

    // ---------------------------------------------------------------- read-backs (2.6)

    private async Task<Answer?> ProfileSetAsync(Actor actor, CancellationToken ct)
    {
        var profile = await SendAsync(_step, "C02", actor, "GetProfile", Get, "/profile", ct: ct);
        return profile.Status == 200 && S(Object(profile, "C02"), "contactEmail") == actor.ContactEmail && S(Object(profile, "C02"), "loginEmail") == actor.LoginEmail
            ? Synthetic(_step, actor, "UpdateProfile", 200, profile.Body)
            : null;
    }

    private async Task<Answer?> CallbackListedAsync(Actor actor, string address, string? status, int answerStatus, CancellationToken ct)
    {
        var list = await SendAsync(_step, "C03", actor, "ListCallbackAddresses", Get, "/callbacks", ct: ct);
        if (list.Status != 200)
            return null;
        var found = Array(list, "C03").FirstOrDefault(e => S(e, "url") == address && (status is null || S(e, "status") == status));
        return found.ValueKind == JsonValueKind.Object ? Synthetic(_step, actor, answerStatus == 201 ? "AddCallbackAddress" : "ProveCallbackAddress", answerStatus, found.GetRawText()) : null;
    }

    private async Task<Answer?> OwnListingAsync(CancellationToken ct)
        => await FindOwnListingAsync(4, "C04", ct) is { } found ? Synthetic(4, _seller, "CreateArtifact", 201, found.GetRawText()) : null;

    /// <summary>The seller's own listing named <c>TEST {word}</c>, read from its list of its own listings; null when there is none.</summary>
    private async Task<JsonElement?> FindOwnListingAsync(int step, string check, CancellationToken ct)
    {
        var list = await SendAsync(step, check, _seller, "ListOwnArtifacts", Get, "/artifacts", ct: ct);
        if (list.Status != 200)
            return null;
        var found = Array(list, check).FirstOrDefault(e => e.TryGetProperty("entities", out var es) && es.ValueKind == JsonValueKind.Array
                                                          && es.EnumerateArray().Any(x => S(x, "name") == "TEST " + Word));
        return found.ValueKind == JsonValueKind.Object ? found : null;
    }

    // ---------------------------------------------------------------- C04's comparison

    private static IEnumerable<string> ListingDiffers(JsonElement read, ListingInput l, string status)
    {
        if (S(read, "status") != status)
            yield return $"The listing reads {S(read, "status")}, not {status}.";
        if (S(read, "kind") != l.Kind)
            yield return "The listing's kind is not single.";
        if (S(read, "intent") != l.Intent)
            yield return "The listing's intent differs.";
        if (S(read, "category") != l.Category)
            yield return "The listing's category differs.";
        var location = read.TryGetProperty("location", out var loc) ? loc : default;
        if (location.ValueKind != JsonValueKind.Object || S(location, "state") != l.State || S(location, "city") != l.City || S(location, "zip") != l.Zip)
            yield return "The listing's location differs.";
        if (!StringsOf(read, "locations").SequenceEqual([l.Location]))
            yield return "The listing's free-text locations differ.";
        var entities = read.TryGetProperty("entities", out var es) && es.ValueKind == JsonValueKind.Array ? es.EnumerateArray().ToList() : [];
        if (entities.Count != 1)
        {
            yield return "The listing does not hold its one entity.";
        }
        else
        {
            var e = entities[0];
            if (S(e, "name") != l.Name || S(e, "description") != l.Description)
                yield return "The listing's entity differs.";
            if (!StringsOf(e, "facts").SequenceEqual([l.Fact]))
                yield return "The listing's fact differs.";
            var properties = e.TryGetProperty("properties", out var ps) && ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray().ToList() : [];
            if (properties.Count != 1 || S(properties[0], "name") != l.PropertyName || S(properties[0], "type") != l.PropertyType || S(properties[0], "value") != l.PropertyValue)
                yield return "The listing's property differs.";
        }

        var values = read.TryGetProperty("values", out var vs) && vs.ValueKind == JsonValueKind.Array ? vs.EnumerateArray().ToList() : [];
        if (values.Count != 1 || D(values[0], "amount") != l.Amount || S(values[0], "currency") != l.Currency)
            yield return "The listing's value differs.";
        var periods = read.TryGetProperty("timePeriods", out var tp) && tp.ValueKind == JsonValueKind.Array ? tp.EnumerateArray().ToList() : [];
        if (periods.Count != 1 || T(periods[0], "start") != l.Start || T(periods[0], "end") != l.End)
            yield return "The listing's time window differs.";
    }

    // ---------------------------------------------------------------- plumbing

    private void Begin(int step, string name)
    {
        _step = step;
        _output.Line($"Step {step}: {name}.");
    }

    private Task<Answer> SendAsync(
        int step,
        string check,
        Actor? by,
        string route,
        HttpMethod method,
        string path,
        string? json = null,
        CallKind kind = CallKind.Read,
        string? key = null,
        Func<CancellationToken, Task<Answer?>>? readBack = null,
        bool anonymous = false,
        CancellationToken ct = default)
        => _engine.SendAsync(new Call(step, check, by, route, method, path)
        {
            Json = json,
            Kind = kind,
            RequestKey = key,
            ReadBack = readBack,
            Anonymous = anonymous,
        }, ct);

    /// <summary>A deal action with a request key of its own (2.4).</summary>
    private Task<Answer> DealAsync(int step, string check, Actor by, string route, string path, string? json, CancellationToken ct)
        => SendAsync(step, check, by, route, Post, path, json, CallKind.DealAction, NewKey(step), ct: ct);

    /// <summary><c>t19-{run ID}-{step}-{n}</c>, <c>n</c> counting the step's keyed requests from 1.</summary>
    internal string NewKey(int step)
    {
        _keyCounts[step] = _keyCounts.GetValueOrDefault(step) + 1;
        return $"t19-{RunId}-{step}-{_keyCounts[step]}";
    }

    private static Answer Expect(Answer answer, int status, string check)
    {
        if (answer.Status != status)
            throw new StepFailure(check, answer.Step, $"{answer.Route} answered {answer.Status}, not {status}.", answer.Route, answer.Status);
        return answer;
    }

    private void Should(bool holds, string check, string reason, string? route = null, int? status = null)
    {
        if (holds)
            return;
        Record.Fail(check, _step, reason, route, status);
        _output.Line($"  {check} failed at step {_step}: {reason}");
    }

    private static Answer Synthetic(int step, Actor actor, string route, int status, string body)
        => new(step, actor.Role, route, status, body, new Dictionary<string, string>(), null, fromReadBack: true);

    private Identity IdentityOf(Actor actor)
        => new(actor.Role, actor.Sub ?? "(no sub)", actor.DisplayName, actor.ContactEmail, actor.LoginEmail, actor.Address ?? "(no address)");

    private IEnumerable<(string Label, string Value)> PersonalAndSub(Identity who)
        => Leaks.PersonalOf(who, RunId).Append(($"the {who.Role}'s sub", who.Sub));

    /// <summary>The other participants' personal data, and with <paramref name="subs"/> their subs, that a text holds.</summary>
    private List<string> OthersIn(string text, Actor me, bool subs)
        => Leaks.Holds(text, Actors.Where(a => a != me).SelectMany(a => subs ? PersonalAndSub(IdentityOf(a)) : Leaks.PersonalOf(IdentityOf(a), RunId)));

    private static string Shape(string path)
        => System.Text.RegularExpressions.Regex.Replace(path, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", "{id}");

    private static JsonElement Object(Answer answer, string check)
        => answer.Json is { ValueKind: JsonValueKind.Object } json
            ? json
            : throw new StepFailure(check, answer.Step, $"{answer.Route}'s answer is not a JSON object.", answer.Route, answer.Status);

    private static IEnumerable<JsonElement> Array(Answer answer, string check)
        => answer.Json is { ValueKind: JsonValueKind.Array } json
            ? json.EnumerateArray().ToList()
            : throw new StepFailure(check, answer.Step, $"{answer.Route}'s answer is not a JSON array.", answer.Route, answer.Status);

    private static IEnumerable<JsonElement> Items(Answer answer, string check)
        => Object(answer, check).TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().ToList()
            : throw new StepFailure(check, answer.Step, $"{answer.Route}'s answer is not in its {{items, nextCursor}} form.", answer.Route, answer.Status);

    private static IEnumerable<JsonElement> OffersOf(JsonElement negotiation)
        => negotiation.TryGetProperty("offers", out var offers) && offers.ValueKind == JsonValueKind.Array ? offers.EnumerateArray().ToList() : [];

    private static bool Has(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out _);

    internal static string? S(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static Guid? G(JsonElement e, string name) => Guid.TryParse(S(e, name), out var id) ? id : null;

    private static bool? B(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static decimal? D(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private static DateTimeOffset? T(JsonElement e, string name)
        => DateTimeOffset.TryParse(S(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static IEnumerable<string?> StringsOf(JsonElement e, string name)
        => e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToList() : [];

    /// <summary>A JSON object of the given members.</summary>
    internal static string Body(params (string Name, object Value)[] members)
    {
        var json = new JsonObject();
        foreach (var (name, value) in members)
        {
            json[name] = value switch
            {
                string s => JsonValue.Create(s),
                decimal d => JsonValue.Create(d),
                Guid g => JsonValue.Create(g.ToString("D")),
                bool b => JsonValue.Create(b),
                _ => throw new ArgumentException("Not a JSON value.", nameof(members)),
            };
        }

        return json.ToJsonString();
    }

    private static DateTimeOffset Whole(DateTimeOffset at)
        => new(at.UtcTicks - at.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    private static string TimeText(DateTimeOffset at)
        => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public void Dispose()
    {
        _engine.Dispose();
        _receiver.Dispose();
    }
}

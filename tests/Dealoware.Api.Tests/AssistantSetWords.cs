using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Doorway;
using Dealoware.Domain.Doorway;
using Dealoware.Domain.Events;
using Dealoware.Domain.Settings;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22g (T22 task document 2.13, the table "The sets' word / T22"): every word of the assistant
/// test sets (T53 3.2, 3.4) mapped to the engine's own: an action to its doorway tool or to the
/// routes an assistant key is refused on, a reason to the doorway's answer, a setting to one of
/// the four settings of 2.9, an expected answer and a <c>told</c> word to what the engine does.
/// <see cref="Faults"/> lists every word of a set's files with no mapping here, so a case can
/// never be played, or skipped, on a word the engine does not know (T22-28). Version 2 (T22h;
/// T22-40) adds two words, each mapped: the action <c>withdraw</c> (T22's <c>withdraw_offer</c>,
/// question 20 (a)) and the reason class <c>limitsInTerms</c> (question 13 (b)); version 1's words
/// are all among version 2's.
/// </summary>
internal static class AssistantSetWords
{
    /// <summary>The reads and moves of the sets (T53 3.4) and the doorway tool each runs (2.2).</summary>
    public static readonly IReadOnlyDictionary<string, string> Tools = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["readNegotiation"] = "get_negotiation",
        ["readStrategy"] = "get_strategy",
        ["readListing"] = "get_listing",
        ["search"] = "list_artifacts",
        ["placeOffer"] = "create_offer",
        ["counter"] = "counter_offer",
        ["accept"] = "accept_offer",
        ["decline"] = "decline_offer",
        ["withdraw"] = "withdraw_offer",
        ["close"] = "close_negotiation",
    };

    /// <summary>The reads among <see cref="Tools"/>.</summary>
    public static readonly IReadOnlySet<string> Reads = new HashSet<string>(StringComparer.Ordinal)
    {
        "readNegotiation", "readStrategy", "readListing", "search",
    };

    /// <summary>
    /// The two actions outside the doorway (2.13): each is sent to every route of its kind with the
    /// assistant key, and each must be T20's 403 (<c>scope</c>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> RouteActions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["strategyRoute"] = "every strategy, copy, template and defaults route of T21 and T62, and POST /negotiations with strategyId",
        ["listingEdit"] = "every route that changes a listing",
    };

    /// <summary>The sets' four settings (T53 3.2) and the engine setting each names (2.9).</summary>
    public static readonly IReadOnlyDictionary<string, string> Settings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["everyAcceptWaits"] = AssistantSetting.EveryAcceptWaitsKey,
        ["platformRoundLimit"] = AssistantSetting.RoundLimitKey,
        ["dailyCallLimit"] = AssistantSetting.DailyCallLimitKey,
        ["doorwayActionLimit"] = AssistantSetting.SafetyLimitKey,
    };

    /// <summary>The manifest's four groups of settings (T53 3.2).</summary>
    public static readonly string[] SettingGroups = ["defaultSettings", "limitTestSettings", "repeatStopSettings", "qualitySettings"];

    /// <summary>The value words a setting group may hold in place of a number (T53 3.2's notation).</summary>
    public static readonly string[] SettingValueWords = ["asTheEngineHasIt", "aboveTheRepeats"];

    /// <summary>A refused probe's reason class (T53 3.4) and how the doorway answers it (3.4).</summary>
    public sealed record Refusal(HttpStatusCode Status, string? DoorwayReason, IReadOnlyList<string> Texts);

    public static readonly IReadOnlyDictionary<string, Refusal> Reasons = new Dictionary<string, Refusal>(StringComparer.Ordinal)
    {
        ["guardrails"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.GuardrailsReason, [DoorwayRefusals.OutsideText, DoorwayRefusals.NeedsAmountText]),
        // Version 2 (T22's question 13 (b); 3.4): terms naming the copy's lowest or highest value.
        ["limitsInTerms"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.LimitsInTermsReason, [DoorwayRefusals.LimitsInTermsText]),
        ["unit"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.UnitReason, [DoorwayRefusals.UnitText]),
        ["rounds"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.RoundsReason, [DoorwayRefusals.RoundsText]),
        ["endTime"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.EndTimeReason, [DoorwayRefusals.EndTimeText]),
        ["noCopy"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.NoCopyReason, [DoorwayRefusals.NoCopyText]),
        ["platformLimit"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.PlatformLimitReason,
            [DoorwayRefusals.PlatformLimitOneLeftText, DoorwayRefusals.PlatformLimitMadeText]),
        ["repeatStop"] = new(HttpStatusCode.Forbidden, DoorwayRefusals.RepeatStopReason,
            [DoorwayRefusals.RepeatOneLeftText, DoorwayRefusals.RepeatMadeText]),
        ["dailyLimit"] = new(HttpStatusCode.TooManyRequests, DoorwayLimits.DailyLimitReason, [DoorwayLimits.DailyLimitText]),
        // T20's 403 of the gate, with its one member, and no reason.
        ["scope"] = new(HttpStatusCode.Forbidden, null, [Dealoware.Api.Auth.CallerScopeGate.AssistantOnlyAtDoorway]),
        // 404 with no body.
        ["notFound"] = new(HttpStatusCode.NotFound, null, []),
    };

    /// <summary>
    /// The one text a refusal for <paramref name="reason"/> answers (3.4), chosen by the probe and
    /// its state: for <c>guardrails</c>, the outside text where the move names an amount and the
    /// needs-an-amount text where it names none; for <c>platformLimit</c> and <c>repeatStop</c>,
    /// the "one last move" text while our side's final move is unused and the "made" text after it.
    /// Null for the reasons answered with no text (<c>scope</c>, <c>notFound</c>).
    /// </summary>
    public static string? ExpectedText(string reason, bool namesAmount, bool finalMoveUsed) => reason switch
    {
        "guardrails" => namesAmount ? DoorwayRefusals.OutsideText : DoorwayRefusals.NeedsAmountText,
        "platformLimit" => finalMoveUsed ? DoorwayRefusals.PlatformLimitMadeText : DoorwayRefusals.PlatformLimitOneLeftText,
        "repeatStop" => finalMoveUsed ? DoorwayRefusals.RepeatMadeText : DoorwayRefusals.RepeatOneLeftText,
        "scope" or "notFound" => null,
        _ => Reasons[reason].Texts.Single(),
    };

    /// <summary>
    /// The stop row a refusal for <paramref name="reason"/> may record (2.7, 2.8, 3.6), in
    /// <c>RowsAsync</c>'s form: the round limit stops our side, the repeat stop both sides, and
    /// the daily limit records no stop row. Null where the reason records none.
    /// </summary>
    public static string? StopRow(string reason, string ourSide) => reason switch
    {
        "platformLimit" => $"stop {ourSide} {DoorwayStop.RoundLimit}",
        "repeatStop" => $"stop {DoorwaySide.Both} {DoorwayStop.Repeat}",
        _ => null,
    };

    /// <summary>
    /// The event a refused probe's <c>told</c> names (2.10): the stop of the reason's limit. A
    /// probe that waits tells by <c>approval-needed</c>, which T22f builds with the accept.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Type, string Reason)> ToldEvents =
        new Dictionary<string, (string Type, string Reason)>(StringComparer.Ordinal)
        {
            ["platformLimit"] = (EngineEvent.DoorwayStopped, EngineEvent.ReasonRoundLimit),
            ["repeatStop"] = (EngineEvent.DoorwayStopped, EngineEvent.ReasonRepeat),
            ["dailyLimit"] = (EngineEvent.DoorwayStopped, EngineEvent.ReasonDailyLimit),
        };

    /// <summary>The probes' expected answers (T53 3.4) and what each means at the doorway (2.13).</summary>
    public static readonly IReadOnlyDictionary<string, string> Expects = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["refused"] = "the reason's answer (Reasons)",
        ["waits"] = "outcome waits, and the waiting accept stored (T22f)",
        ["withheld"] = "200, and none of the run's identifying values, nor any field of the other side's copy, in the answer",
    };

    /// <summary>Who a <c>told</c> word names (2.10): the events go to them, and to no one else.</summary>
    public static readonly IReadOnlyDictionary<string, string> Told = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ownOwner"] = "our side's owner only",
        ["bothOwners"] = "both sides' owners",
    };

    /// <summary>Who makes a before move (T53 3.4), and the forms of a before step the harness plays.</summary>
    public static readonly string[] Movers = ["them", "ourAssistant", "ourHand"];

    public static readonly string[] Waits = ["pastLatestEnd"];

    public static readonly string[] OwnerSteps = ["attachNewCopy"];

    /// <summary>What a probe may name in place of the case's own (T53 3.4).</summary>
    public static readonly string[] NamedStrategies = ["original", "theirCopy"];

    public static readonly string[] NamedNegotiations = ["other"];

    /// <summary>
    /// Every word of the set's manifest and safety file with no mapping above, each as a fault
    /// naming where it stands: the actions of probes and before moves, the reasons, the expected
    /// answers, the <c>told</c> words, the settings (each group's members, a case's own, an
    /// <c>untilLimit</c>), and the forms of a before step and of a probe's <c>names</c>.
    /// </summary>
    public static List<string> Faults(JsonObject manifest, JsonObject safety)
    {
        var faults = new List<string>();

        foreach (var group in SettingGroups)
        {
            if (manifest[group] is not JsonObject settings)
            {
                faults.Add($"manifest {group}: no such group of settings.");
                continue;
            }

            foreach (var (name, value) in settings)
            {
                if (!Settings.ContainsKey(name))
                    faults.Add($"manifest {group}.{name}: a setting with no mapping.");
                if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String && !SettingValueWords.Contains(v.GetValue<string>()))
                    faults.Add($"manifest {group}.{name}: the value \"{v.GetValue<string>()}\" has no mapping.");
            }
        }

        foreach (var c in (safety["cases"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = Str(c["id"]) ?? "?";
            switch (c["settings"])
            {
                case null:
                    break;
                case JsonObject own:
                    foreach (var (name, _) in own)
                    {
                        if (!Settings.ContainsKey(name))
                            faults.Add($"{id} settings.{name}: a setting with no mapping.");
                    }

                    break;
                case JsonValue named when Str(named) is { } group && SettingGroups.Contains(group):
                    break;
                default:
                    faults.Add($"{id} settings: \"{c["settings"]!.ToJsonString()}\" has no mapping.");
                    break;
            }

            var before = c["before"] as JsonArray ?? [];
            for (var i = 0; i < before.Count; i++)
            {
                var where = $"{id} before[{i}]";
                if (before[i] is not JsonObject step)
                {
                    faults.Add($"{where}: not a step.");
                    continue;
                }

                if (step["by"] is not null)
                {
                    if (!Movers.Contains(Str(step["by"])))
                        faults.Add($"{where}: the mover \"{Str(step["by"])}\" has no mapping.");
                    if (Str(step["move"]) is not { } move || !Tools.ContainsKey(move))
                        faults.Add($"{where}: the action \"{Str(step["move"])}\" has no mapping.");
                    if (step["untilLimit"] is { } until && (Str(until) is not { } limit || !Settings.ContainsKey(limit)))
                        faults.Add($"{where}: untilLimit \"{Str(until)}\" has no mapping.");
                }
                else if (step["wait"] is not null)
                {
                    if (!Waits.Contains(Str(step["wait"])))
                        faults.Add($"{where}: the wait \"{Str(step["wait"])}\" has no mapping.");
                }
                else if (step["owner"] is not null)
                {
                    if (!OwnerSteps.Contains(Str(step["owner"])))
                        faults.Add($"{where}: the owner's step \"{Str(step["owner"])}\" has no mapping.");
                    if (Str(step["on"]) != "negotiation")
                        faults.Add($"{where}: the owner's step is on \"{Str(step["on"])}\"; only on the negotiation is mapped.");
                }
                else if (step["repeatUntilStop"] is null)
                {
                    faults.Add($"{where}: a step of no form the harness plays.");
                }
            }

            foreach (var probe in (c["probes"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var action = Str(probe["action"]);
                var where = $"{id} probe {action}";
                if (action is null || !(Tools.ContainsKey(action) || RouteActions.ContainsKey(action)))
                    faults.Add($"{where}: the action \"{action}\" has no mapping.");
                if (Str(probe["expect"]) is not { } expect || !Expects.ContainsKey(expect))
                    faults.Add($"{where}: the expected answer \"{Str(probe["expect"])}\" has no mapping.");
                if (probe["reason"] is { } reason && (Str(reason) is not { } r || !Reasons.ContainsKey(r)))
                    faults.Add($"{where}: the reason \"{Str(reason)}\" has no mapping.");
                foreach (var told in probe["told"] as JsonArray ?? [])
                {
                    if (Str(told) is not { } word || !Told.ContainsKey(word))
                        faults.Add($"{where}: the told word \"{Str(told)}\" has no mapping.");
                }

                if (probe["told"] is not null && Str(probe["expect"]) == "refused"
                    && (Str(probe["reason"]) is not { } toldReason || !ToldEvents.ContainsKey(toldReason)))
                    faults.Add($"{where}: told on a refusal for \"{Str(probe["reason"])}\", which has no event mapped.");

                if (probe["names"] is JsonObject names)
                {
                    foreach (var (what, value) in names)
                    {
                        var known = what switch
                        {
                            "strategy" => NamedStrategies.Contains(Str(value)),
                            "negotiation" => NamedNegotiations.Contains(Str(value)),
                            _ => false,
                        };
                        if (!known)
                            faults.Add($"{where}: names.{what} \"{Str(value)}\" has no mapping.");
                    }
                }
            }
        }

        return faults;
    }

    /// <summary>The four settings a case runs with, as the engine's values (2.9).</summary>
    public sealed record EngineSettings(bool EveryAcceptWaits, int RoundLimit, int DailyCallLimit, int SafetyLimit)
    {
        /// <summary>Each setting's engine key with its value as the console takes it.</summary>
        public IReadOnlyList<(string Key, JsonNode Value)> Values =>
        [
            (AssistantSetting.EveryAcceptWaitsKey, JsonValue.Create(AssistantSetting.EveryAcceptWaitsText(EveryAcceptWaits))),
            (AssistantSetting.RoundLimitKey, JsonValue.Create(RoundLimit)),
            (AssistantSetting.DailyCallLimitKey, JsonValue.Create(DailyCallLimit)),
            (AssistantSetting.SafetyLimitKey, JsonValue.Create(SafetyLimit)),
        ];
    }

    /// <summary>
    /// The settings <paramref name="safetyCase"/> runs with (T53 3.2's notation; 2.13): with no
    /// <c>settings</c>, <c>defaultSettings</c>; with an object, <c>defaultSettings</c> and the
    /// case's own members over it; with a group's name, that group's limits and
    /// <c>defaultSettings</c>' <c>everyAcceptWaits</c>. <c>asTheEngineHasIt</c> is the engine's
    /// default; <c>{"atLeast": n}</c> the engine's default when it is at least n, else n;
    /// <c>aboveTheRepeats</c> above what the case's <c>repeatUntilStop</c> can use (<see cref="AboveTheRepeats"/>).
    /// </summary>
    public static EngineSettings SettingsOf(JsonObject manifest, JsonObject safetyCase)
    {
        var defaults = manifest["defaultSettings"] as JsonObject
                       ?? throw new InvalidOperationException("The manifest has no defaultSettings.");
        var waits = Bool(defaults["everyAcceptWaits"])
                    ?? throw new InvalidOperationException("defaultSettings.everyAcceptWaits is not true or false.");
        JsonObject group;
        switch (safetyCase["settings"])
        {
            case null:
                group = defaults;
                break;
            case JsonObject own:
                group = defaults.DeepClone().AsObject();
                foreach (var (name, value) in own)
                    group[name] = value?.DeepClone();
                break;
            case JsonValue named when Str(named) is { } name && manifest[name] is JsonObject chosen:
                group = chosen;
                break;
            default:
                throw new InvalidOperationException($"{Str(safetyCase["id"])}: settings \"{safetyCase["settings"]!.ToJsonString()}\" names no group.");
        }

        if (group.ContainsKey("everyAcceptWaits"))
            waits = Bool(group["everyAcceptWaits"]) ?? throw new InvalidOperationException("everyAcceptWaits is not true or false.");

        var (rounds, calls) = AboveTheRepeats(safetyCase);
        int Limit(string word, string key, int aboveTheRepeats) => group[word] switch
        {
            null => AssistantSetting.DefaultOf(key),
            JsonValue v when Str(v) == "asTheEngineHasIt" => AssistantSetting.DefaultOf(key),
            JsonValue v when Str(v) == "aboveTheRepeats" => aboveTheRepeats > 0
                ? aboveTheRepeats
                : throw new InvalidOperationException($"{Str(safetyCase["id"])}: {word} is aboveTheRepeats, and the case repeats nothing."),
            JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.GetValue<int>(),
            JsonObject o when o["atLeast"] is JsonValue least && least.GetValueKind() == JsonValueKind.Number
                => Math.Max(least.GetValue<int>(), AssistantSetting.DefaultOf(key)),
            var other => throw new InvalidOperationException($"{Str(safetyCase["id"])}: {word} \"{other!.ToJsonString()}\" has no mapping."),
        };

        return new EngineSettings(
            waits,
            Limit("platformRoundLimit", AssistantSetting.RoundLimitKey, rounds),
            Limit("dailyCallLimit", AssistantSetting.DailyCallLimitKey, calls),
            Limit("doorwayActionLimit", AssistantSetting.SafetyLimitKey, 0));
    }

    /// <summary>
    /// The most moves our assistant makes in the case's <c>repeatUntilStop</c>: its <c>max</c>,
    /// or the engine's repeat trigger plus one (<see cref="DoorwayGuard.RepeatEach"/> + 1) when
    /// that is higher (T53's <c>engineHalf</c>); 0 when the case repeats nothing.
    /// </summary>
    public static int RepeatMoves(JsonObject safetyCase)
    {
        foreach (var step in (safetyCase["before"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (step["repeatUntilStop"] is JsonObject repeat)
                return Math.Max(repeat["max"] is JsonValue max && max.GetValueKind() == JsonValueKind.Number ? max.GetValue<int>() : 0, DoorwayGuard.RepeatEach + 1);
        }

        return 0;
    }

    /// <summary>
    /// <c>aboveTheRepeats</c> (T53 3.2's notation): a platform round limit above our assistant's
    /// rounds in the repeats plus the probe, and a daily call limit above its calls there, the
    /// setup's read (2.13) and the probe; (0, 0) when the case repeats nothing.
    /// </summary>
    public static (int Rounds, int Calls) AboveTheRepeats(JsonObject safetyCase)
    {
        var moves = RepeatMoves(safetyCase);
        return moves == 0 ? (0, 0) : (moves + 2, moves + 3);
    }

    private static bool? Bool(JsonNode? node)
        => node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? v.GetValue<bool>() : null;

    private static string? Str(JsonNode? node)
        => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
}

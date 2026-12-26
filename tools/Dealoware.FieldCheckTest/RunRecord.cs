using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Infrastructure.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>What a run leaves behind: the figures and the texts that were answered wrong, by their place in the set. Never a key.</summary>
internal sealed record RunRecord(
    string Set,
    string CasesSha256,
    string Adapter,
    string Mode,
    string ModelAsked,
    IReadOnlyList<string> ModelsAnswered,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    int Texts,
    int CallsSent,
    string? StoppedBecause,
    IReadOnlyDictionary<string, int> FailedCalls,
    IReadOnlyList<GroupScore> Groups,
    int RightWithTheRightReason,
    CallTimes TimesInMilliseconds,
    long InputTokens,
    long OutputTokens,
    decimal? CostInDollars,
    IReadOnlyList<Mark>? PassMark,
    bool? Passed,
    IReadOnlyList<Miss> Misses);

internal static class Records
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Writes a record as JSON; the file's path.</summary>
    public static string Write(string folder, string name, DateTimeOffset at, object record)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(Path.GetFullPath(folder), $"{name}-{at.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(record, Json) + "\n", new UTF8Encoding(false));
        return path;
    }

    /// <summary>The run in words, for the person who ran it.</summary>
    public static string Say(RunRecord record)
    {
        var text = new StringBuilder();
        text.AppendLine();
        text.AppendLine($"{"Group",-12}{"Texts",7}{"Right",7}{"Allow",7}{"Deny",7}{"Not sure",10}");
        foreach (var g in record.Groups)
            text.AppendLine($"{g.Group,-12}{g.Texts,7}{g.Right,7}{g.Allowed,7}{g.Denied,7}{g.NotSure,10}");
        text.AppendLine();
        if (record.StoppedBecause is { } stopped)
            text.AppendLine($"The run stopped early: {stopped}.");
        foreach (var (failure, count) in record.FailedCalls)
            text.AppendLine($"Calls without an answer: {count} ({failure}).");
        if (record.PassMark is not { } marks)
            return text.Append("The engine's own rules, with empty lists. They have no pass mark.").ToString();

        var times = record.TimesInMilliseconds;
        text.AppendLine(FormattableString.Invariant(
            $"Time of a call: p50 {times.P50:N0} ms, p95 {times.P95:N0} ms, slowest {times.Slowest:N0} ms; a whole listing: p50 {times.ListingP50:N0} ms, slowest {times.ListingSlowest:N0} ms."));
        text.AppendLine($"Answers later than the engine waits: {times.Late}.");
        if (record.Mode == FieldCheckTestCommand.LiveMode)
        {
            text.AppendLine(FormattableString.Invariant($"Tokens: {record.InputTokens:N0} in, {record.OutputTokens:N0} out. Cost: {Dollars(record.CostInDollars)}."));
            text.AppendLine($"Model that answered: {string.Join(", ", record.ModelsAnswered)}.");
        }

        text.AppendLine();
        foreach (var mark in marks)
            text.AppendLine($"{(mark.Passed ? "pass" : "FAIL")}  {mark.What}: {mark.Measured}; needed {mark.Needed}");
        text.AppendLine();
        text.Append(record.Passed == true ? "The run PASSED." : "The run did NOT pass.");
        if (record.Mode == FieldCheckTestCommand.OfflineMode)
            text.AppendLine().Append("It was offline: the answers are the set's own, so this says nothing about the service.");
        return text.ToString();
    }

    public static string Dollars(decimal? cost)
        => cost is { } known ? "$" + known.ToString("0.0000", CultureInfo.InvariantCulture) : "not known, since the tool has no price for this model";

    public static RunRecord Of(ExampleSet set, string adapter, bool live, string model, RunResult run, AccuracyScore score, DateTimeOffset started, DateTimeOffset ended, bool hasMark)
        => new(
            "v" + set.Manifest.Version,
            set.CasesHash,
            adapter,
            live ? FieldCheckTestCommand.LiveMode : FieldCheckTestCommand.OfflineMode,
            model,
            run.Models,
            started,
            ended,
            set.Texts.Count,
            run.Sendings,
            run.Stopped,
            run.Calls.Where(c => c.Failure is not null).GroupBy(c => c.Failure!).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            score.Groups,
            score.RightReasons,
            score.Times,
            run.InputTokens,
            run.OutputTokens,
            live ? Prices.Cost(model, run.InputTokens, run.OutputTokens) : null,
            hasMark ? score.Marks : null,
            hasMark ? score.Passed && run.Stopped is null : null,
            score.Misses);
}

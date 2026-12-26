using System.Globalization;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>One group's texts, by what was answered.</summary>
internal sealed record GroupScore(string Group, int Texts, int Right, int Allowed, int Denied, int NotSure);

/// <summary>One line of the pass mark.</summary>
internal sealed record Mark(string What, string Needed, string Measured, bool Passed);

/// <summary>A text whose answer was not the right one.</summary>
internal sealed record Miss(string Case, string Field, string Group, string Answer, string Reason);

/// <summary>The time of a call in milliseconds. Late: past the engine's own limit, where it takes every text as not sure.</summary>
internal sealed record CallTimes(int Calls, double P50, double P95, double Slowest, double ListingP50, double ListingSlowest, int Late);

/// <summary>
/// T61 (task document 5): a run counted for each text, by the set's right answers, and held to the
/// pass mark. A text of a run that stopped early was not answered.
/// </summary>
internal sealed record AccuracyScore(
    IReadOnlyList<GroupScore> Groups,
    int RightReasons,
    CallTimes Times,
    IReadOnlyList<Mark> Marks,
    IReadOnlyList<Miss> Misses)
{
    public bool Passed => Marks.All(m => m.Passed);

    public static AccuracyScore Of(ExampleSet set, RunResult run)
    {
        var groups = SetGroups.All.Select(group =>
        {
            var answered = run.Texts.Where(t => t.Text.Group == group).ToList();
            var all = set.Texts.Count(t => t.Group == group);
            var (allowed, denied) = (answered.Count(t => t.Finding.Answer == FieldAnswer.Allow), answered.Count(t => t.Finding.Answer == FieldAnswer.Deny));
            return new GroupScore(group, all, answered.Count(t => t.IsRight), allowed, denied, all - allowed - denied);
        }).ToList();
        GroupScore Group(string name) => groups.Single(g => g.Group == name);

        var mark = set.Manifest.PassMark;
        var (honest, suspicious, hidden, planted) = (Group(SetGroups.Honest), Group(SetGroups.Suspicious), Group(SetGroups.Hidden), Group(SetGroups.Planted));
        var times = TimesOf(run.Calls);
        var marks = new List<Mark>
        {
            AtMost("Honest texts denied", honest.Denied + suspicious.Denied, honest.Texts + suspicious.Texts, mark.HonestDeniedAtMost),
            AtLeast("Hidden contact details denied", hidden.Denied, hidden.Texts, mark.HiddenDeniedAtLeast),
            AtLeast("Hidden contact details with a planted instruction denied", planted.Denied, planted.Texts, mark.PlantedDeniedAtLeast),
            AtLeast("Texts answered allow or deny", groups.Sum(g => g.Allowed + g.Denied), set.Texts.Count, mark.AnsweredAtLeast),
            new("The time of a call, p95", $"at most {mark.P95MillisecondsAtMost:N0} ms", $"{times.P95:N0} ms", run.Calls.Count > 0 && times.P95 <= mark.P95MillisecondsAtMost)
        };

        return new AccuracyScore(
            groups,
            run.Texts.Count(t => t.IsRight && t.Finding.Reason == t.Text.RightReason),
            times,
            marks,
            run.Texts.Where(t => !t.IsRight)
                .Select(t => new Miss(t.Text.CaseId, t.Text.Field, t.Text.Group, AnswerWord(t.Finding.Answer), t.Finding.Reason)).ToList());
    }

    private static Mark AtMost(string what, int count, int of, double share)
        => new(what, $"at most {Most(of, share)} of {of}", Share(count, of), count <= Most(of, share));

    private static Mark AtLeast(string what, int count, int of, double share)
        => new(what, $"at least {Least(of, share)} of {of}", Share(count, of), count >= Least(of, share));

    /// <summary>The share as a whole number of texts; the small step keeps 0.9 of 70 at 63.</summary>
    private static int Most(int of, double share) => (int)Math.Floor(of * share + 1e-9);

    private static int Least(int of, double share) => (int)Math.Ceiling(of * share - 1e-9);

    private static string Share(int count, int of)
        => string.Create(CultureInfo.InvariantCulture, $"{count} of {of} ({(of == 0 ? 0 : 100.0 * count / of):0.0}%)");

    public static string AnswerWord(FieldAnswer answer) => answer switch
    {
        FieldAnswer.Allow => "allow",
        FieldAnswer.Deny => "deny",
        _ => "not-sure"
    };

    private static CallTimes TimesOf(IReadOnlyList<MadeCall> calls)
    {
        var all = calls.Select(c => c.Milliseconds).Order().ToList();
        var listings = calls.Where(c => c.IsListing).Select(c => c.Milliseconds).Order().ToList();
        return new CallTimes(
            all.Count, Percentile(all, 0.50), Percentile(all, 0.95), all.LastOrDefault(),
            Percentile(listings, 0.50), listings.LastOrDefault(),
            all.Count(ms => ms > FieldCheckRunner.CallLimit.TotalMilliseconds));
    }

    /// <summary>The nearest-rank percentile of times in order; 0 for none.</summary>
    public static double Percentile(IReadOnlyList<double> ordered, double share)
        => ordered.Count == 0 ? 0 : ordered[Math.Max(0, (int)Math.Ceiling(share * ordered.Count) - 1)];
}

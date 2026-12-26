using Dealoware.Domain.FieldChecks;

namespace Dealoware.Application.FieldChecks;

/// <summary>
/// T61 (task document 2.4): an outside adapter, which asks another company's service about texts.
/// One is registered only when its key was given to the copy; the runner answers "not sure" for a
/// step whose adapter is not registered or is turned off. The runner asks each one at most once in
/// a write, with all the texts that wait for it.
/// </summary>
public interface IOutsideFieldCheck
{
    /// <summary><see cref="FieldCheckAdapters.Jev"/> or <see cref="FieldCheckAdapters.Model"/>.</summary>
    string Name { get; }

    /// <summary>
    /// One finding for each text of the call, in the call's order. The adapter keeps its own limits
    /// (time, failures, the caps) and answers "not sure" for them; the runner takes an exception and
    /// a wrong number of findings as an error of the adapter.
    /// </summary>
    Task<OutsideFieldAnswer> AskAsync(OutsideFieldCall call, CancellationToken cancellationToken);
}

/// <summary>One text of a call: its position among the write's texts, its kind and the text. Nothing else of it is sent.</summary>
public sealed record OutsideFieldText(int Position, string Kind, string Text);

/// <summary>
/// T61 (task document 2.4): what one call to an outside adapter is made of. Only
/// <paramref name="Texts"/> and the question are sent; <paramref name="ParticipantId"/> and
/// <paramref name="DailyCalls"/> are for the counters.
/// </summary>
/// <param name="Texts">The texts, at most <see cref="FieldCheckRunner.MaxCallTexts"/> (<see cref="FieldCheckRunner.MaxModelCallTexts"/> for the AI model) and <see cref="FieldCheckRunner.MaxCallCharacters"/> characters together.</param>
/// <param name="AskAboutContactDetails">False with the listing contact check off: only whether the text fits its field is asked.</param>
/// <param name="ParticipantId">Whose write it is, for that participant's share of the daily cap and for the pause, which one participant alone does not cause; null for the operator's.</param>
/// <param name="DailyCalls">The daily cap in force.</param>
/// <param name="TimeLimit">The time the whole call may take, the counters included; none left means no call.</param>
public sealed record OutsideFieldCall(
    IReadOnlyList<OutsideFieldText> Texts,
    bool AskAboutContactDetails,
    string? ParticipantId,
    int DailyCalls,
    TimeSpan TimeLimit);

/// <summary>What an outside adapter answers: a finding for each text, in the call's order, and at most one word it proposes.</summary>
public sealed record OutsideFieldAnswer(IReadOnlyList<FieldFinding> Findings, ProposedWord? Proposal = null);

/// <summary>
/// T61 (task document 2.7): a word an adapter proposes for a list, as it wrote it, from the text at
/// this position. The runner decides whether it is kept.
/// </summary>
public sealed record ProposedWord(int Position, string List, string Word);

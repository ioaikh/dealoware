using Dealoware.Domain.FieldChecks;

namespace Dealoware.Application.FieldChecks;

/// <summary>
/// T61 (task document 2.4, 2.5): one write's texts to check. <see cref="ParticipantId"/> is for the
/// counters of the outside adapters only and is never sent.
/// </summary>
public sealed record FieldCheckRequest(IReadOnlyList<CheckedText> Texts)
{
    /// <summary>The participant whose write it is; null for the operator's.</summary>
    public string? ParticipantId { get; init; }

    /// <summary>
    /// Asked at most once, just before a first outside call: whether the write would be refused
    /// anyway (the listing limit; the start limit, or a listing that takes no start of the caller). True: no call is made, and
    /// the result may be <see cref="FieldCheckResult.NotAsked"/>.
    /// </summary>
    public Func<CancellationToken, Task<bool>>? RefusedAnyway { get; init; }
}

/// <summary>One text refused: its field as the validator names it, the reason code and the sentence to show.</summary>
public sealed record FieldRefusal(string Field, string Reason, string Message);

/// <summary>The first text that no step was sure of and whose end rule is hold: its kind and the last reason code.</summary>
public sealed record FieldDoubt(string Kind, string Reason);

/// <summary>
/// T61 (task document 2.7): a word for the operator's queue: the kind of the text it stands in, the
/// list it is proposed for, the word, and the adapter that proposed it.
/// </summary>
public sealed record FieldTermSuggestion(string Kind, string List, string Word, string Adapter);

/// <summary>
/// T61 (task document 2.4): what the check says of one write, the worst answer of its texts:
/// refused, then on hold, then allowed.
/// </summary>
public sealed record FieldCheckResult(IReadOnlyList<FieldRefusal> Refusals, FieldDoubt? Doubt)
{
    /// <summary>
    /// Whether a text is left not sure, and its end rule would not allow it, because no outside
    /// service was asked of a write that would be refused anyway (<see cref="FieldCheckRequest.RefusedAnyway"/>).
    /// The caller gives that refusal, which is the built one and not the end rule's. When the write
    /// would no longer be refused by then, the caller stores nothing and says that it changed meanwhile.
    /// </summary>
    public bool NotAsked { get; init; }

    /// <summary>The words the AI model proposed for the operator's queue (2.7), which the caller keeps once the write is over.</summary>
    public IReadOnlyList<FieldTermSuggestion> Suggestions { get; init; } = [];

    public static readonly FieldCheckResult Allowed = new([], null);

    public bool IsRefused => Refusals.Count > 0;

    /// <summary>The refusals' sentences, in the order of the write's fields.</summary>
    public string[] Messages => Refusals.Select(r => r.Message).ToArray();
}

/// <summary>T61 (task document 3.2): the sentences of a refused text. Always the engine's own words, never a model's.</summary>
public static class FieldCheckCopy
{
    /// <summary>The most refused fields one answer names.</summary>
    public const int MaxRefusals = 10;

    public static string PlainContactDetails(string field)
        => $"{field} cannot contain contact details (an email address, a link or a phone number).";

    public static string HiddenContactDetails(string field)
        => $"{field} cannot contain contact details in any form (an email address, a link or a phone number).";

    public static string RefusedWord(string field, string word) => $"{field} cannot contain \"{word}\".";

    public static string NotAccepted(string field) => $"{field} was not accepted. Write it another way.";

    internal static string For(string field, FieldFinding finding) => finding switch
    {
        { Reason: FieldCheckReasons.RefusedWord, Word: { } word } => RefusedWord(field, word),
        { Answer: FieldAnswer.Deny, Reason: FieldCheckReasons.ContactDetails } => HiddenContactDetails(field),
        _ => NotAccepted(field)
    };
}

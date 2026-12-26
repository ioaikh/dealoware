namespace Dealoware.Domain.FieldChecks;

/// <summary>T61 (task document 2.4): what a step says of one text.</summary>
public enum FieldAnswer
{
    NotSure = 0,
    Allow = 1,
    Deny = 2
}

/// <summary>
/// T61 (task document 2.4): why a step answered so: always one of these codes, never a sentence of
/// a model. <c>ListingHolds.Reason</c> stores the code of a hold, for the operator.
/// </summary>
public static class FieldCheckReasons
{
    public const int MaxLength = 40;

    /// <summary>Allow: the whole text is an accepted entry, or a word of the intents table.</summary>
    public const string AcceptedWord = "accepted-word";

    /// <summary>Allow: an outside adapter found nothing wrong.</summary>
    public const string Fits = "fits";

    /// <summary>Allow or deny: the step always answers so.</summary>
    public const string Always = "always";

    /// <summary>Deny: a refused entry stands in the text.</summary>
    public const string RefusedWord = "refused-word";

    /// <summary>
    /// Deny: an outside adapter found a hidden contact detail. Not sure: the contact rules found a
    /// plain one with their switch off, so the text was never sent.
    /// </summary>
    public const string ContactDetails = "contact-details";

    /// <summary>Deny: not the kind of text the field is for.</summary>
    public const string WrongKind = "wrong-kind";

    /// <summary>Not sure: the text is on no list.</summary>
    public const string NotListed = "not-listed";

    public const string LowConfidence = "low-confidence";
    public const string Timeout = "timeout";
    public const string Error = "error";

    /// <summary>Not sure: the text did not fit in the one call.</summary>
    public const string OverLimit = "over-limit";

    /// <summary>Not sure: past the daily cap, or past one participant's share of it.</summary>
    public const string Capped = "capped";

    /// <summary>Not sure: the outside adapter has no key or is turned off.</summary>
    public const string Locked = "locked";

    /// <summary>Not sure: no call was made, as the write would be refused anyway.</summary>
    public const string NotAsked = "not-asked";

    public static readonly IReadOnlyList<string> All =
    [
        AcceptedWord, Fits, Always, RefusedWord, ContactDetails, WrongKind, NotListed, LowConfidence,
        Timeout, Error, OverLimit, Capped, Locked, NotAsked
    ];
}

/// <summary>
/// T61 (task document 2.4): one step's answer about one text, with its reason code and, for a
/// refused word, the entry that stands in the text.
/// </summary>
public readonly record struct FieldFinding(FieldAnswer Answer, string Reason, string? Word = null)
{
    public static FieldFinding NotSure(string reason) => new(FieldAnswer.NotSure, reason);
    public static FieldFinding Allow(string reason) => new(FieldAnswer.Allow, reason);
    public static FieldFinding Deny(string reason, string? word = null) => new(FieldAnswer.Deny, reason, word);
}

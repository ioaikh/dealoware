namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8, A6, task document 2.4, 3.1): one entry of the term lists, kept by the operator: a word
/// or a phrase, in its matching form (<see cref="FieldTextMatcher.MatchingForm"/>), for one kind of
/// field or for every kind. A term stands once for a kind, on one list. An entry is never changed;
/// deleting it is for good, and the audit row stays.
/// </summary>
public sealed class FieldCheckTerm
{
    public const string TableName = "FieldCheckTerms";

    /// <summary>The unique index on the kind and the term.</summary>
    public const string TermIndexName = "IX_FieldCheckTerms_Kind_Term";

    public const int MaxTermLength = 100;

    /// <summary>The most entries the lists hold together.</summary>
    public const int MaxEntries = 1_000;

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="FieldKinds.All"/>, or <see cref="FieldKinds.Every"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary><see cref="FieldTermLists.Accept"/> or <see cref="FieldTermLists.Refuse"/>.</summary>
    public string List { get; private set; } = string.Empty;

    public string Term { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    private FieldCheckTerm() { }

    /// <summary>
    /// A new entry. The text is put in its matching form, which must have 1 to 100 characters
    /// (<see cref="IsTerm"/>); the caller checks it first.
    /// </summary>
    public static FieldCheckTerm Create(string kind, string list, string text, DateTimeOffset now)
    {
        if (!FieldKinds.IsKindOrEvery(kind))
            throw new ArgumentException("Not a kind of field.", nameof(kind));
        if (!FieldTermLists.IsList(list))
            throw new ArgumentException("Not a term list.", nameof(list));
        if (!IsTerm(text))
            throw new ArgumentException("A term has 1 to 100 letters, digits and single spaces.", nameof(text));

        return new FieldCheckTerm
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            List = list,
            Term = FieldTextMatcher.MatchingForm(text),
            CreatedAt = now.ToUniversalTime()
        };
    }

    /// <summary>Whether a text can be an entry: its matching form has 1 to 100 characters.</summary>
    public static bool IsTerm(string? text)
        => text is not null && FieldTextMatcher.MatchingForm(text).Length is >= 1 and <= MaxTermLength;
}

using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.FieldChecks;

/// <summary>
/// T61 (E1.8, decision 88): contact details first, then the term list.
/// An outside adapter that is switched on but has no working call counts as not sure.
/// The starting setup has no term list and no outside adapter, so ordinary text is allowed.
/// </summary>
public static class FieldCheck
{
    public const string Allow = "allow";
    public const string Deny = "deny";
    public const string Hold = "hold";
    public const string Refuse = "refuse";

    public const string Subject = "subject";
    public const string Description = "description";
    public const string Intent = "intent";
    public const string Location = "location";
    public const string Property = "property";
    public const string Terms = "terms";
    public const string Knowledge = "knowledge";

    public static readonly string[] Kinds = [Subject, Description, Intent, Location, Property, Terms, Knowledge];

    public readonly record struct Result(string Outcome, string? Reason)
    {
        public bool IsAllowed => Outcome == Allow;
        public static Result Allowed() => new(Allow, null);
        public static Result Denied(string reason) => new(Deny, reason);
        public static Result Held(string reason) => new(Hold, reason);
    }

    public static Result Judge(
        string? text,
        IReadOnlyList<FieldTerm> terms,
        string? unsureOutcome,
        bool jevEnabled,
        bool llmEnabled)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Result.Allowed();
        if (OfferTerms.HasContactDetails(text))
            return Result.Denied("This field cannot contain contact details.");

        if (terms.Any(term => term.Verdict == Deny && ContainsWord(text, term.Word)))
            return Result.Denied("A term on the list refuses this field.");

        var allowWords = terms.Where(term => term.Verdict == Allow).ToList();
        if (allowWords.Any(term => ContainsWord(text, term.Word)))
            return Result.Allowed();

        if (allowWords.Count == 0 && !jevEnabled && !llmEnabled)
            return Result.Allowed();

        return (unsureOutcome ?? Allow) switch
        {
            Hold => Result.Held("This field needs a review."),
            Refuse => Result.Denied("This field is not on the accepted list."),
            _ => Result.Allowed()
        };
    }

    public static bool KnownKind(string? kind) => kind is not null && Kinds.Contains(kind);

    public static bool KnownVerdict(string? verdict) => verdict is Allow or Deny;

    public static bool KnownUnsure(string? outcome) => outcome is Allow or Hold or Refuse;

    private static bool ContainsWord(string text, string word)
        => !string.IsNullOrWhiteSpace(word)
           && Regex.IsMatch(
               text,
               $@"(?<![A-Za-z0-9]){Regex.Escape(word.Trim())}(?![A-Za-z0-9])",
               RegexOptions.IgnoreCase);
}

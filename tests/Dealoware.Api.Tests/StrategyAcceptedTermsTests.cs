using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T21-07 (task document 2.2, 3.3, question 5): the accepted terms. Normalising (trim, every run
/// of white space made one space, case ignored); <see cref="AcceptedTerms.Lists"/> for T22; and
/// the validator's refusals: a duplicate after normalising, an entry an offer could not carry
/// (over 2,000 characters), an empty entry, more than 20 entries. T23-80: one with contact details is
/// taken as any other.
/// </summary>
public class StrategyAcceptedTermsTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    private static readonly AcceptedTerms Listed = new(["Pick-up only", "Cash on collection, no returns"]);

    [Theory]
    [InlineData("  Pick-up   only ", "Pick-up only")]
    [InlineData("Pick-up\r\n\tonly", "Pick-up only")]
    [InlineData("\u00A0Pick-up\u2003only\u00A0", "Pick-up only")]
    [InlineData("one", "one")]
    public void T21_07_Normalise_TrimsAndMakesEveryRunOfWhiteSpaceOneSpace(string text, string expected)
        => Assert.Equal(expected, AcceptedTerms.Normalise(text));

    [Theory]
    [InlineData("Pick-up only")]
    [InlineData("PICK-UP ONLY")]
    [InlineData("  pick-up    Only  ")]
    [InlineData("pick-up\nonly")]
    [InlineData("Cash on collection,   NO returns")]
    public void T21_07_Lists_TermsThatDifferOnlyInCaseAndSpacing(string terms)
        => Assert.True(Listed.Lists(terms));

    [Theory]
    [InlineData("Pick-up onlx")]
    [InlineData("Pick-up only please")]
    [InlineData("Pickup only")]
    [InlineData("Cash on collection no returns")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void T21_07_DoesNotList_NearMisses_OrEmptyTerms(string? terms)
        => Assert.False(Listed.Lists(terms));

    [Fact]
    public void T21_07_NoListedTerms_ListsNothing()
    {
        Assert.False(AcceptedTerms.None.Lists("Pick-up only"));
        Assert.False(AcceptedTerms.None.Lists(""));
    }

    [Fact]
    public void T21_07_ADuplicateAfterNormalising_IsRefused()
    {
        var (guardrails, errors) = Validate("Pick-up only", "Cash", "  PICK-UP\tonly ");

        Assert.Null(guardrails);
        Assert.Equal([StrategyRules.TermRepeated(2, 0)], errors);
    }

    [Theory]
    [InlineData("Write to me at buyer@example.com")]
    [InlineData("Terms at https://example.org/terms")]
    [InlineData("See www.example.net")]
    [InlineData("Phone +1 (555) 123-4567")]
    public void T23_80_AnEntryWithContactDetails_IsTaken_AsWritten(string entry)
    {
        var (guardrails, errors) = Validate("Fine", entry);
        Assert.Empty(errors);
        Assert.Equal(["Fine", entry], guardrails!.AcceptedTerms.Entries);
    }

    [Fact]
    public void T21_07_AnEntryOf2001Characters_IsRefused_2000Pass()
    {
        Assert.Equal([StrategyRules.TermRefused(0, OfferTerms.TooLong)], Validate(new string('t', 2001)).Errors);
        // Counted after trimming, as an offer's terms are.
        Assert.Empty(Validate("  " + new string('t', 2000) + "  ").Errors);
    }

    [Fact]
    public void T21_07_AnEmptyEntry_IsRefused()
    {
        Assert.Equal([StrategyRules.TermEmpty(0), StrategyRules.TermEmpty(2)], Validate("", "Fine", " \n ").Errors);
        Assert.Equal([StrategyRules.TermEmpty(0)], Validate((string?)null).Errors);
    }

    [Fact]
    public void T21_07_TwentyOneEntries_AreRefused_TwentyPass()
    {
        string[] Terms(int n) => Enumerable.Range(1, n).Select(i => $"Term number {i}").ToArray();

        Assert.Equal([StrategyRules.TooManyAcceptedTerms], Validate(Terms(21)).Errors);
        var (twenty, errors) = Validate(Terms(20));
        Assert.Empty(errors);
        Assert.Equal(Terms(20), twenty!.AcceptedTerms.Entries);
    }

    // Over the cap no entry is checked: a long list of faulty entries (empty, repeated,
    // over 2,000 characters) gets the one count fault, no per-entry message.
    // The 2,000-character bound is on the trimmed text, and the trimmed text is what is stored:
    // a term padded with a great many spaces is stored without them.
    [Fact]
    public void T21_07_ATermPaddedWithSpaces_IsStoredTrimmed_WithinTheBound()
    {
        var term = new string('x', OfferTerms.MaxLength);
        var padded = new string(' ', 100_000) + term + new string('\t', 100_000);

        var (guardrails, errors) = Validate(padded);

        Assert.Empty(errors);
        Assert.Equal([term], guardrails!.AcceptedTerms.Entries);
        Assert.True(guardrails.AcceptedTerms.ToStored()!.Length <= OfferTerms.MaxLength + 4);
    }

    [Fact]
    public void T21_07_ManyEntries_GetTheOneCountFault_NoEntryIsChecked()
    {
        var faulty = new[] { "", "Call me at buyer@example.com", new string('x', 2001), "Same", "same", null };
        var many = Enumerable.Range(0, 10_000).Select(i => faulty[i % faulty.Length]).ToArray();

        var (guardrails, errors) = Validate(many);

        Assert.Null(guardrails);
        Assert.Equal([StrategyRules.TooManyAcceptedTerms], errors);
    }

    [Fact]
    public void T21_07_TheEntriesAreKeptAsSentTrimmed_AndStoredAsAJsonArray_NullWhenNone()
    {
        var (guardrails, _) = Validate("  Pick-up   only ", "Cash \"exact\"");

        Assert.Equal(["Pick-up   only", "Cash \"exact\""], guardrails!.AcceptedTerms.Entries);
        var stored = guardrails.AcceptedTerms.ToStored();
        Assert.Equal("""["Pick-up   only","Cash \u0022exact\u0022"]""", stored);
        Assert.Equal(guardrails.AcceptedTerms, AcceptedTerms.FromStored(stored));
        Assert.Null(AcceptedTerms.None.ToStored());
        Assert.Same(AcceptedTerms.None, AcceptedTerms.FromStored(null));
        Assert.Same(AcceptedTerms.None, AcceptedTerms.FromStored("[]"));
    }

    private static (StrategyGuardrails? Guardrails, IReadOnlyList<string> Errors) Validate(params string?[] terms)
        => StrategyRules.Validate(new StrategyGuardrailsInput(AcceptedTerms: terms), Now, stored: null);
}

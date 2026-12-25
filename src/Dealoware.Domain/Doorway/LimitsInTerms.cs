using System.Globalization;
using System.Text;

namespace Dealoware.Domain.Doorway;

/// <summary>
/// T22e1 (question 13 (b); task document 2.4, rule 5, "The limits check of rule 5, exactly"):
/// whether a place or counter's terms name the copy's lowest or highest price as a number.
/// <list type="bullet">
/// <item>A <b>number token</b> is a run of digits, <c>.</c> and <c>,</c> that starts and ends with a
/// digit and holds no two separators side by side. A digit is any decimal digit, read by its value:
/// the terms are read as Unicode scalars (<see cref="Rune"/>), and every scalar of category Nd
/// (<see cref="Rune.IsDigit(Rune)"/>) is a digit, one outside the Basic Multilingual Plane, written
/// as a surrogate pair, too (the mathematical bold <c>𝟕𝟎</c>, T22 close); a lone surrogate is no
/// digit. The full-width
/// <c>７０</c> and the Arabic-Indic <c>٧٠</c> are the token <c>70</c>; whatever stands around it (a currency sign or
/// code, a minus sign, letters) is ignored, so <c>$70</c>, <c>USD70</c> and <c>70usd</c> each hold
/// the token <c>70</c>.</item>
/// <item>A token with no separator is read as it stands.</item>
/// <item>A token with separators is read only in the ways valid for it: <b>reading 1</b>, every
/// separator a thousands separator, valid when the first group has 1 to 3 digits and every later
/// group exactly 3; <b>reading 2</b>, the last separator the decimal point and any others
/// thousands separators, valid when there is no other separator, or when the first group has 1 to 3
/// digits and every group between the first and the last separator exactly 3.</item>
/// <item>The terms name a bound when a valid reading equals it as an exact decimal
/// (<c>70</c>, <c>70.0</c> and <c>70.00</c> are equal).</item>
/// </list>
/// It does not catch a number in words, digits split by spaces or letters, arithmetic, a bound in
/// another currency or a percentage (5.5, item 26); and it can refuse a token that means something
/// else but equals a bound in a valid reading.
/// </summary>
public static class LimitsInTerms
{
    /// <summary>True when <paramref name="terms"/> name <paramref name="lowest"/> or <paramref name="highest"/> as a number.</summary>
    public static bool Names(string? terms, decimal? lowest, decimal? highest)
    {
        if (string.IsNullOrEmpty(terms) || (lowest is null && highest is null))
            return false;

        foreach (var token in Tokens(terms))
        {
            foreach (var reading in Readings(token))
            {
                if (reading == lowest || reading == highest)
                    return true;
            }
        }

        return false;
    }

    /// <summary>The number tokens of <paramref name="text"/>, in order.</summary>
    public static IEnumerable<string> Tokens(string text)
    {
        // Read scalar by scalar: a surrogate pair is one scalar, and a lone surrogate is read as
        // U+FFFD, which is no digit and no separator, so it ends a run.
        var run = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (AsAscii(rune) is { } ascii)
            {
                run.Append(ascii);
                continue;
            }

            foreach (var token in TokensOfRun(run))
                yield return token;
            run.Clear();
        }

        foreach (var token in TokensOfRun(run))
            yield return token;
    }

    /// <summary>
    /// A run of digits and separators, each digit by its value in ASCII: split where two separators
    /// stand side by side, and trim the separators at each end of each piece.
    /// </summary>
    private static IEnumerable<string> TokensOfRun(StringBuilder run)
    {
        if (run.Length == 0)
            yield break;

        foreach (var piece in SplitAtDoubleSeparators(run.ToString()))
        {
            var trimmed = piece.Trim('.', ',');
            if (trimmed.Length > 0)
                yield return trimmed;
        }
    }

    /// <summary>The valid readings of one token (1 to 2 values).</summary>
    public static IReadOnlyList<decimal> Readings(string token)
    {
        var groups = new List<string>();
        var separators = new List<char>();
        var current = new StringBuilder();
        foreach (var c in token)
        {
            if (c is '.' or ',')
            {
                groups.Add(current.ToString());
                separators.Add(c);
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        groups.Add(current.ToString());
        var readings = new List<decimal>();
        if (separators.Count == 0)
        {
            if (Parse(groups[0]) is { } whole)
                readings.Add(whole);
            return readings;
        }

        // Reading 1: every separator a thousands separator.
        if (groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3)
            && Parse(string.Concat(groups)) is { } thousands)
            readings.Add(thousands);

        // Reading 2: the last separator the decimal point.
        var valid = separators.Count == 1
                    || (groups[0].Length is >= 1 and <= 3 && groups.Skip(1).Take(groups.Count - 2).All(g => g.Length == 3));
        if (valid && Parse(string.Concat(groups.Take(groups.Count - 1)) + "." + groups[^1]) is { } withDecimals
            && !readings.Contains(withDecimals))
            readings.Add(withDecimals);

        return readings;
    }

    /// <summary>
    /// A scalar of a number token as ASCII: a decimal digit (category Nd) as its ASCII digit, a
    /// <c>.</c> or <c>,</c> as itself; null for any other scalar.
    /// </summary>
    private static char? AsAscii(Rune rune)
    {
        if (rune.Value is '.' or ',')
            return (char)rune.Value;
        return Rune.IsDigit(rune) ? (char)('0' + (int)Rune.GetNumericValue(rune)) : null;
    }

    private static IEnumerable<string> SplitAtDoubleSeparators(string run)
    {
        var start = 0;
        for (var i = 1; i < run.Length; i++)
        {
            if (run[i] is '.' or ',' && run[i - 1] is '.' or ',')
            {
                yield return run[start..i];
                start = i;
            }
        }

        yield return run[start..];
    }

    private static decimal? Parse(string digits)
        => decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;
}

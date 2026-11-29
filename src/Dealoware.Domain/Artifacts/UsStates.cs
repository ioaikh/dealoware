using System.Text;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// The two-letter codes a listing's structured location may name (T10 spec
/// §3.4): the 50 states and the District of Columbia. Territories are not in
/// the list.
/// </summary>
public static class UsStates
{
    /// <summary>The 51 codes, in the order the spec lists them.</summary>
    public static readonly IReadOnlyList<string> Codes =
    [
        "AL", "AK", "AZ", "AR", "CA", "CO", "CT", "DE", "DC", "FL", "GA", "HI", "ID", "IL", "IN", "IA", "KS",
        "KY", "LA", "ME", "MD", "MA", "MI", "MN", "MS", "MO", "MT", "NE", "NV", "NH", "NJ", "NM", "NY",
        "NC", "ND", "OH", "OK", "OR", "PA", "RI", "SC", "SD", "TN", "TX", "UT", "VT", "VA", "WA", "WV",
        "WI", "WY"
    ];

    private static readonly HashSet<string> Known = new(Codes, StringComparer.Ordinal);

    /// <summary>
    /// The code a value gives, read without regard to ASCII case, as stored:
    /// upper case. False for any other text.
    /// </summary>
    public static bool TryNormalize(string? value, out string code)
    {
        code = string.Empty;
        if (value is not { Length: 2 } || !Ascii.IsValid(value))
            return false;

        var upper = value.ToUpperInvariant();
        if (!Known.Contains(upper))
            return false;

        code = upper;
        return true;
    }
}

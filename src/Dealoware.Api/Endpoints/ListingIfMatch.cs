using System.Globalization;
using System.Text.RegularExpressions;

namespace Dealoware.Api.Endpoints;

/// <summary>
/// T10 (spec §5.2): the owner's edit's reader of <c>If-Match</c>. It keeps
/// the admin reader's rules for a missing and a malformed header
/// (<c>AdminEditToken.Read</c>): no header, or only blanks, is missing; more
/// than one value, <c>*</c>, or a value not in quotes is malformed; a
/// <c>W/</c> prefix, which a proxy may add to the <c>ETag</c>, is dropped.
/// It does not keep the admin shape, a version, a dash and 16 hex digits,
/// which would refuse <c>"3"</c>. The listing's shape is 1 to 10 ASCII
/// digits, read as a whole number with no sign; a number above the largest
/// version, 4,294,967,295, is malformed.
/// </summary>
internal static partial class ListingIfMatch
{
    public enum Presented
    {
        /// <summary>No <c>If-Match</c> at all: 428.</summary>
        Missing,

        /// <summary>An <c>If-Match</c> that is not one version as the <c>ETag</c> gave it: 400.</summary>
        Malformed,

        Ok
    }

    public static Presented Read(HttpRequest request, out uint version)
    {
        version = 0;
        var values = request.Headers.IfMatch;
        if (values.Count == 0 || values.All(string.IsNullOrWhiteSpace))
            return Presented.Missing;
        if (values.Count != 1)
            return Presented.Malformed;

        var text = values[0]!.Trim();
        if (text.StartsWith("W/", StringComparison.Ordinal))
            text = text[2..];
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
            return Presented.Malformed;

        text = text[1..^1];
        if (!Shape().IsMatch(text)
            || !uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out version))
        {
            version = 0;
            return Presented.Malformed;
        }

        return Presented.Ok;
    }

    [GeneratedRegex(@"\A[0-9]{1,10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();
}

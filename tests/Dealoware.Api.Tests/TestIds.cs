using System.Text.RegularExpressions;

namespace Dealoware.Api.Tests;

/// <summary>
/// A unique test id made of letters only. Offer terms refuse a run of ten or more digits as a
/// phone number (T15, OfferTerms), and about one GUID in twelve holds such a run, so terms built
/// from a raw GUID were refused at random. Each digit of the GUID is read as a letter g to p.
/// <para>
/// Also the other side of the same problem: a text with its GUIDs taken out, for a check that a
/// short value is absent (see <see cref="WithoutGuids"/>).
/// </para>
/// </summary>
internal static class TestIds
{
    public static string Letters() => Letters(32);

    public static string Letters(int length)
    {
        var hex = Guid.NewGuid().ToString("N")[..length];
        return string.Create(hex.Length, hex, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsAsciiDigit(source[i]) ? (char)('g' + (source[i] - '0')) : source[i];
        });
    }

    /// <summary>
    /// The text with every GUID in its usual form (8-4-4-4-12 hex digits, either case) put as
    /// <c>&lt;id&gt;</c>, and nothing else changed: no other hex, no time, no number. A check that
    /// a short value such as <c>4321</c> is absent fails by chance when a random GUID in the text
    /// holds it: about one v4 GUID in 2,100 holds four given digits that start with 4, because
    /// its third group always starts with 4 (CI run 51824548427 failed on
    /// <c>10d9f099-a552-4321-ac86-…</c>). Look for such a value in this text. Look for the GUIDs,
    /// subs and keys themselves in the text as it was: this one has them taken out.
    /// </summary>
    public static string WithoutGuids(string text) => AnyGuid.Replace(text, "<id>");

    private static readonly Regex AnyGuid = new(
        "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

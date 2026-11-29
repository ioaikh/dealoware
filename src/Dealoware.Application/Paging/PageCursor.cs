using System.Globalization;
using System.Text;

namespace Dealoware.Application.Paging;

/// <summary>
/// A place decoded from a cursor (spec §8.3): the order it belongs to, its numbers in the
/// order the format names them, and the ID of the last item returned.
/// </summary>
public sealed record PageCursorPlace(char Order, IReadOnlyList<ulong> Numbers, Guid Id);

/// <summary>
/// T11 (spec §8.3 to §8.5): a cursor, a bookmark of one place in one order. It knows nothing
/// of listings, so that T15's lists can use it with their own sort values.
/// <para>
/// A cursor is the text <c>1:&lt;order&gt;:&lt;number&gt;:…:&lt;id&gt;</c>, coded as base64url
/// with no padding: the version <c>1</c>; one letter for the order; for that order, a fixed
/// number of whole numbers, each of 1 to 19 digits with no sign and no zero in front, at most
/// its bound; and the ID as 32 small hexadecimal digits. A format names, for each of its
/// orders, the bound of each number.
/// </para>
/// <para>
/// A cursor is untrusted input. <see cref="TryDecode"/> refuses, in the ten ways of spec §8.5,
/// anything but a cursor that <see cref="Encode"/> could have made: too long; a character
/// outside base64url, or padding; a length no base64url text has; decoded text with any
/// character but digits, <c>a</c> to <c>f</c>, the order letters and colons; the wrong
/// number of parts for its order; a version that is not 1; an order the format does not
/// know; a number that breaks its shape or its bound; an ID that is not 32 small hexadecimal
/// digits; and a second spelling, which coding the decoded parts again does not give back.
/// </para>
/// </summary>
public sealed class PageCursor
{
    /// <summary>The cursor's version, the first part.</summary>
    public const string Version = "1";

    /// <summary>The most digits a number may have (spec §8.3).</summary>
    public const int MostDigits = 19;

    private readonly IReadOnlyDictionary<char, IReadOnlyList<ulong>> _orders;
    private readonly HashSet<char> _decodedCharacters;

    /// <param name="orders">
    /// For each order, named by one small English letter, the bound of each of its numbers,
    /// in order. An order letter is told apart from a hexadecimal digit by its place.
    /// </param>
    public PageCursor(IReadOnlyDictionary<char, IReadOnlyList<ulong>> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
            throw new ArgumentException("A cursor format names at least one order.", nameof(orders));
        foreach (var (letter, bounds) in orders)
        {
            if (letter is < 'a' or > 'z')
                throw new ArgumentException("An order is one small English letter.", nameof(orders));
            if (bounds.Any(b => b.ToString(CultureInfo.InvariantCulture).Length > MostDigits))
                throw new ArgumentException("A bound has at most 19 digits.", nameof(orders));
        }

        _orders = orders;
        _decodedCharacters = [.. "0123456789abcdef:", .. orders.Keys];
        MaxLength = orders.Values.Max(bounds => CodedLength(LongestText(bounds)));
    }

    /// <summary>The longest cursor of this format: longer ones are refused unread.</summary>
    public int MaxLength { get; }

    /// <summary>The cursor for a place: the order, its numbers and the ID.</summary>
    public string Encode(char order, IReadOnlyList<ulong> numbers, Guid id)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        if (!_orders.TryGetValue(order, out var bounds))
            throw new ArgumentException("The format has no such order.", nameof(order));
        if (numbers.Count != bounds.Count)
            throw new ArgumentException("The order has another number of parts.", nameof(numbers));
        for (var i = 0; i < numbers.Count; i++)
        {
            if (numbers[i] > bounds[i])
                throw new ArgumentOutOfRangeException(nameof(numbers), "A number is above its bound.");
        }

        return Base64Url(Encoding.ASCII.GetBytes(Text(order, numbers, id)));
    }

    /// <summary>
    /// Reads a cursor strictly. False, with no place, for every cursor of spec §8.5; the
    /// caller refuses it without sending anything to the database.
    /// </summary>
    public bool TryDecode(string cursor, out PageCursorPlace? place)
    {
        place = null;
        ArgumentNullException.ThrowIfNull(cursor);

        // 1. Too long.
        if (cursor.Length == 0 || cursor.Length > MaxLength)
            return false;

        // 2. A character outside base64url, padding among them.
        if (!cursor.All(IsBase64UrlCharacter))
            return false;

        // 3. A length no base64url text has.
        if (cursor.Length % 4 == 1)
            return false;

        var standard = cursor.Replace('-', '+').Replace('_', '/');
        standard += new string('=', (4 - standard.Length % 4) % 4);
        var bytes = new byte[standard.Length];
        if (!Convert.TryFromBase64String(standard, bytes, out var written))
            return false;

        // 4. Text of digits, a to f, the order letters and colons only.
        var text = new StringBuilder(written);
        for (var i = 0; i < written; i++)
        {
            var c = (char)bytes[i];
            if (bytes[i] > 0x7F || !_decodedCharacters.Contains(c))
                return false;
            text.Append(c);
        }

        var parts = text.ToString().Split(':');

        // 6. The version; 7. the order; 5. the number of parts for that order.
        if (parts.Length < 2 || parts[0] != Version)
            return false;
        if (parts[1].Length != 1 || !_orders.TryGetValue(parts[1][0], out var bounds))
            return false;
        if (parts.Length != 2 + bounds.Count + 1)
            return false;

        // 8. Each number in its shape and under its bound.
        var numbers = new ulong[bounds.Count];
        for (var i = 0; i < bounds.Count; i++)
        {
            if (!TryReadNumber(parts[2 + i], bounds[i], out numbers[i]))
                return false;
        }

        // 9. The ID.
        var idText = parts[^1];
        if (idText.Length != 32 || !idText.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            return false;
        var id = Guid.ParseExact(idText, "N");

        // 10. One spelling only.
        var order = parts[1][0];
        if (!string.Equals(Encode(order, numbers, id), cursor, StringComparison.Ordinal))
            return false;

        place = new PageCursorPlace(order, numbers, id);
        return true;
    }

    private static bool TryReadNumber(string part, ulong bound, out ulong value)
    {
        value = 0;
        if (part.Length is 0 or > MostDigits)
            return false;
        if (!part.All(c => c is >= '0' and <= '9'))
            return false;
        if (part.Length > 1 && part[0] == '0')
            return false;
        value = ulong.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
        return value <= bound;
    }

    private static string Text(char order, IReadOnlyList<ulong> numbers, Guid id)
    {
        var text = new StringBuilder(Version).Append(':').Append(order);
        foreach (var number in numbers)
            text.Append(':').Append(number.ToString(CultureInfo.InvariantCulture));
        return text.Append(':').Append(id.ToString("N")).ToString();
    }

    private static int LongestText(IReadOnlyList<ulong> bounds)
        => Version.Length + 2 + bounds.Sum(b => 1 + b.ToString(CultureInfo.InvariantCulture).Length) + 1 + 32;

    private static int CodedLength(int bytes) => (bytes * 4 + 2) / 3;

    private static bool IsBase64UrlCharacter(char c)
        => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_';

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

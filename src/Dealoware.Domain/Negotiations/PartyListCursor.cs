using System.Globalization;
using System.Text;

namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T15 (E3.10): an opaque keyset place, newest first (CreatedAt, then Id).
/// </summary>
public static class PartyListCursor
{
    public readonly record struct Place(DateTimeOffset CreatedAt, Guid Id);

    public static string Encode(DateTimeOffset createdAt, Guid id)
    {
        var text = createdAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "\n" + id.ToString("N");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
    }

    public static bool TryDecode(string? raw, out Place place)
    {
        place = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(raw));
            var split = text.IndexOf('\n');
            if (split <= 0)
                return false;
            if (!DateTimeOffset.TryParse(text[..split], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var createdAt))
                return false;
            if (!Guid.TryParseExact(text[(split + 1)..], "N", out var id))
                return false;
            place = new Place(createdAt.ToUniversalTime(), id);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

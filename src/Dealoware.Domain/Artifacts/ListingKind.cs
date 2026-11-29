using System.Text;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// A listing's kind (T10 spec §3.2, HLS E1.1): one item, agreed once, or one
/// that can be agreed many times. Stored with these values. In T10 it is
/// stored and shown only; from T13 it decides what a deal does to the listing.
/// </summary>
public enum ListingKind
{
    Single = 0,
    Repeatable = 1
}

/// <summary>The kind's names in the API: lower case, read without regard to case.</summary>
public static class ListingKinds
{
    public const string Single = "single";
    public const string Repeatable = "repeatable";

    /// <summary>
    /// The kind a name gives, read without regard to ASCII case. False for any
    /// other text, including look-alike letters outside ASCII.
    /// </summary>
    public static bool TryParse(string? name, out ListingKind kind)
    {
        kind = ListingKind.Single;
        if (name is null || !Ascii.IsValid(name))
            return false;

        if (string.Equals(name, Single, StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(name, Repeatable, StringComparison.OrdinalIgnoreCase))
        {
            kind = ListingKind.Repeatable;
            return true;
        }

        return false;
    }

    /// <summary>The kind's name as the API answers it.</summary>
    public static string NameOf(ListingKind kind)
        => kind switch
        {
            ListingKind.Single => Single,
            ListingKind.Repeatable => Repeatable,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a listing kind.")
        };
}

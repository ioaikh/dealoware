using System.Text;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// The managed list of listing categories (T10 spec §3.3; Product
/// requirements, version 10, LST-6). Fixed in code: adding one is a code
/// change, made through a task specification.
/// </summary>
public static class ListingCategories
{
    /// <summary>The category of a listing whose request names none.</summary>
    public const string Default = "other";

    /// <summary>The Category column's length.</summary>
    public const int MaxLength = 32;

    /// <summary>The keys, in the order the spec lists them.</summary>
    public static readonly IReadOnlyList<string> All = ["goods", "vehicles", "property", "services", "rentals", Default];

    /// <summary>
    /// The key a name gives, read without regard to ASCII case. False for any
    /// other text, including look-alike letters outside ASCII.
    /// </summary>
    public static bool TryNormalize(string? name, out string key)
    {
        key = Default;
        if (name is null || !Ascii.IsValid(name))
            return false;

        foreach (var category in All)
        {
            if (string.Equals(name, category, StringComparison.OrdinalIgnoreCase))
            {
                key = category;
                return true;
            }
        }

        return false;
    }
}

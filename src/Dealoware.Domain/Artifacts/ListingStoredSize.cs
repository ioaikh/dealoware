using System.Globalization;
using System.Text;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T18 (task document §2.11, owner's decision 4 (a)): a listing's two sizes, kept on its row so
/// that a search page can stop before it loads too much (<see cref="ListingPageBudget"/>).
/// <list type="bullet">
/// <item><see cref="Bytes"/>: the UTF-8 bytes of all its text: the intent and the city; each
/// entity's name, description and facts; each property's name, type and value; each value's
/// currency and amount (as invariant text without trailing zeros, so the amount as written and as
/// read back from either database counts the same); each free-text location; each time period's start
/// and end (as round-trip text).</item>
/// <item><see cref="Parts"/>: the things a load reads and builds: entities, properties, facts,
/// values, locations and time periods. Entities, properties, values and periods are rows of their
/// own; facts and locations are items of a stored JSON list, parsed on load, so each counts too.</item>
/// </list>
/// The create and the owner's edit write both, with the listing version they were made for; the
/// refill pass writes them for a listing whose sizes are missing or older than its version.
/// </summary>
public readonly record struct ListingStoredSize(long Bytes, int Parts)
{
    public static ListingStoredSize Of(
        string intent,
        string? city,
        IEnumerable<SubjectEntity> entities,
        IEnumerable<ArtifactValue> values,
        IEnumerable<string> locations,
        IEnumerable<TimePeriod> periods)
    {
        long bytes = Utf8(intent) + Utf8(city);
        var parts = 0;
        foreach (var entity in entities)
        {
            parts++;
            bytes += Utf8(entity.Name) + Utf8(entity.Description);
            foreach (var fact in entity.Facts)
            {
                parts++;
                bytes += Utf8(fact);
            }

            foreach (var property in entity.Properties)
            {
                parts++;
                bytes += Utf8(property.Name) + Utf8(property.Type) + Utf8(property.Value);
            }
        }

        foreach (var value in values)
        {
            parts++;
            bytes += Utf8(value.Currency) + Utf8(value.Amount.ToString(AmountFormat, CultureInfo.InvariantCulture));
        }

        foreach (var location in locations)
        {
            parts++;
            bytes += Utf8(location);
        }

        foreach (var period in periods)
        {
            parts++;
            bytes += Utf8(period.Start.ToString("O", CultureInfo.InvariantCulture)) + Utf8(period.End.ToString("O", CultureInfo.InvariantCulture));
        }

        return new ListingStoredSize(bytes, parts);
    }

    /// <summary>An amount with no trailing zeros: 10, 10.0 and 10.00 count as "10".</summary>
    private const string AmountFormat = "0.############################";

    private static int Utf8(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(text);
}

/// <summary>
/// T18 (task document §2.11, owner's decision 4 (a)): how much one search page may load. Before a
/// page is loaded, the find's listings are taken in order while their stored bytes add up to at
/// most <see cref="Bytes"/> and their stored parts to at most <see cref="Parts"/>; the first is
/// always taken. A listing whose sizes are stale counts as the whole of both, so it is loaded
/// alone on its page. The page then holds fewer than <c>limit</c> listings, and the next page's
/// cursor is the place of the last listing kept (a change to T11 specification §8.2, rules 2
/// and 7), so nothing is skipped.
/// </summary>
public static class ListingPageBudget
{
    /// <summary>The bytes of one page: 4 MiB, four listings at the 1 MiB cap.</summary>
    public const long Bytes = 4L * 1024 * 1024;

    /// <summary>
    /// The parts of one page, set from the measurement on PostgreSQL of pages of listings at the
    /// validator's limits with short texts (task document §5.5).
    /// </summary>
    public const int Parts = 40_000;

    /// <summary>One listing's sizes as the find's page sees them: null when they are stale or missing.</summary>
    public readonly record struct Size(Guid Id, long? Bytes, int? Parts);

    /// <summary>How many of <paramref name="sizes"/>, in their order, the page keeps: at least one when there is one.</summary>
    public static int Keep(IReadOnlyList<Size> sizes, long byteBudget = Bytes, int partBudget = Parts)
    {
        ArgumentNullException.ThrowIfNull(sizes);
        long bytes = 0;
        long parts = 0;
        for (var i = 0; i < sizes.Count; i++)
        {
            var (b, p) = sizes[i].Bytes is { } knownBytes && sizes[i].Parts is { } knownParts
                ? (knownBytes, (long)knownParts)
                : (byteBudget, (long)partBudget);
            bytes += b;
            parts += p;
            if (i > 0 && (bytes > byteBudget || parts > partBudget))
                return i;
        }

        return sizes.Count;
    }
}

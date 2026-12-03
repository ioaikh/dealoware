using System.Globalization;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T11g (spec §10.2): the two engine settings that bound the memory the searches of one engine
/// task may take on the database server. Read and checked at start-up by
/// <see cref="ListingSearchOptionsValidator"/>; a value out of range refuses the start.
/// <list type="bullet">
/// <item><c>Search:Places</c> (environment variable <c>Search__Places</c>): how many searches
/// read PostgreSQL at once, 1 to 16; default 1.</item>
/// <item><c>Search:WorkMemMegabytes</c> (<c>Search__WorkMemMegabytes</c>): the memory, in MB,
/// of each step of a search statement that holds rows (<c>work_mem</c>), 16 to 64; default 16.</item>
/// </list>
/// <para>
/// The rule (spec §10.2): engine tasks × places × <see cref="MostStepsOfASearch"/> ×
/// work_mem stays at most a quarter of the database server's memory. The defaults are for
/// production's 1 GB server: 1 × 9 × 16 MB = 144 MB of its 256 MB quarter. The 4 GB proof
/// server runs 3 places at 32 MB: 864 MB of its 1,024 MB quarter. work_mem stays at least
/// 16 MB; for a smaller server, lower the places.
/// </para>
/// </summary>
public sealed class ListingSearchOptions
{
    public const string SectionName = "Search";

    public const string PlacesKey = SectionName + ":Places";

    public const string WorkMemMegabytesKey = SectionName + ":WorkMemMegabytes";

    public const int DefaultPlaces = 1;

    public const int LeastPlaces = 1;

    public const int MostPlaces = 16;

    public const int DefaultWorkMemMegabytes = 16;

    /// <summary>
    /// Below 16 MB the bitmap of a large set of candidates turns lossy sooner (about 64 bytes a
    /// page: 16 MB holds about 262,000 pages exactly); for less memory, lower the places.
    /// </summary>
    public const int LeastWorkMemMegabytes = 16;

    public const int MostWorkMemMegabytes = 64;

    /// <summary>
    /// The most steps one search statement may take a <c>work_mem</c> allowance for: 2 sorts,
    /// 1 bitmap, the 2 stored steps of the two-step statement and a hash for each of the value
    /// and time filters in each step (spec §10.2).
    /// </summary>
    public const int MostStepsOfASearch = 9;

    /// <summary>How many searches read PostgreSQL at once in this engine task.</summary>
    public int Places { get; init; } = DefaultPlaces;

    /// <summary>The <c>work_mem</c> of the search's statements, in MB.</summary>
    public int WorkMemMegabytes { get; init; } = DefaultWorkMemMegabytes;

    /// <summary>The most memory, in MB, the searches of this engine task may take: places × 9 × work_mem.</summary>
    public int MostMegabytesPerEngineTask => Places * MostStepsOfASearch * WorkMemMegabytes;
}

/// <summary>
/// Start-up check of <see cref="ListingSearchOptions"/>: each value is absent (its default) or
/// a whole number in its range; anything else refuses the start with a message that names the
/// setting and its range.
/// </summary>
public static class ListingSearchOptionsValidator
{
    public static readonly string PlacesMessage = string.Create(CultureInfo.InvariantCulture,
        $"{ListingSearchOptions.PlacesKey} (environment variable Search__Places) must be a whole number from "
        + $"{ListingSearchOptions.LeastPlaces} to {ListingSearchOptions.MostPlaces}. Refusing to start.");

    public static readonly string WorkMemMessage = string.Create(CultureInfo.InvariantCulture,
        $"{ListingSearchOptions.WorkMemMegabytesKey} (environment variable Search__WorkMemMegabytes) must be a whole number of MB from "
        + $"{ListingSearchOptions.LeastWorkMemMegabytes} to {ListingSearchOptions.MostWorkMemMegabytes}. Refusing to start.");

    /// <summary>Reads the two settings through <paramref name="get"/> (configuration by key) and checks them.</summary>
    /// <exception cref="InvalidOperationException">A value is not a whole number in its range.</exception>
    public static ListingSearchOptions Read(Func<string, string?> get)
    {
        ArgumentNullException.ThrowIfNull(get);
        return Validate(new ListingSearchOptions
        {
            Places = Number(get(ListingSearchOptions.PlacesKey), ListingSearchOptions.DefaultPlaces, PlacesMessage),
            WorkMemMegabytes = Number(get(ListingSearchOptions.WorkMemMegabytesKey), ListingSearchOptions.DefaultWorkMemMegabytes, WorkMemMessage),
        });
    }

    /// <exception cref="InvalidOperationException">A value is out of its range.</exception>
    public static ListingSearchOptions Validate(ListingSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Places is < ListingSearchOptions.LeastPlaces or > ListingSearchOptions.MostPlaces)
            throw new InvalidOperationException(PlacesMessage);
        if (options.WorkMemMegabytes is < ListingSearchOptions.LeastWorkMemMegabytes or > ListingSearchOptions.MostWorkMemMegabytes)
            throw new InvalidOperationException(WorkMemMessage);
        return options;
    }

    private static int Number(string? value, int otherwise, string message)
    {
        if (string.IsNullOrWhiteSpace(value))
            return otherwise;
        return int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new InvalidOperationException(message);
    }
}

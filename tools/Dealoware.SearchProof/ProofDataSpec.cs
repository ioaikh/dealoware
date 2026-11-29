using Dealoware.Domain.Artifacts;

namespace Dealoware.SearchProof;

/// <summary>
/// The data set of spec §13.3, as numbers. Each one is the spec's; where the spec leaves a
/// choice open, the choice is named here and the record states it.
/// </summary>
public static class ProofDataSpec
{
    /// <summary>The number of listings E2.3 names (spec §13.3).</summary>
    public const long Listings = 10_000_000;

    /// <summary>The seed the proof uses unless another is given.</summary>
    public const ulong DefaultSeed = 20261129;

    /// <summary>Made-up owners: 500,000 for 10 million listings, 20 listings each on average. Scaled with the listings.</summary>
    public const long ListingsPerOwner = 20;

    /// <summary>The calling participant owns 100 Active listings that hold a 10% word (spec §13.3).</summary>
    public const int CallerListings = 100;

    /// <summary>The last creation time of the data. Creation times are spread evenly over the two years before it.</summary>
    public static readonly DateTimeOffset End = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan Span = TimeSpan.FromDays(730);

    public static DateTimeOffset Start => End - Span;

    /// <summary>A listing created before this is older than a year (spec §13.3, the old-only words).</summary>
    public static DateTimeOffset YearAgo => End - TimeSpan.FromDays(365);

    // ---- Status (spec §13.3): Active 80%; Paused 5%, Held 1%, Reserved 4%, Completed 5%, removed 5%.

    public static readonly IReadOnlyList<(ListingStatus Status, double Share)> Statuses =
    [
        (ListingStatus.Active, 0.80), (ListingStatus.Paused, 0.05), (ListingStatus.Held, 0.01),
        (ListingStatus.Reserved, 0.04), (ListingStatus.Completed, 0.05), (ListingStatus.Removed, 0.05)
    ];

    // ---- Entities and properties: one entity for 90%, two for 10%; 0 to 6 properties each, 3 on average.

    public const double TwoEntitiesShare = 0.10;
    public const int MostProperties = 6;

    // ---- Values: none for 25%; one in USD for 70%; USD and a second unit for 5%. Amounts 1 to 1,000,000, small ones more common.

    public const double NoValueShare = 0.25;
    public const double TwoValuesShare = 0.05;
    public const string Unit = "USD";
    public const string SecondUnit = "EUR";
    public const double LeastAmount = 1;
    public const double MostAmount = 1_000_000;

    // ---- Time periods: one for 30% of listings.

    public const double TimePeriodShare = 0.30;

    // ---- Location: for 85%, state, city and ZIP; 20,000 cities, 40,000 ZIPs.

    public const double LocationShare = 0.85;
    public const int Cities = 20_000;
    public const int ZipsPerCity = 2;

    /// <summary>
    /// The weight of each state, made up in the rough shape of the population: the largest
    /// (CA) about 12% of the listings with a location, one (TX) about 8% for M2, the smallest
    /// (WY) under 0.2%.
    /// </summary>
    public static readonly IReadOnlyList<(string State, double Weight)> StateWeights =
    [
        ("AL", 5100), ("AK", 730), ("AZ", 7400), ("AR", 3050), ("CA", 39000), ("CO", 5800), ("CT", 3600),
        ("DE", 1000), ("DC", 680), ("FL", 22200), ("GA", 11000), ("HI", 1440), ("ID", 1940), ("IL", 12550),
        ("IN", 6830), ("IA", 3200), ("KS", 2940), ("KY", 4520), ("LA", 4590), ("ME", 1390), ("MD", 6180),
        ("MA", 7000), ("MI", 10040), ("MN", 5740), ("MS", 2940), ("MO", 6180), ("MT", 1120), ("NE", 1970),
        ("NV", 3180), ("NH", 1400), ("NJ", 9290), ("NM", 2110), ("NY", 19570), ("NC", 10700), ("ND", 780),
        ("OH", 11760), ("OK", 4050), ("OR", 4240), ("PA", 12960), ("RI", 1100), ("SC", 5370), ("SD", 910),
        ("TN", 7130), ("TX", 26500), ("UT", 3420), ("VT", 650), ("VA", 8700), ("WA", 7810), ("WV", 1770),
        ("WI", 5910), ("WY", 580)
    ];

    public const string LargestState = "CA";
    public const string SmallestState = "WY";

    /// <summary>The state of about 8% for M2 (spec §13.5).</summary>
    public const string EightPercentState = "TX";

    // ---- Category (spec §13.3): goods 50%, services 15%, vehicles 10%, rentals 10%, other 10%, property 5%.

    public static readonly IReadOnlyList<(string Category, double Share)> Categories =
    [
        ("goods", 0.50), ("services", 0.15), ("vehicles", 0.10), ("rentals", 0.10), ("other", 0.10), ("property", 0.05)
    ];

    // ---- Intent (spec §13.3): sell 50%, buy 20%, rent 10%, offer 10%, exchange 5%, others 5%.

    public static readonly IReadOnlyList<(string Intent, double Share)> Intents =
    [
        ("sell", 0.50), ("buy", 0.20), ("rent", 0.10), ("offer", 0.10), ("exchange", 0.05),
        ("trade", 0.01), ("swap", 0.01), ("lease", 0.01), ("barter", 0.01), ("gift", 0.01)
    ];

    // ---- The class words (spec §13.3): the share of Active listings that match each word.

    public static readonly IReadOnlyList<(string Group, double Share, string Label)> Classes =
    [
        (ProofWords.Share10, 0.10, "10%"), (ProofWords.Share5, 0.05, "5%"), (ProofWords.Share2, 0.02, "2%"),
        (ProofWords.Share1, 0.01, "1%"), (ProofWords.Share04, 0.004, "0.4%"), (ProofWords.Share01, 0.001, "0.1%"),
        (ProofWords.Share0001, 0.00001, "0.001%")
    ];

    /// <summary>
    /// The three words held only by listings older than a year: each by 1% to 5% of all
    /// listings (spec §13.3). Here 1%, 3% and 5%, placed on the older half at twice that rate.
    /// </summary>
    public static readonly IReadOnlyList<double> OldOnlyShares = [0.01, 0.03, 0.05];

    /// <summary>
    /// N19 (spec §13.5, §13.6 rule 7): a common word with a filter under which it has fewer than
    /// 51 matches, the hard case for newest first (§10.2) in which a filter leaves few. Each of
    /// the three words is held by a share of all listings from 1% to 5%, spread over time, and
    /// its filter is a category, a state and a city: <see cref="FewUnderFilterCategory"/>, the
    /// word's state, and the city of that state where the most listings of that category are
    /// shown. Under the filter the data maker places the word on exactly
    /// <see cref="FewUnderFilterShown"/> listings a search shows (fewer when the city has fewer,
    /// on a small data set), and on up to <see cref="FewUnderFilterHidden"/> that it does not
    /// show; nowhere else under the filter. <c>count</c> checks the number.
    /// </summary>
    public static readonly IReadOnlyList<(double Share, string State)> FewUnderFilter =
    [
        (0.01, LargestState), (0.03, EightPercentState), (0.05, "OH")
    ];

    public const string FewUnderFilterCategory = "goods";
    public const int FewUnderFilterShown = 30;
    public const int FewUnderFilterHidden = 5;

    /// <summary>
    /// The state and category under which no 10% word is placed, for N18 (spec §13.5): a 10%
    /// word with a state and a category under which it has no match.
    /// </summary>
    public const string VoidState = LargestState;
    public const string VoidCategory = "services";

    // ---- The filters of the timed searches (spec §13.5).

    /// <summary>F8, M1, M2: a value range of 10 to 500 USD.</summary>
    public const string ValueMin = "10";
    public const string ValueMax = "500";

    /// <summary>F9, M1, M2: a time window of one month, six months before the end of the data.</summary>
    public const string TimeFrom = "2026-05-01T00:00:00Z";
    public const string TimeTo = "2026-05-31T23:59:59Z";

    /// <summary>The made-up owners for <paramref name="listings"/> listings: 500,000 for 10 million.</summary>
    public static long OwnersFor(long listings) => Math.Max(1, listings / ListingsPerOwner);
}

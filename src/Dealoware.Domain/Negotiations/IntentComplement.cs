namespace Dealoware.Domain.Negotiations;

/// <summary>
/// The engine's fixed table of intents that pair (T12 spec §5.2): one list of pairs, from
/// which both lookups are made, whether a word is in the table and what its partners are, so
/// that the two can never drift apart.
/// <para>
/// Each pair works both ways: the pair (a, b) makes a a partner of b and b a partner of a. A
/// pair of one word with itself makes that word its own partner (exchange, swap). The 20 built
/// pairs are kept (PRD decision 84); rent in and lease in are further partners of rent out and
/// lease out, and exchange and swap pair with themselves (decisions 80 and 84). So the table
/// holds 24 pairs, 44 words and 46 ordered (word, partner) entries.
/// </para>
/// <para>
/// Intents are compared in normal form (spec §5.1): trimmed of white space at both ends, then
/// lower-cased by the invariant culture. Inner white space is kept exactly, so "rent  out"
/// (two spaces) is not "rent out". The comparison is ordinal.
/// </para>
/// <para>
/// A listing whose intent is not in the table can still be negotiated: the caller's own intent
/// is taken as given (decision 80; <see cref="Negotiation.StartFromListing"/>). The catalog is
/// in the PoC scenarios guide in docs/product.
/// </para>
/// </summary>
public static class IntentComplement
{
    /// <summary>
    /// The pairs, in the order of spec §5.2: the 20 built pairs, then the four added. This
    /// order is the order of each word's partners: the built pair first.
    /// </summary>
    private static readonly (string First, string Second)[] PairList =
    [
        // The 20 built pairs (decision 84).
        ("buy", "sell"),
        ("order", "fulfill"),
        ("acquire", "dispose"),
        ("import", "export"),
        ("provide", "consume"),
        ("deliver", "receive"),
        ("perform", "commission"),
        ("rent", "rent out"),
        ("lease", "lease out"),
        ("borrow", "lend"),
        ("hire", "hire out"),
        ("visit", "host"),
        ("stay", "accommodate"),
        ("book", "list"),
        ("see", "show"),
        ("watch", "stream"),
        ("attend", "present"),
        ("access", "grant"),
        ("subscribe", "publish"),
        ("seek", "offer"),

        // The four added (decisions 80 and 84).
        ("rent in", "rent out"),
        ("lease in", "lease out"),
        ("exchange", "exchange"),
        ("swap", "swap")
    ];

    /// <summary>Each word's partners, in the order of the pairs. Made from <see cref="PairList"/> only.</summary>
    private static readonly Dictionary<string, List<string>> PartnerMap = BuildPartnerMap();

    /// <summary>Every ordered (word, partner) entry. Made from <see cref="PairList"/> only.</summary>
    private static readonly HashSet<(string, string)> Entries = PartnerMap
        .SelectMany(w => w.Value.Select(p => (w.Key, p)))
        .ToHashSet();

    /// <summary>The words, in the order each first appears in the pairs.</summary>
    private static readonly IReadOnlyList<string> Words = PairList
        .SelectMany(p => new[] { p.First, p.Second })
        .Distinct(StringComparer.Ordinal)
        .ToList()
        .AsReadOnly();

    private static Dictionary<string, List<string>> BuildPartnerMap()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (first, second) in PairList)
        {
            Add(first, second);
            if (!string.Equals(first, second, StringComparison.Ordinal))
                Add(second, first);
        }

        return map;

        void Add(string word, string partner)
        {
            if (!map.TryGetValue(word, out var partners))
                map[word] = partners = new List<string>();
            if (!partners.Contains(partner, StringComparer.Ordinal))
                partners.Add(partner);
        }
    }

    /// <summary>
    /// The normal form of an intent (spec §2, §5.1): trimmed, then lower-cased by the invariant
    /// culture. Inner white space is kept. Every lookup of the table uses it, and a negotiation
    /// stores both its intents in it.
    /// </summary>
    public static string Normalize(string intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return intent.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Whether two intents pair: the second, in normal form, is one of the first's partners.
    /// False when either is blank. Over the 46 ordered entries of the table.
    /// </summary>
    public static bool AreComplementary(string intentA, string intentB)
    {
        if (string.IsNullOrWhiteSpace(intentA) || string.IsNullOrWhiteSpace(intentB))
            return false;

        return Entries.Contains((Normalize(intentA), Normalize(intentB)));
    }

    /// <summary>Whether the intent, in normal form, is a word of the table.</summary>
    public static bool IsInTable(string intent)
        => !string.IsNullOrWhiteSpace(intent) && PartnerMap.ContainsKey(Normalize(intent));

    /// <summary>
    /// The partners of the intent, in normal form, in the order of the pairs (the built pair
    /// first): <c>rent out</c> gives <c>rent</c>, then <c>rent in</c>. Empty for a word that is
    /// not in the table, and for a blank intent.
    /// </summary>
    public static IReadOnlyList<string> PartnersOf(string intent)
    {
        if (string.IsNullOrWhiteSpace(intent))
            return [];

        return PartnerMap.TryGetValue(Normalize(intent), out var partners) ? partners.AsReadOnly() : [];
    }

    /// <summary>The 24 pairs of the table, in their order (spec §5.2).</summary>
    public static IReadOnlyList<(string First, string Second)> GetPairs() => Array.AsReadOnly(PairList);

    /// <summary>The 44 words of the table, in the order each first appears in the pairs.</summary>
    public static IReadOnlyCollection<string> GetAllIntents() => Words;
}

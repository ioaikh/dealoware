namespace Dealoware.Domain.Negotiations;

/// <summary>
/// T63 (E5.9, PRD decision 128, task document 2.4): the types of negotiation, as stored. A
/// common trade (its listing's intent in <see cref="IntentComplement"/>'s table) is a
/// <see cref="Sale"/>, a <see cref="Rental"/>, a <see cref="Service"/> or an
/// <see cref="Exchange"/>; every other trade is <see cref="Other"/>. Each type has one platform
/// default strategy in use (<see cref="Strategies.PlatformDefaultStrategy"/>) and one built-in
/// (<see cref="Strategies.PlatformDefaultBuiltIns"/>).
/// <para>
/// T63b (2.4): the fixed table, every pair of the intents table in its order with its type, and
/// from it the map from each of the 44 words to its type. Every word belongs to exactly one pair
/// but <c>rent out</c> and <c>lease out</c>, whose pairs have the same type, so the map is well
/// defined (T63-01 keeps it so). <see cref="Of(string?)"/> gives <see cref="Other"/> for any word
/// not in it. The type of a negotiation is the type of its listing's intent, party B's
/// (<see cref="Of(Negotiation)"/>): the caller's intent decides nothing.
/// </para>
/// </summary>
public static class NegotiationTypes
{
    public const string Sale = "sale";

    public const string Rental = "rental";

    public const string Service = "service";

    public const string Exchange = "exchange";

    /// <summary>Every trade whose listing's intent is not in the table: the general one.</summary>
    public const string Other = "other";

    /// <summary>The longest code stored (task document 2.4: at most 16 characters).</summary>
    public const int CodeMax = 16;

    /// <summary>The five codes, in the order of task document 2.4 and Appendix A.</summary>
    public static readonly IReadOnlyList<string> All = [Sale, Rental, Service, Exchange, Other];

    /// <summary>
    /// Task document 2.4: every pair of <see cref="IntentComplement.GetPairs"/>, in its order,
    /// with its type. T63-01 checks that the pairs are the intents table's, one for one.
    /// </summary>
    private static readonly (string First, string Second, string Type)[] PairList =
    [
        ("buy", "sell", Sale),
        ("order", "fulfill", Sale),
        ("acquire", "dispose", Sale),
        ("import", "export", Sale),
        ("provide", "consume", Service),
        ("deliver", "receive", Service),
        ("perform", "commission", Service),
        ("rent", "rent out", Rental),
        ("lease", "lease out", Rental),
        ("borrow", "lend", Rental),
        ("hire", "hire out", Rental),
        ("visit", "host", Service),
        ("stay", "accommodate", Rental),
        ("book", "list", Rental),
        ("see", "show", Service),
        ("watch", "stream", Service),
        ("attend", "present", Service),
        ("access", "grant", Service),
        ("subscribe", "publish", Service),
        ("seek", "offer", Sale),
        ("rent in", "rent out", Rental),
        ("lease in", "lease out", Rental),
        ("exchange", "exchange", Exchange),
        ("swap", "swap", Exchange)
    ];

    /// <summary>Each word of the table, in normal form, to its type. Made from <see cref="PairList"/> only.</summary>
    private static readonly Dictionary<string, string> WordTypes = BuildWordTypes();

    private static Dictionary<string, string> BuildWordTypes()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (first, second, type) in PairList)
        {
            foreach (var word in new[] { first, second })
            {
                // A word of two pairs must have one type: a fault here is a fault of the table.
                if (map.TryGetValue(word, out var known) && !string.Equals(known, type, StringComparison.Ordinal))
                    throw new InvalidOperationException($"The intent '{word}' would have two types.");
                map[word] = type;
            }
        }

        return map;
    }

    /// <summary>The 24 pairs with their types, in the order of the intents table.</summary>
    public static IReadOnlyList<(string First, string Second, string Type)> Pairs => Array.AsReadOnly(PairList);

    /// <summary>
    /// The type of an intent, in normal form (<see cref="IntentComplement.Normalize"/>: trimmed,
    /// lower-cased, inner white space kept): its pair's type when the word is in the table,
    /// otherwise <see cref="Other"/>; also for a blank or missing intent.
    /// </summary>
    public static string Of(string? intent)
    {
        if (string.IsNullOrWhiteSpace(intent))
            return Other;
        return WordTypes.TryGetValue(IntentComplement.Normalize(intent), out var type) ? type : Other;
    }

    /// <summary>
    /// The type of a negotiation (task document 2.4, point G): the type of its listing's intent,
    /// party B's (<see cref="Negotiation.PartyBIntent"/>, stored in normal form), whatever party
    /// A's is. Both sides of a negotiation have the same type.
    /// </summary>
    public static string Of(Negotiation negotiation)
    {
        ArgumentNullException.ThrowIfNull(negotiation);
        return Of(negotiation.PartyBIntent);
    }

    /// <summary>Whether <paramref name="code"/> is one of the five stored codes (ordinal).</summary>
    public static bool IsCode(string? code)
        => code is not null && All.Contains(code, StringComparer.Ordinal);
}

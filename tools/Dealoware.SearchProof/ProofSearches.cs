using System.Globalization;
using System.Text;

namespace Dealoware.SearchProof;

/// <summary>One timed search of spec §13.5.</summary>
public sealed record ProofSearch(string Id, string Description, bool Judged, string Sort);

/// <summary>
/// One call of a timed search: its query-string parameters, in order, and what the answer must
/// hold. <see cref="Offset"/> is the number of matches the pages before this one held: 0 on a
/// first page, 4,950 on the 100th page of N14 (spec §13.5).
/// </summary>
public sealed record SearchCall(string Search, int Round, IReadOnlyList<KeyValuePair<string, string>> Parameters, int Limit, int Offset)
{
    public string Value(string name) => Parameters.FirstOrDefault(p => p.Key == name).Value;

    public bool Has(string name) => Parameters.Any(p => p.Key == name);

    public string Sort => Has("sort") ? Value("sort") : "newest";

    /// <summary>The path and query of the call, every value encoded.</summary>
    public string PathAndQuery()
    {
        var query = new StringBuilder("/search/artifacts?");
        for (var i = 0; i < Parameters.Count; i++)
        {
            if (i > 0)
                query.Append('&');
            query.Append(Uri.EscapeDataString(Parameters[i].Key)).Append('=').Append(Uri.EscapeDataString(Parameters[i].Value));
        }

        return query.ToString();
    }
}

/// <summary>A cursor read before the run, for N14 or B3, and the page its call asks for.</summary>
public sealed record ProofCursor(string Search, string Word, string Cursor, int Page, int Offset, int Retries = 0);

/// <summary>The cursors read once before the run (spec §13.5, N14 and B3).</summary>
public sealed record CursorsResult(List<ProofCursor> Cursors);

/// <summary>
/// The timed searches of spec §13.5, and the call each makes on each round. "A word of a class"
/// is a different word of that class on each round; a city and a ZIP differ on each round.
/// The run is <see cref="Rounds"/> rounds; in each, every search is called once, in one fixed
/// mixed order (spec §13.6, rule 3).
/// </summary>
public sealed class ProofSearches
{
    /// <summary>The rounds of the run (spec §13.6, rule 3).</summary>
    public const int Rounds = 200;

    /// <summary>N14: the 100th page; B3: the 20th page (spec §13.5).</summary>
    public const int N14Page = 100;
    public const int B3Page = 20;

    /// <summary>The page size when <c>limit</c> is left out.</summary>
    public const int DefaultLimit = 50;

    /// <summary>The seed of the fixed mixed order.</summary>
    private const int OrderSeed = 1311;

    public static readonly IReadOnlyList<ProofSearch> All =
    [
        new("N1", "Newest first, a word of class 0.001%", true, "newest"),
        new("N2", "Newest first, a word of class 0.1%", true, "newest"),
        new("N3", "Newest first, a word of class 0.4%", true, "newest"),
        new("N4", "Newest first, a word of class 1%", true, "newest"),
        new("N5", "Newest first, a word of class 2%", true, "newest"),
        new("N6", "Newest first, a word of class 5%", true, "newest"),
        new("N7", "Newest first, a word of class 10%", true, "newest"),
        new("N8", "Newest first, the 50% word sell", true, "newest"),
        new("N9", "Newest first, the three-letter start with the most matches", true, "newest"),
        new("N10", "A 10% word with limit=100", true, "newest"),
        new("N11", "Ten words: two of each class from 10% down to 0.4%", true, "newest"),
        new("N12", "Two common words often together: a 10% word and sell", true, "newest"),
        new("N13", "Two common words rarely together: a 10% word and a 1% word", true, "newest"),
        new("N14", "The 100th page of a 10% word (cursor read before the run)", true, "newest"),
        new("N15", "A word in no listing", true, "newest"),
        new("N16", "The ignored word the alone, searched as a start of a word", true, "newest"),
        new("N17", "A word held only by listings older than a year", true, "newest"),
        new("N18", "A 10% word with a state and a category under which it has no match", true, "newest"),
        new("N19", "A common word (1% to 5% of listings) with a category, a state and a city under which it has 1 to 50 matches", true, "newest"),
        new("F1", "A 10% word, intent=sell", true, "newest"),
        new("F2", "A 10% word, category=goods", true, "newest"),
        new("F3", "A 10% word, category=property", true, "newest"),
        new("F4", "A 10% word, the largest state", true, "newest"),
        new("F5", "A 10% word, the smallest state", true, "newest"),
        new("F6", "A 10% word, a state and a city (a different city each round)", true, "newest"),
        new("F7", "A 10% word, a ZIP (a different ZIP each round)", true, "newest"),
        new("F8", "A 10% word, a value range of 10 to 500 USD", true, "newest"),
        new("F9", "A 10% word, a time window of one month", true, "newest"),
        new("M1", "A 10% word, category=goods, the largest state, the value range and the time window", true, "newest"),
        new("M2", "A 10% word, category=services, a state of about 8%, the value range and the time window", true, "newest"),
        new("B1", "Best match, a word of class 0.1%", true, "best"),
        new("B2", "Best match, a word of class 0.4%", true, "best"),
        new("B3", "Best match, the 20th page of a 0.4% word (cursor read before the run)", true, "best"),
        new("B4", "Best match, a word of class 1%", false, "best"),
        new("B5", "Best match, a word of class 5%", false, "best"),
        new("B6", "Best match, a word of class 10%", false, "best"),
    ];

    private readonly ProofWords _words;
    private readonly string _mostMatchedStart;
    private readonly IReadOnlyList<ProofCursor> _cursors;
    private readonly IReadOnlyList<FewUnderFilterWord> _fewUnderFilter;

    public ProofSearches(ProofWords words, string mostMatchedStart, IReadOnlyList<FewUnderFilterWord> fewUnderFilter, IReadOnlyList<ProofCursor>? cursors = null)
    {
        _words = words;
        _mostMatchedStart = mostMatchedStart;
        _fewUnderFilter = fewUnderFilter;
        _cursors = cursors ?? [];
    }

    /// <summary>
    /// Who uses each class's words, in one round: a search, or one of N11's two words of a class
    /// (N11a, N11b). Each has its own place in the class's list, spread over it, so that no two
    /// uses in one round share a word where the list holds enough words: a word read by one
    /// search must not warm the cold call of another (spec §13.6, rules 2 and 3). Only the 10%
    /// class, five words for twenty uses, must share: each of its words serves four uses a round,
    /// and a search that is recorded and not judged reads its word only after every judged search
    /// that reads the same word in that round.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Uses = new Dictionary<string, IReadOnlyList<string>>
    {
        // The 10% words: a use's word is its place here, taken five apart, so each word serves the
        // uses at places k, k + 5, k + 10 and k + 15. B6, recorded and not judged, shares its word
        // only with searches that come before it in the round's order (F9, M2, N12), so its heavy
        // read never warms a judged search's word (spec §13.6, rule 3).
        [ProofWords.Share10] = ["N7", "N10", "N11a", "N11b", "F9", "N13", "N14", "N18", "F1", "M2", "F2", "F3", "F4", "F5", "N12", "F6", "F7", "F8", "M1", "B6"],
        [ProofWords.Share5] = ["N6", "N11a", "N11b", "B5"],
        [ProofWords.Share2] = ["N5", "N11a", "N11b"],
        [ProofWords.Share1] = ["N4", "N11a", "N11b", "N13", "B4"],
        [ProofWords.Share04] = ["N3", "N11a", "N11b", "B2", "B3"],
        [ProofWords.Share01] = ["N2", "B1"],
        [ProofWords.Share0001] = ["N1"],
        [ProofWords.OldOnly] = ["N17"]
    };

    public static ProofSearch Find(string id) => All.Single(s => s.Id == id);

    /// <summary>The fixed mixed order of one round: the same on every round, not grouped by kind.</summary>
    public static IReadOnlyList<string> RoundOrder()
    {
        var ids = All.Select(s => s.Id).ToList();
        var random = new Random(OrderSeed);
        for (var i = ids.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (ids[i], ids[j]) = (ids[j], ids[i]);
        }

        return ids;
    }

    /// <summary>The word of <paramref name="group"/> that <paramref name="use"/> takes on <paramref name="round"/>: its own place, moved on one word a round.</summary>
    public string Word(string group, string use, int round)
    {
        var list = _words[group];
        var uses = Uses[group];
        var k = uses.ToList().IndexOf(use);
        if (k < 0)
            throw new ArgumentOutOfRangeException(nameof(use), use, $"Not a use of {group}.");
        var spacing = list.Count >= uses.Count ? list.Count / uses.Count : 1;
        return list[(round + k * spacing) % list.Count];
    }

    /// <summary>The words that need a cursor before the run: the 10% words for N14, the 0.4% words for B3.</summary>
    public IEnumerable<(string Search, string Word, string Sort, int Page)> CursorNeeds()
        => _words[ProofWords.Share10].Select(w => ("N14", w, "newest", N14Page))
            .Concat(_words[ProofWords.Share04].Select(w => ("B3", w, "best", B3Page)));

    /// <summary>The call search <paramref name="id"/> makes on round <paramref name="round"/>.</summary>
    public SearchCall CallFor(string id, int round)
    {
        var p = new List<KeyValuePair<string, string>>();
        var limit = DefaultLimit;
        var offset = 0;
        void Add(string name, string value) => p.Add(new(name, value));
        string W10() => Word(ProofWords.Share10, id, round);

        switch (id)
        {
            case "N1": Add("q", Word(ProofWords.Share0001, id, round)); break;
            case "N2": Add("q", Word(ProofWords.Share01, id, round)); break;
            case "N3": Add("q", Word(ProofWords.Share04, id, round)); break;
            case "N4": Add("q", Word(ProofWords.Share1, id, round)); break;
            case "N5": Add("q", Word(ProofWords.Share2, id, round)); break;
            case "N6": Add("q", Word(ProofWords.Share5, id, round)); break;
            case "N7": Add("q", W10()); break;
            case "N8": Add("q", ProofWords.Share50Word); break;
            case "N9": Add("q", _mostMatchedStart); break;
            case "N10": Add("q", W10()); Add("limit", "100"); limit = 100; break;
            case "N11":
                Add("q", string.Join(' ', new[] { ProofWords.Share10, ProofWords.Share5, ProofWords.Share2, ProofWords.Share1, ProofWords.Share04 }
                    .SelectMany(g => new[] { Word(g, "N11a", round), Word(g, "N11b", round) })));
                break;
            case "N12": Add("q", W10() + " " + ProofWords.Share50Word); break;
            case "N13": Add("q", W10() + " " + Word(ProofWords.Share1, id, round)); break;
            case "N14":
            {
                var c = CursorOf("N14", W10());
                Add("q", c.Word); AddCursor(Add, c); offset = c.Offset;
                break;
            }
            case "N15": Add("q", _words[ProofWords.InNoListing][0]); break;
            case "N16": Add("q", "the"); break;
            case "N17": Add("q", Word(ProofWords.OldOnly, id, round)); break;
            case "N18":
                Add("q", W10()); Add("category", ProofDataSpec.VoidCategory); Add("state", ProofDataSpec.VoidState);
                break;
            case "N19":
            {
                var f = _fewUnderFilter[round % _fewUnderFilter.Count];
                Add("q", f.Word); Add("category", f.Category); Add("state", f.State); Add("city", f.City);
                break;
            }
            case "F1": Add("q", W10()); Add("intent", "sell"); break;
            case "F2": Add("q", W10()); Add("category", "goods"); break;
            case "F3": Add("q", W10()); Add("category", "property"); break;
            case "F4": Add("q", W10()); Add("state", ProofDataSpec.LargestState); break;
            case "F5": Add("q", W10()); Add("state", ProofDataSpec.SmallestState); break;
            case "F6":
            {
                var city = (int)((round * 7919L + 17) % ProofDataSpec.Cities);
                Add("q", W10()); Add("state", ProofGeography.StateOfCity(city)); Add("city", ProofGeography.CityName(city));
                break;
            }
            case "F7": Add("q", W10()); Add("zip", ProofGeography.ZipCode((int)((round * 104729L + 31) % ProofGeography.Zips))); break;
            case "F8": Add("q", W10()); AddValueRange(Add); break;
            case "F9": Add("q", W10()); AddTimeWindow(Add); break;
            case "M1":
                Add("q", W10()); Add("category", "goods"); Add("state", ProofDataSpec.LargestState); AddValueRange(Add); AddTimeWindow(Add);
                break;
            case "M2":
                Add("q", W10()); Add("category", "services"); Add("state", ProofDataSpec.EightPercentState); AddValueRange(Add); AddTimeWindow(Add);
                break;
            case "B1": Add("q", Word(ProofWords.Share01, id, round)); Add("sort", "best"); break;
            case "B2": Add("q", Word(ProofWords.Share04, id, round)); Add("sort", "best"); break;
            case "B3":
            {
                var c = CursorOf("B3", Word(ProofWords.Share04, id, round));
                Add("q", c.Word); Add("sort", "best"); AddCursor(Add, c); offset = c.Offset;
                break;
            }
            case "B4": Add("q", Word(ProofWords.Share1, id, round)); Add("sort", "best"); break;
            case "B5": Add("q", Word(ProofWords.Share5, id, round)); Add("sort", "best"); break;
            case "B6": Add("q", W10()); Add("sort", "best"); break;
            default: throw new ArgumentOutOfRangeException(nameof(id), id, "Not a timed search.");
        }

        return new SearchCall(id, round, p, limit, offset);
    }

    private ProofCursor CursorOf(string search, string word)
        => _cursors.FirstOrDefault(c => c.Search == search && c.Word == word)
           ?? throw new ProofException($"No cursor for {search}: run the cursors mode before the run.");

    private static void AddCursor(Action<string, string> add, ProofCursor cursor)
    {
        if (cursor.Cursor.Length > 0)
            add("cursor", cursor.Cursor);
    }

    private static void AddValueRange(Action<string, string> add)
    {
        add("valueUnit", ProofDataSpec.Unit);
        add("valueMin", ProofDataSpec.ValueMin);
        add("valueMax", ProofDataSpec.ValueMax);
    }

    private static void AddTimeWindow(Action<string, string> add)
    {
        add("timeFrom", ProofDataSpec.TimeFrom);
        add("timeTo", ProofDataSpec.TimeTo);
    }

    /// <summary>A whole number in the record's style.</summary>
    public static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
}

using System.Security.Cryptography;
using System.Text;

namespace Dealoware.SearchProof;

/// <summary>
/// The word lists of spec §13.3, kept in <c>words/</c> beside the program: the 20,000 ordinary
/// words of all other text, most common first, and the class words with their groups. Lines
/// that start with <c>#</c> are notes.
/// </summary>
public sealed class ProofWords
{
    public const string BackgroundFile = "background.txt";
    public const string ClassesFile = "classes.txt";

    /// <summary>The number of ordinary words (spec §13.3).</summary>
    public const int BackgroundCount = 20_000;

    // The groups of classes.txt.
    public const string Share10 = "share-10";
    public const string Share5 = "share-5";
    public const string Share2 = "share-2";
    public const string Share1 = "share-1";
    public const string Share04 = "share-0.4";
    public const string Share01 = "share-0.1";
    public const string Share0001 = "share-0.001";
    public const string OldOnly = "old-only";
    /// <summary>N19's words: common words, each with a filter under which it has few matches.</summary>
    public const string FewUnderFilter = "few-under-filter";
    public const string InNoListing = "in-no-listing";

    /// <summary>The 50% word: the intent <c>sell</c> (spec §13.3).</summary>
    public const string Share50Word = "sell";

    /// <summary>Each group and the number of words it must hold (spec §13.3).</summary>
    public static readonly IReadOnlyList<(string Group, int Count)> Groups =
    [
        (Share10, 5), (Share5, 5), (Share2, 10), (Share1, 10), (Share04, 20), (Share01, 20), (Share0001, 200),
        (OldOnly, 3), (FewUnderFilter, 3), (InNoListing, 1)
    ];

    public IReadOnlyList<string> Background { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> ByGroup { get; }

    /// <summary>The SHA-256 of the two files as read, for the record: the lists and the seed fix the data.</summary>
    public string Fingerprint { get; }

    private ProofWords(IReadOnlyList<string> background, IReadOnlyDictionary<string, IReadOnlyList<string>> byGroup, string fingerprint)
    {
        Background = background;
        ByGroup = byGroup;
        Fingerprint = fingerprint;
    }

    public IReadOnlyList<string> this[string group] => ByGroup[group];

    /// <summary>Every word placed on purpose: the class words, the old-only words and N19's words.</summary>
    public IEnumerable<string> PlacedWords => Groups.Where(g => g.Group != InNoListing).SelectMany(g => ByGroup[g.Group]);

    /// <summary>The lists beside the program, or in <paramref name="directory"/>.</summary>
    public static ProofWords Load(string? directory = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "words");
        var backgroundText = File.ReadAllText(Path.Combine(directory, BackgroundFile), Encoding.UTF8);
        var classesText = File.ReadAllText(Path.Combine(directory, ClassesFile), Encoding.UTF8);

        var background = Lines(backgroundText).ToList();
        if (background.Count != BackgroundCount)
            throw new InvalidDataException($"{BackgroundFile} holds {background.Count} words, not {BackgroundCount}.");

        var byGroup = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in Lines(classesText))
        {
            var parts = line.Split(' ');
            if (parts.Length != 2)
                throw new InvalidDataException($"{ClassesFile}: a line is not a group and a word.");
            if (!byGroup.TryGetValue(parts[0], out var words))
                byGroup[parts[0]] = words = [];
            words.Add(parts[1]);
        }

        foreach (var (group, count) in Groups)
        {
            if (!byGroup.TryGetValue(group, out var words) || words.Count != count)
                throw new InvalidDataException($"{ClassesFile}: group {group} must hold {count} words.");
        }

        var all = background.Concat(byGroup.Values.SelectMany(w => w)).Append(Share50Word).ToList();
        if (all.Any(w => w.Length == 0 || !w.All(c => c is >= 'a' and <= 'z')))
            throw new InvalidDataException("Every word is small letters a to z only.");
        var placed = byGroup.Values.SelectMany(w => w).ToList();
        if (placed.Distinct(StringComparer.Ordinal).Count() != placed.Count || placed.Intersect(background, StringComparer.Ordinal).Any())
            throw new InvalidDataException("A class word is listed twice, or is also an ordinary word.");

        // Line ends as committed (LF), whatever a checkout made of them, so the fingerprint is the same on every machine.
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (backgroundText + "\n" + classesText).Replace("\r\n", "\n", StringComparison.Ordinal)))).ToLowerInvariant();
        return new ProofWords(
            background,
            byGroup.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal),
            fingerprint);
    }

    private static IEnumerable<string> Lines(string text)
        => text.Split('\n')
            .Select(l => l.TrimEnd('\r').Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'));
}

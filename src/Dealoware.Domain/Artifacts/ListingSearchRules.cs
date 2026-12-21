using System.Text;

namespace Dealoware.Domain.Artifacts;

/// <summary>
/// T11 (spec §9.7): the one place for the text of search. The fold table and
/// the engine's own fold and cut (§5.1); <b>clean</b>, the word list's
/// expression and the statement that adds it (§9.2); the four index
/// statements written as raw SQL, the condition each of the seven indexes
/// serves (§9.6, §13.7), and the Active and stale conditions.
/// <para>
/// The migration, the start-up schema of test and development databases
/// (§12.2, rule 7), the search statements and the engine's fold take their
/// text from here, and spell none of it themselves. Once released, the text
/// is frozen like the migration that used it: a change to the expression or
/// to the fold table is a new migration that adds a new column and a new
/// index under new names (§9.7, rule 3). T11-41 pins it.
/// </para>
/// </summary>
public static class ListingSearchRules
{
    /// <summary>The listing table, which holds the word list and the seven indexes.</summary>
    public const string Table = "Artifacts";

    /// <summary>The word list's column, on PostgreSQL only and not in the model (§9.2).</summary>
    public const string WordListColumn = "SearchWords";

    /// <summary>The names text (weight A).</summary>
    public const string NamesColumn = "SearchNames";

    /// <summary>The descriptions text (weight B).</summary>
    public const string DescriptionsColumn = "SearchDescriptions";

    /// <summary>The properties text (weight C).</summary>
    public const string PropertiesColumn = "SearchProperties";

    /// <summary>The mark: the listing version at which the three texts were made (§9.3).</summary>
    public const string MarkColumn = "SearchTextVersion";

    /// <summary>The five columns T11 adds to the listing row: the three texts, the mark and the word list.</summary>
    public static readonly IReadOnlyList<string> Columns =
        [NamesColumn, DescriptionsColumn, PropertiesColumn, MarkColumn, WordListColumn];

    /// <summary>T18 (task document §2.11): the listing's stored bytes.</summary>
    public const string StoredBytesColumn = "StoredBytes";

    /// <summary>T18 (task document §2.11): the listing's stored parts.</summary>
    public const string StoredPartsColumn = "StoredParts";

    /// <summary>T18 (task document §2.11): the listing version the two sizes were made for.</summary>
    public const string StoredSizeVersionColumn = "StoredSizeVersion";

    /// <summary>T18 (task document §2.13): the three columns T18 adds to the listing row.</summary>
    public static readonly IReadOnlyList<string> SizeColumns =
        [StoredBytesColumn, StoredPartsColumn, StoredSizeVersionColumn];

    /// <summary>
    /// The columns the refill pass writes without moving <c>UpdatedAt</c>: T11's five and T18's
    /// three. The restore test's check leaves them out of a listing's hash (task document §2.13).
    /// </summary>
    public static readonly IReadOnlyList<string> RefilledColumns = [.. Columns, .. SizeColumns];

    // ---- The fold table (§5.1) -------------------------------------------------------------

    /// <summary>
    /// The 172 letters of the fold table, in code-point order: the 161 letters of
    /// U+00C0 to U+017F that Unicode decomposes into one of the 26 letters and accent
    /// marks, and the eleven letters with a stroke and the dotless i.
    /// </summary>
    public const string FoldLetters =
        "ÀÁÂÃÄÅÇÈÉÊËÌÍÎÏÑÒÓÔÕÖØÙÚÛÜÝàáâãäåçèéêëìíîïñòóôõöøùúûüýÿ"
        + "ĀāĂăĄąĆćĈĉĊċČčĎďĐđĒēĔĕĖėĘęĚěĜĝĞğĠġĢģĤĥĦħĨĩĪīĬĭĮįİıĴĵĶķĹĺĻļĽľŁłŃńŅņŇňŌōŎŏŐőŔŕŖŗŘřŚśŜŝŞşŠšŢţŤťŦŧŨũŪūŬŭŮůŰűŲųŴŵŶŷŸŹźŻżŽž";

    /// <summary>The plain letter of each of <see cref="FoldLetters"/>, at the same place.</summary>
    public const string FoldPlain =
        "AAAAAACEEEEIIIINOOOOOOUUUUYaaaaaaceeeeiiiinoooooouuuuyy"
        + "AaAaAaCcCcCcCcDdDdEeEeEeEeEeGgGgGgGgHhHhIiIiIiIiIiJjKkLlLlLlLlNnNnNnOoOoOoRrRrRrSsSsSsSsTtTtTtUuUuUuUuUuUuWwYyYZzZzZz";

    /// <summary>The first of the 112 accent marks that stand as characters of their own.</summary>
    public const char FirstAccentMark = '̀';

    /// <summary>The last of the 112 accent marks.</summary>
    public const char LastAccentMark = 'ͯ';

    /// <summary>The 112 accent marks, U+0300 to U+036F, which the fold removes.</summary>
    public static readonly string AccentMarks =
        string.Concat(Enumerable.Range(FirstAccentMark, LastAccentMark - FirstAccentMark + 1).Select(c => (char)c));

    private static readonly IReadOnlyDictionary<char, char> FoldMap =
        FoldLetters.Zip(FoldPlain).ToDictionary(p => p.First, p => p.Second);

    /// <summary>
    /// Step 1 of §5.1: each letter of the fold table replaced by its plain letter, and
    /// each accent mark removed. Nothing else changes.
    /// </summary>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var folded = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= FirstAccentMark and <= LastAccentMark)
                continue;
            folded.Append(FoldMap.TryGetValue(c, out var plain) ? plain : c);
        }

        return folded.ToString();
    }

    /// <summary>
    /// What <b>clean</b> gives in the database (§9.2), made by the engine: the fold,
    /// then every run of characters that are not <c>A-Z</c>, <c>a-z</c> or <c>0-9</c>
    /// replaced by one space. The case is kept. T11-52 compares the two.
    /// </summary>
    public static string Clean(string text)
    {
        var folded = Fold(text);
        var cleaned = new StringBuilder(folded.Length);
        var inSeparator = false;
        foreach (var c in folded)
        {
            if (IsWordCharacter(c))
            {
                cleaned.Append(c);
                inSeparator = false;
            }
            else if (!inSeparator)
            {
                cleaned.Append(' ');
                inSeparator = true;
            }
        }

        return cleaned.ToString();
    }

    /// <summary>
    /// The engine's cut (§5.1): the fold, then each run of the 26 letters and the ten
    /// digits is a word, made small; every other character is a separator. The words
    /// are in the order typed, a repeat kept.
    /// </summary>
    public static IReadOnlyList<string> Words(string text)
        => Clean(text)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant())
            .ToList();

    /// <summary>One of <c>A-Z</c>, <c>a-z</c> or <c>0-9</c>, and no other character.</summary>
    public static bool IsWordCharacter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';

    // ---- The SQL (§9.2, §9.6) --------------------------------------------------------------

    /// <summary>The <c>from</c> text of <c>translate</c>: the 172 letters, then the 112 accent marks.</summary>
    public static readonly string TranslateFrom = FoldLetters + AccentMarks;

    /// <summary><b>clean(x)</b> of §9.2, around the SQL expression <paramref name="x"/>.</summary>
    public static string CleanSql(string x)
        => $"regexp_replace(translate({x}, '{TranslateFrom}', '{FoldPlain}'), '[^A-Za-z0-9]+', ' ', 'g')";

    /// <summary>The word list's expression (§9.2): the four texts, each with the weight of its column.</summary>
    public static readonly string WordListExpression =
        $"setweight(to_tsvector('english'::regconfig, {CleanSql($"coalesce(\"{NamesColumn}\", '')")}), 'A') || "
        + $"setweight(to_tsvector('english'::regconfig, {CleanSql($"coalesce(\"{DescriptionsColumn}\", '')")}), 'B') || "
        + $"setweight(to_tsvector('english'::regconfig, {CleanSql($"coalesce(\"{PropertiesColumn}\", '')")}), 'C') || "
        + $"setweight(to_tsvector('english'::regconfig, {CleanSql("coalesce(\"Intent\", '')")}), 'D')";

    /// <summary>The statement that adds the word list (§9.2). Run twice, it changes nothing.</summary>
    public static readonly string AddWordListColumnSql =
        $"ALTER TABLE \"{Table}\" ADD COLUMN IF NOT EXISTS \"{WordListColumn}\" tsvector "
        + $"GENERATED ALWAYS AS ({WordListExpression}) STORED";

    /// <summary>
    /// Section 4, rules 1 and 2, as fixed text: not removed, and Active (stored as 0,
    /// <see cref="ListingStatus.Active"/>). Indexes 1 to 6 hold only such rows.
    /// </summary>
    public const string ActiveCondition = "\"DeletedAt\" IS NULL AND \"Status\" = 0";

    /// <summary>A stale row (§9.4), in the one form that index 7 serves.</summary>
    public const string StaleCondition = "\"SearchTextVersion\" IS DISTINCT FROM \"Version\"";

    /// <summary>
    /// T18 (task document §2.11): a listing whose stored sizes are missing or older than its
    /// version, in the one form its stale-rows index serves.
    /// </summary>
    public const string SizeStaleCondition = "\"StoredSizeVersion\" IS DISTINCT FROM \"Version\"";

    /// <summary>T18: the refill pass's rows: stale for the texts, or for the sizes.</summary>
    public const string RefillCondition = "(" + StaleCondition + " OR " + SizeStaleCondition + ")";

    /// <summary>T18 (task document §2.13): the sizes' stale rows, beside index 7, for the refill pass.</summary>
    public const string SizeStaleIndex = "IX_Artifacts_Size_Stale";

    /// <summary>T18: the sizes' stale-rows index, raw SQL on PostgreSQL only, made as index 7 is.</summary>
    public static readonly string CreateSizeStaleIndexSql =
        $"CREATE INDEX IF NOT EXISTS \"{SizeStaleIndex}\" ON \"{Table}\" (\"Id\") WHERE {SizeStaleCondition}";

    /// <summary>
    /// T18's raw SQL on PostgreSQL: the sizes' stale-rows index. Run by T18's migration and by
    /// the start-up schema after <see cref="PostgresStatements"/>. Safe to run twice.
    /// </summary>
    public static readonly IReadOnlyList<string> PostgresSizeStatements = [CreateSizeStaleIndexSql];

    /// <summary>The undoing of <see cref="PostgresSizeStatements"/>, for T18's migration's <c>Down</c>.</summary>
    public static readonly IReadOnlyList<string> PostgresSizeUndoStatements = [$"DROP INDEX IF EXISTS \"{SizeStaleIndex}\""];

    /// <summary>Index 1: the word index.</summary>
    public const string WordsIndex = "IX_Artifacts_Search_Words";

    /// <summary>Index 2: newest first. In the model.</summary>
    public const string NewestIndex = "IX_Artifacts_Search_Newest";

    /// <summary>Index 3: state with category, newest first. In the model.</summary>
    public const string StateCategoryIndex = "IX_Artifacts_Search_State_Category";

    /// <summary>Index 4: ZIP, newest first. In the model.</summary>
    public const string ZipIndex = "IX_Artifacts_Search_Zip";

    /// <summary>Index 5: state and city, newest first.</summary>
    public const string CityIndex = "IX_Artifacts_Search_City";

    /// <summary>Index 6: the whole intent, newest first.</summary>
    public const string IntentIndex = "IX_Artifacts_Search_Intent";

    /// <summary>Index 7: the stale rows, for the refill pass.</summary>
    public const string StaleIndex = "IX_Artifacts_Search_Stale";

    /// <summary>Index 1 (§9.6), raw SQL on PostgreSQL only.</summary>
    public static readonly string CreateWordsIndexSql =
        $"CREATE INDEX IF NOT EXISTS \"{WordsIndex}\" ON \"{Table}\" USING gin (\"{WordListColumn}\") WHERE {ActiveCondition}";

    /// <summary>Index 5 (§9.6), raw SQL on PostgreSQL only.</summary>
    public static readonly string CreateCityIndexSql =
        $"CREATE INDEX IF NOT EXISTS \"{CityIndex}\" ON \"{Table}\" "
        + $"(\"LocationState\", lower(\"LocationCity\"), \"CreatedAt\" DESC, \"Id\" DESC) WHERE {ActiveCondition}";

    /// <summary>Index 6 (§9.6), raw SQL on PostgreSQL only.</summary>
    public static readonly string CreateIntentIndexSql =
        $"CREATE INDEX IF NOT EXISTS \"{IntentIndex}\" ON \"{Table}\" "
        + $"(lower(btrim(\"Intent\")), \"CreatedAt\" DESC, \"Id\" DESC) WHERE {ActiveCondition}";

    /// <summary>Index 7 (§9.6), raw SQL on PostgreSQL only.</summary>
    public static readonly string CreateStaleIndexSql =
        $"CREATE INDEX IF NOT EXISTS \"{StaleIndex}\" ON \"{Table}\" (\"Id\") WHERE {StaleCondition}";

    /// <summary>
    /// Part 2 of the migration (§12.1), in order: the word list, then indexes 1, 5, 6
    /// and 7. Each statement is safe to run twice. Run by the migration and by the
    /// start-up schema of a PostgreSQL test or development database (§12.2, rule 7).
    /// </summary>
    public static readonly IReadOnlyList<string> PostgresStatements =
        [AddWordListColumnSql, CreateWordsIndexSql, CreateCityIndexSql, CreateIntentIndexSql, CreateStaleIndexSql];

    // ---- The word list's statistics (T11f, spec §10.2 and §12.1) ----------------------------

    /// <summary>
    /// How many of the word list's most common words PostgreSQL's statistics keep, as the
    /// column's statistics target: it keeps ten times this many words, from a sample of 300
    /// times this many listings. Below the rarest word kept, PostgreSQL guesses a word's
    /// matches as half that word's share. At the default target (100) that guess was about
    /// 15,900 of 10 million listings for every rare word, far above the truth, and plans were
    /// made on it. Measured and chosen in T11f (spec §10.2): see the specification for the
    /// measurement, the memory one analysis of the table takes at this target, and why not more.
    /// </summary>
    public const int WordListStatisticsTarget = 1000;

    /// <summary>
    /// Sets <see cref="WordListStatisticsTarget"/> on the word list. It changes no row and no
    /// plan by itself: the next analysis of the table (the routine one, at any time, or a manual
    /// <c>ANALYZE "Artifacts"</c>) reads it. It takes a ShareUpdateExclusiveLock: it blocks no
    /// read or write, but can wait behind a running manual analysis or an anti-wraparound
    /// vacuum. Safe to run twice.
    /// </summary>
    public static readonly string SetWordListStatisticsSql =
        $"ALTER TABLE \"{Table}\" ALTER COLUMN \"{WordListColumn}\" SET STATISTICS {WordListStatisticsTarget}";

    /// <summary>The undoing of <see cref="SetWordListStatisticsSql"/>: back to the database's default target.</summary>
    public static readonly string ResetWordListStatisticsSql =
        $"ALTER TABLE \"{Table}\" ALTER COLUMN \"{WordListColumn}\" SET STATISTICS -1";

    /// <summary>
    /// What T11f's migration runs on PostgreSQL, and the start-up schema after
    /// <see cref="PostgresStatements"/>: the word list's statistics target.
    /// </summary>
    public static readonly IReadOnlyList<string> PostgresStatisticsStatements = [SetWordListStatisticsSql];

    /// <summary>
    /// The undoing of part 2, for the migration's <c>Down</c>: the four indexes, then the
    /// word list. The word list goes before the model's columns, because a stored
    /// generated column blocks dropping the columns it reads.
    /// </summary>
    public static readonly IReadOnlyList<string> PostgresUndoStatements =
    [
        $"DROP INDEX IF EXISTS \"{StaleIndex}\"",
        $"DROP INDEX IF EXISTS \"{IntentIndex}\"",
        $"DROP INDEX IF EXISTS \"{CityIndex}\"",
        $"DROP INDEX IF EXISTS \"{WordsIndex}\"",
        $"ALTER TABLE \"{Table}\" DROP COLUMN IF EXISTS \"{WordListColumn}\""
    ];

    /// <summary>
    /// One of the seven indexes and the condition it was made for (§13.7, rule 1). The
    /// condition names its values as the parameters <c>@word</c>, <c>@time</c>,
    /// <c>@state</c>, <c>@category</c>, <c>@zip</c>, <c>@city</c> and <c>@intent</c>.
    /// <paramref name="FirstColumn"/> is how the index's first column appears in a plan's
    /// condition; null for index 7, whose stale-row condition is its predicate and not a
    /// condition on its column.
    /// </summary>
    public sealed record IndexUse(int Number, string Name, string Condition, string? FirstColumn);

    /// <summary>The seven indexes (§9.6), each with the condition it serves (T11-42).</summary>
    public static readonly IReadOnlyList<IndexUse> Indexes =
    [
        new(1, WordsIndex, $"{ActiveCondition} AND \"{WordListColumn}\" @@ phraseto_tsquery('english', @word)", WordListColumn),
        new(2, NewestIndex, $"{ActiveCondition} AND \"CreatedAt\" < @time", "CreatedAt"),
        new(3, StateCategoryIndex, $"{ActiveCondition} AND \"LocationState\" = @state AND \"Category\" = @category", "LocationState"),
        new(4, ZipIndex, $"{ActiveCondition} AND \"LocationZip\" = @zip", "LocationZip"),
        new(5, CityIndex, $"{ActiveCondition} AND \"LocationState\" = @state AND lower(\"LocationCity\") = lower(@city)", "LocationState"),
        new(6, IntentIndex, $"{ActiveCondition} AND lower(btrim(\"Intent\")) = lower(@intent)", "lower(btrim"),
        new(7, StaleIndex, StaleCondition, null)
    ];
}

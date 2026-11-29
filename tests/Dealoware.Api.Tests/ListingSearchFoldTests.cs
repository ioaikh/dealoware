using System.Globalization;
using System.Text;
using Dealoware.Domain.Artifacts;
using Npgsql;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11-52 (spec §5.1, §9.2, §9.7): the fold. The table in the one class holds exactly the
/// letters Unicode decomposes into one of the 26 and accent marks, from U+00C0 to U+017F,
/// the eleven stroke letters, and the 112 accent marks (on both databases); and for every
/// character of the Basic Multilingual Plane, the engine's fold and the database's
/// <b>clean</b> give the same result (on PostgreSQL, which the job runs by this class's name).
/// </summary>
public class ListingSearchFoldTests
{
    private const string PostgresOnly = "Compares the engine's fold with PostgreSQL's translate and regexp_replace; DB_HOST is not set.";

    /// <summary>The letters with a stroke, and the dotless i, with their plain letters (spec §5.1).</summary>
    private static readonly Dictionary<char, char> StrokeLetters = new()
    {
        ['Ø'] = 'O', ['ø'] = 'o', ['Ł'] = 'L', ['ł'] = 'l', ['Đ'] = 'D', ['đ'] = 'd',
        ['Ħ'] = 'H', ['ħ'] = 'h', ['Ŧ'] = 'T', ['ŧ'] = 't', ['ı'] = 'i',
    };

    [Fact]
    public void T11_52_TheFoldTable_IsUnicodesDecompositionOfTheLettersAndTheStrokeLetters_AndTheAccentMarks()
    {
        // Each letter of U+00C0 to U+017F whose canonical decomposition is one of the 26
        // letters followed only by accent marks of U+0300 to U+036F.
        var decomposed = new Dictionary<char, char>();
        for (var c = 'À'; c <= 'ſ'; c++)
        {
            var d = c.ToString().Normalize(NormalizationForm.FormD);
            if (d.Length > 1 && char.IsAsciiLetter(d[0]) && d[1..].All(m => m is >= '̀' and <= 'ͯ'))
                decomposed[c] = d[0];
        }

        Assert.Equal(161, decomposed.Count);
        Assert.Empty(decomposed.Keys.Intersect(StrokeLetters.Keys));

        var expected = decomposed.Concat(StrokeLetters).ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(172, ListingSearchRules.FoldLetters.Length);
        Assert.Equal(172, ListingSearchRules.FoldPlain.Length);
        Assert.Equal(172, ListingSearchRules.FoldLetters.Distinct().Count());
        var table = ListingSearchRules.FoldLetters.Zip(ListingSearchRules.FoldPlain).ToDictionary(p => p.First, p => p.Second);
        Assert.Equal(expected.OrderBy(p => p.Key), table.OrderBy(p => p.Key));

        // A capital becomes a capital and a small letter a small one.
        Assert.All(table, p => Assert.Equal(char.IsUpper(p.Key), char.IsUpper(p.Value)));

        Assert.Equal(112, ListingSearchRules.AccentMarks.Length);
        Assert.Equal('̀', ListingSearchRules.AccentMarks[0]);
        Assert.Equal('ͯ', ListingSearchRules.AccentMarks[^1]);
        Assert.Equal(ListingSearchRules.FoldLetters + ListingSearchRules.AccentMarks, ListingSearchRules.TranslateFrom);
        Assert.Equal(284, ListingSearchRules.TranslateFrom.Length);

        // Letters standing for two plain letters, or none, are not in it (spec §5.10).
        foreach (var c in "ßæÆœŒþÞĸŀĿŉſ")
            Assert.DoesNotContain(c, ListingSearchRules.FoldLetters);
    }

    [Theory]
    [InlineData("Pokémon Café", "pokemon cafe")]
    [InlineData("Pokémon", "pokemon")]
    [InlineData("Smørrebrød", "smorrebrod")]
    [InlineData("ŁÓDŹ", "lodz")]
    [InlineData("Straße", "stra e")]
    [InlineData("LAMP Lamp lamp", "lamp lamp lamp")]
    [InlineData("bob@example.com", "bob example com")]
    [InlineData("Headphones with 3.5mm jack", "headphones with 3 5mm jack")]
    [InlineData("100% wool, hand_made", "100 wool hand made")]
    [InlineData("rock' OR 1=1 --", "rock or 1 1")]
    [InlineData("red\u0000lamp", "red lamp")]
    [InlineData("%", "")]
    [InlineData("!!!", "")]
    [InlineData("ß", "")]
    [InlineData("12E45ABC", "12e45abc")]
    [InlineData("lamp lamp", "lamp lamp")]
    [InlineData("東京 lamp 😀 red", "lamp red")]
    public void T11_52_TheEnginesCut_FoldsThenKeepsRunsOfLettersAndDigits_MadeSmall_InTheOrderTyped(string text, string words)
        => Assert.Equal(words.Split(' ', StringSplitOptions.RemoveEmptyEntries), ListingSearchRules.Words(text));

    [Fact]
    public void T11_52_TheEnginesClean_KeepsTheCase_AndMakesEachRunOfSeparatorsOneSpace()
    {
        Assert.Equal("Pokemon Cafe ", ListingSearchRules.Clean("Pokémon  Café!"));
        Assert.Equal(" a b ", ListingSearchRules.Clean("--á--b--"));
        Assert.Equal("", ListingSearchRules.Clean(""));
        Assert.Equal("e", ListingSearchRules.Fold("é"));
        Assert.Equal("Smorrebrod Straße", ListingSearchRules.Fold("Smørrebrød Straße"));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_52_ForEveryCharacter_TheEnginesFoldAndTheDatabasesClean_GiveTheSameResult()
    {
        // U+0001 to U+FFFF, but the halves of a pair.
        var characters = Enumerable.Range(1, 0xFFFF)
            .Where(c => c is < 0xD800 or > 0xDFFF)
            .Select(c => ((char)c).ToString())
            .ToArray();

        var database = await CleanInDatabaseAsync(characters);

        var differ = characters.Select((c, i) => (c, engine: ListingSearchRules.Clean(c), database: database[i]))
            .Where(r => r.engine != r.database)
            .Select(r => $"U+{(int)r.c[0]:X4}: engine '{r.engine}', database '{r.database}'")
            .Take(20)
            .ToList();
        Assert.True(differ.Count == 0, string.Join("; ", differ));
    }

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_52_ATextMixingFoldedLettersAccentMarksAndLettersNotInTheTable_IsCleanedAlike()
    {
        string[] texts =
        [
            "Pokémon Café, Pokémon & Smørrebrød",
            "Straße Ærø œuvre Þór ŀ ĸ ſ ı İ",
            "ŁÓDŹ — Ħal Ŧ, đ Đ ø",
            "東京 😀 lamp\u0000red", // U+0000 cannot reach PostgreSQL in a text; replaced below
            "à́ͯb cͰd",
            "  leading and trailing  ",
        ];
        texts[3] = texts[3].Replace('\u0000', '\u0001');

        var database = await CleanInDatabaseAsync(texts);

        for (var i = 0; i < texts.Length; i++)
            Assert.Equal(ListingSearchRules.Clean(texts[i]), database[i]);
    }

    /// <summary><b>clean(x)</b> of each text, as the database's expression computes it.</summary>
    private static async Task<string[]> CleanInDatabaseAsync(string[] texts)
    {
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var connectionString));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            $"SELECT {ListingSearchRules.CleanSql("u.t")} FROM unnest(@texts) WITH ORDINALITY AS u(t, n) ORDER BY u.n",
            connection);
        cmd.Parameters.AddWithValue("texts", texts);
        var cleaned = new List<string>(texts.Length);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            cleaned.Add(reader.GetString(0));
        Assert.Equal(texts.Length, cleaned.Count);
        return cleaned.ToArray();
    }
}

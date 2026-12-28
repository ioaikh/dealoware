using System.Diagnostics;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.FieldChecks;
using Dealoware.Application.Prohibited;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Prohibited;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-23, T23-24, T23-26, T23-29 and T23-36 (E1.6, task document 3.2, 3.7), without a host: what the
/// prohibited list finds in a text, which outcome counts, how long the largest listing takes, how
/// many words a hold keeps, how a hold's row is read, and what the hash of a released text covers.
/// The routes are in <see cref="ListingProhibitedListTests"/>.
/// </summary>
public class ProhibitedMatchTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static ProhibitedList ListOf(params (string Word, string Outcome)[] words)
        => new(words.Select(w => ProhibitedEntry.Term(w.Word, null, w.Outcome, At)).ToList());

    /// <summary>The starting rows, as a new database holds them.</summary>
    private static List<ProhibitedEntry> Start()
    {
        var categories = new Dictionary<Guid, ProhibitedEntry>();
        var rows = new List<ProhibitedEntry>();
        foreach (var row in ProhibitedListStart.Rows)
        {
            var entry = row.Kind == ProhibitedEntry.KindCategory
                ? categories[row.Id] = ProhibitedEntry.Category(row.Text, row.Outcome!, At)
                : ProhibitedEntry.Term(row.Text, row.CategoryId is { } id ? categories[id].Id : null, row.Outcome, At);
            rows.Add(entry);
        }

        return rows;
    }

    private static string[] WordsIn(ProhibitedList list, string text) => list.FindIn(text).Select(m => m.Entry.Text).ToArray();

    // ---- T23-23: matching ------------------------------------------------------------------------------

    [Theory]
    [InlineData("rifle", "Two RIFLES, as new", true)]
    [InlineData("rifle", "A Rifle.", true)]
    [InlineData("rifle", "a rifled barrel", false)]
    [InlineData("birth certificate", "birth certificates, framed", true)]
    [InlineData("birth certificate", "births certificate", false)]
    [InlineData("guns", "a gun", false)]
    [InlineData("guns", "guns", true)]
    [InlineData("box", "three boxes", true)]
    [InlineData("ghost gun", "Ghost-gun kit", true)]
    [InlineData("ghost gun", "ghost\n\tgun", true)]
    [InlineData("1:1 replica", "a 1:1 replica", true)]
    [InlineData("fake driver's license", "FAKE DRIVER\u2019S LICENSE", true)]
    [InlineData("cocaine", "\uFF23\uFF4F\uFF43\uFF41\uFF49\uFF4E\uFF45", true)]
    [InlineData("cocaine", "c\u0336o\u0336c\u0336a\u0336i\u0336n\u0336e\u0336", true)]
    [InlineData("cocaine", "coca\u00EFn\u00E9", true)]
    [InlineData("cocaine", "co\u200Bcaine", true)]
    [InlineData("cocaine", "co\u3164caine", true)]
    [InlineData("cocaine", "co\u115F\u1160caine", true)]
    [InlineData("cocaine", "co\uFFA0caine", true)]
    [InlineData("caf\u00E9 racer", "cafe racers", true)]
    [InlineData("xanax", "Xanax\u2122 bars", true)]
    [InlineData("adderall", "Adderall\u2122", true)]
    [InlineData("oxycontin", "OxyContin\u2120", true)]
    [InlineData("percocet", "Percocet\u00B9", true)]
    [InlineData("rifle", "Rifle\u00B2", true)]
    [InlineData("rifle", "rifle\u2460", true)]
    [InlineData("rifle", "rifle\u2776", true)] // a number in a filled circle
    [InlineData("rifle", "rifle\u2082", true)] // a lowered number
    [InlineData("xanax", "Xanax\U0001F16A bars", true)] // the raised MC sign
    [InlineData("vicodin", "Vicodin\u00AE", true)]
    [InlineData("xanax", "Xanaxtm", false)]
    [InlineData("1:1 replica", "a \u2460:\u2460 replica", true)]
    [InlineData("1:1 replica", "a \u2776:\u2776 replica", true)]
    [InlineData("fake driver's license", "fake driver\u02BCs license", true)]
    [InlineData("fake driver's license", "fake driver\uA78Cs license", true)]
    [InlineData("rifle", "the rifle\u02BCs case", true)]
    [InlineData("cocaine", "co\uFDD0caine", true)] // never characters
    [InlineData("cocaine", "co\uFDEFcaine", true)]
    [InlineData("cocaine", "co\uFFFEcaine", true)]
    [InlineData("cocaine", "co\uFFFFcaine", true)]
    [InlineData("cocaine", "co\U0001FFFEcaine", true)]
    [InlineData("cocaine", "co\U0010FFFFcaine", true)]
    public void T23_23_AWordMatches(string entry, string text, bool found)
        => Assert.Equal(found ? [entry] : [], WordsIn(ListOf((entry, ProhibitedOutcome.Block)), text));

    /// <summary>The first and the last of each group of characters that nobody sees.</summary>
    public static TheoryData<int> Unseen => new()
    {
        0x0000, 0x0001, 0x0008, 0x000E, 0x001F, 0x007F, 0x0080, 0x0084, 0x0086, 0x009F, 0x00AD, 0x034F, 0x061C,
        0x115F, 0x1160, 0x17B4, 0x17B5, 0x180B, 0x180F, 0x200B, 0x200F, 0x202E, 0x2060, 0x2065, 0x206F, 0x20E3, 0x3164,
        0xFE00, 0xFE0F, 0xFEFF, 0xFFA0, 0xFFF0, 0xFFF8, 0xFFF9, 0xE0000, 0xE0001, 0xE007F, 0xE0080, 0xE0100, 0xE01EF, 0xE0FFF
    };

    /// <summary>Such a character hides no word: not in a text, also one that is ASCII otherwise, and not in an entry.</summary>
    [Theory]
    [MemberData(nameof(Unseen))]
    public void T23_23_ACharacterNobodySees_HidesNoWord(int value)
    {
        var unseen = char.ConvertFromUtf32(value);
        var hidden = $"{unseen}co{unseen}{unseen}caine{unseen}";
        Assert.Equal(["cocaine"], WordsIn(ListOf(("cocaine", ProhibitedOutcome.Block)), $"Fresh {hidden}, 5 g"));
        Assert.Equal(["cocaine"], WordsIn(ListOf(("cocaine", ProhibitedOutcome.Block)), $"Fr\u00EAsh {hidden}, 5 g"));
        // What an entry stores; one with U+0000 is refused.
        Assert.Equal("cocaine", ProhibitedForm.WordsOf(hidden));

        var form = ProhibitedForm.Of($"Fr\u00EAsh {hidden}, 5 g");
        Assert.Equal("Fresh cocaine, 5 g", form);
        Assert.Equal(form, ProhibitedForm.Of(form));
    }

    /// <summary>A word in letters in filled circles or squares is that word, in a text and as an entry.</summary>
    [Theory]
    [InlineData(0x1F150)]
    [InlineData(0x1F170)]
    public void T23_23_LettersInFilledShapes_AreRead(int a)
    {
        var filled = string.Concat("COCAINE".Select(c => char.ConvertFromUtf32(a + c - 'A')));
        Assert.Equal(["cocaine"], WordsIn(ListOf(("cocaine", ProhibitedOutcome.Block)), $"Fresh {filled}, 5 g"));
        Assert.Equal("cocaine", ProhibitedEntry.Term(filled, null, ProhibitedOutcome.Block, At).Normalized);
        Assert.Equal("az", ProhibitedForm.WordsOf(char.ConvertFromUtf32(a) + char.ConvertFromUtf32(a + 25)));
    }

    /// <summary>What was made of a text stays so when it is made again: a stored entry and a text never drift apart.</summary>
    [Theory]
    [InlineData("Xanax\u2122 \u00BD, rifle\u2460 \u2776 Percocet\u00B9")]
    [InlineData("\u0149ight, driver\u02BCs, rifle\uA78Cs")] // the first is an apostrophe and a letter in one
    [InlineData("\U0001F150\U0001F171 \uFDFA \uFDFB \u33A5 \u337F")]
    public void T23_23_TheFormOfTheForm_IsItself(string text)
    {
        var form = ProhibitedForm.Of(text);
        Assert.Equal(form, ProhibitedForm.Of(form));
        Assert.Equal(ProhibitedForm.WordsOf(text), ProhibitedForm.WordsOf(ProhibitedForm.WordsOf(text)));
    }

    /// <summary>The character that becomes eighteen: the first ten of a text are read, and the words around any are.</summary>
    [Fact]
    public void T23_26_TheLongestLigature_DoesNotMakeATextLong()
    {
        const string one = "\uFDFA";
        var said = ProhibitedForm.WordsOf(one);
        Assert.Equal(4, said.Split(' ').Length);
        Assert.Equal(string.Join(' ', Enumerable.Repeat(said, 10)), ProhibitedForm.WordsOf(string.Join(' ', Enumerable.Repeat(one, 10))));

        var many = string.Concat(Enumerable.Repeat(one, 340_000));
        Assert.True(ProhibitedForm.Of(many).Length < 341_000);
        Assert.Equal(["rifle", "rifle"], WordsIn(ListOf(("rifle", ProhibitedOutcome.Hold)), $"rifle {many}rifle"));
    }

    /// <summary>A tab and a line break are seen: they end a word.</summary>
    [Theory]
    [InlineData("\t")]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public void T23_23_ATabAndALineBreak_StandBetweenWords(string between)
    {
        foreach (var first in new[] { "ghost", "gh\u00F6st", "gh\u0001ost" })
        {
            Assert.Equal(["ghost gun"], WordsIn(ListOf(("ghost gun", ProhibitedOutcome.Block)), $"A {first}{between}gun"));
            Assert.Equal("ghost gun", ProhibitedForm.WordsOf($"{first}{between}gun"));
        }
    }

    /// <summary>
    /// The starting rows are plain words: dropping unseen characters changed none of their stored
    /// forms, which migration 34 has written.
    /// </summary>
    [Fact]
    public void T23_23_TheStartingRowsForms_AreTheirWordsInLowerCase()
        => Assert.All(ProhibitedListStart.Rows, row =>
        {
            Assert.True(System.Text.Ascii.IsValid(row.Text) && !row.Text.Any(char.IsControl), row.Text);
            Assert.Equal(FieldTextMatcher.MatchingForm(row.Text), ProhibitedForm.WordsOf(row.Text));
        });

    /// <summary>Unseen characters between marks do not let a long run of marks through to the slow conversion.</summary>
    [Fact]
    public void T23_26_ALongRunOfMarks_CutByUnseenCharacters_IsStillShort()
    {
        // A spacing mark that is sorted in form KC and that the form does not drop.
        var marks = string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("\U0001D165\U0001D16D", 10)) + "\u0001", 2_000));
        var watch = Stopwatch.StartNew();
        var form = ProhibitedForm.Of("co" + marks + "caine");
        watch.Stop();
        Assert.True(form.Length < 200, $"{form.Length} characters are left");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
    }

    [Fact]
    public void AnEntryWithU0000_IsRefused()
    {
        Assert.Equal(ProhibitedListProblem.NulInText, ProhibitedListRules.ShapeProblem("term", "co\0caine", null, "block"));
        Assert.Equal(ProhibitedListProblem.NulInText, ProhibitedListRules.ShapeProblem("category", "\0", null, "block"));
        Assert.Null(ProhibitedListRules.ShapeProblem("term", "cocaine", null, "block"));
    }

    /// <summary>A Korean entry, composed or as separate letters, is one form with the same word in a text, also with a plural of the list's kind beside it.</summary>
    [Fact]
    public void T23_23_AKoreanEntry_MatchesTheSameWord_AndItsStoredFormIsTheTexts()
    {
        const string gun = "\uCD1D\uAE30";
        var letters = gun.Normalize(System.Text.NormalizationForm.FormD);
        Assert.NotEqual(gun, letters);
        foreach (var entry in new[] { gun, letters })
        {
            var row = ProhibitedEntry.Term(entry, null, ProhibitedOutcome.Hold, At);
            Assert.Equal(ProhibitedForm.WordsOf(gun), row.Normalized);
            foreach (var text in new[] { gun, letters })
                Assert.Single(new ProhibitedList([row]).FindIn($"A {text}, new"));
        }
    }

    /// <summary>The words left out on purpose, over the starting list: honest listings pass, and the ones it is for do not.</summary>
    [Theory]
    [InlineData("glue gun")]
    [InlineData("heat gun")]
    [InlineData("string trimmer for weeds")]
    [InlineData("limited slip LSD")]
    [InlineData("passport holder")]
    [InlineData("surge suppressor")]
    [InlineData("Weapons")]
    [InlineData("glue guns", "guns")]
    [InlineData("rifle case", "rifle")]
    [InlineData("two assault rifles", "assault rifle", "rifle")]
    public void T23_23_TheStartingList_OnHonestTexts(string text, params string[] found)
        => Assert.Equal(found, WordsIn(new ProhibitedList(Start()), text));

    /// <summary>The longest text of combining marks, and one with U+FFFE, are read in the usual time.</summary>
    [Fact]
    public void T23_23_MarksWithoutEnd_AndNoncharacters_AreRead()
    {
        var list = ListOf(("cocaine", ProhibitedOutcome.Block));
        var marks = "cocaine" + new string('\u0300', 2_044) + new string('\u0316', 2_045);
        Assert.Equal(4_096, marks.Length);
        var time = Stopwatch.StartNew();
        Assert.Single(list.FindIn(marks));
        Assert.Single(list.FindIn("co\uFFFEcaine"));
        Assert.Single(list.FindIn("\uD800 cocaine"));
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(1), $"{time.Elapsed}");
    }

    /// <summary>Every match with its place in the text's form, overlapping ones and repeats too.</summary>
    [Fact]
    public void T23_23_EveryMatch_IsGiven_WithItsPlace()
    {
        const string text = "Rifle and assault rifles";
        var found = ListOf(("rifle", ProhibitedOutcome.Hold), ("assault rifle", ProhibitedOutcome.Block)).FindIn(text);
        Assert.Equal(
            [("rifle", "Rifle"), ("assault rifle", "assault rifles"), ("rifle", "rifles")],
            found.Select(m => (m.Entry.Text, text.Substring(m.Start, m.Length))));
    }

    // ---- T23-24: which outcome --------------------------------------------------------------------------

    [Fact]
    public async Task T23_24_ABlockWinsOverAHold_AndATermsOwnOutcomeOverItsCategorys()
    {
        var category = ProhibitedEntry.Category("Kept things", ProhibitedOutcome.Block, At);
        var own = ProhibitedEntry.Term("alpha", category.Id, ProhibitedOutcome.Hold, At);
        var its = ProhibitedEntry.Term("beta", category.Id, null, At);
        var check = CheckOf([category, own, its]);

        var held = await check.CheckAsync([Text("an alpha")], default);
        Assert.False(held.IsRefused);
        Assert.Equal([ListingDoubt.OfWord(FieldKinds.Description, own.Id, "alpha")], held.Doubts.Entries);

        // A hold beside a block is not told: the write is refused.
        var refused = await check.CheckAsync([Text("an alpha"), Text("two betas", "Entities[1]: Description")], default);
        Assert.Equal(["Entities[1]: Description cannot contain \"beta\" (Kept things)."], refused.Messages);
        Assert.True(refused.Doubts.IsEmpty);

        // The category's outcome changed: its terms without one of their own follow.
        category.Change("Kept things", null, ProhibitedOutcome.Hold, At);
        Assert.False((await check.CheckAsync([Text("a beta")], default)).IsRefused);
        // A term without a category is told without one.
        Assert.Equal("Name cannot contain \"gamma\".", Assert.Single((await CheckOf([ProhibitedEntry.Term("gamma", null, ProhibitedOutcome.Block, At)])
            .CheckAsync([Text("gamma", "Name")], default)).Messages));
    }

    // ---- T23-26: the time -------------------------------------------------------------------------------

    /// <summary>A listing with every field at its longest, up to the largest body, against 1,000 rows: under 100 milliseconds, the list made ready included.</summary>
    [Theory]
    [InlineData("rifle barrel of a lamp ")]
    [InlineData("\u00E9tag\u00E8re en ch\u00EAne \uCD1D\uAE30 ")]
    public async Task T23_26_TheLargestListing_AgainstTheFullList_IsCheckedInTime(string words)
    {
        var rows = Enumerable.Range(0, ProhibitedListRules.MaxLive - 1)
            .Select(i => ProhibitedEntry.Term($"rifle barrel of word{i}", null, ProhibitedOutcome.Hold, At))
            .Append(ProhibitedEntry.Term("last word", null, ProhibitedOutcome.Block, At))
            .ToList();
        var check = CheckOf(rows);
        var bytes = System.Text.Encoding.UTF8.GetByteCount(words);
        var long4096 = string.Concat(Enumerable.Repeat(words, 4_096 / words.Length));
        var count = 1_048_576 / (bytes * (4_096 / words.Length));
        var texts = Enumerable.Range(0, count).Select(_ => Text(long4096)).Append(Text("the last word")).ToList();

        // The best of twenty: the first rounds run code the compiler has not yet finished with, and
        // the machine runs other things too.
        var best = TimeSpan.MaxValue;
        for (var i = 0; i < 20; i++)
        {
            var time = Stopwatch.StartNew();
            Assert.True((await check.CheckAsync(texts, default)).IsRefused);
            best = time.Elapsed < best ? time.Elapsed : best;
        }

        Assert.True(best < Limit, $"{best.TotalMilliseconds} ms for {count} texts");
    }

    /// <summary>The document's limit, for the build that runs; a debug build is several times slower.</summary>
#if DEBUG
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
#else
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);
#endif

    // ---- T23-36: how many words -------------------------------------------------------------------------

    [Fact]
    public async Task T23_36_FiftyWords_InTheOrderOfTheFields_OneForEachKind_AndTheRestCounted()
    {
        var rows = Enumerable.Range(0, 60).Select(i => ProhibitedEntry.Term($"word{i}", null, ProhibitedOutcome.Hold, At)).ToList();
        var all = string.Join(", ", rows.Select(r => r.Text));
        var check = CheckOf(rows);

        // Three times in one field, and in two fields of one kind: one entry.
        var few = await check.CheckAsync([Text("word1 word1 word1s"), Text("word1", "Entities[0].Facts[0]"), new CheckedText(FieldKinds.Intent, "Intent", "word1")], default);
        Assert.Equal([(FieldKinds.Description, "word1"), (FieldKinds.Intent, "word1")], few.Doubts.Entries.Select(e => (e.Field, e.Word!)));
        Assert.Equal(0, few.Doubts.LeftOut);

        var many = await check.CheckAsync([new CheckedText(FieldKinds.Subject, "Name", "word59"), Text(all)], default);
        Assert.Equal(["word59", .. Enumerable.Range(0, 49).Select(i => $"word{i}")], many.Doubts.Entries.Select(e => e.Word!));
        Assert.Equal(11, many.Doubts.LeftOut);

        // The field check's doubt comes on top of the fifty.
        var with = many.Doubts.With(new ListingDoubt(ListingHold.SourceFieldCheck, FieldKinds.Subject, FieldCheckReasons.NotListed));
        Assert.Equal((51, 11), (with.Entries.Count, with.LeftOut));

        // A word that blocks refuses, wherever it stands; ten lines at most.
        rows.Add(ProhibitedEntry.Term("blocked", null, ProhibitedOutcome.Block, At));
        var refused = await check.CheckAsync([Text(all + " blocked blocked"), .. Enumerable.Range(0, 12).Select(i => Text("blocked", $"Facts[{i}]"))], default);
        Assert.Equal(10, refused.Messages.Length);
        Assert.Equal("Entities[0]: Description cannot contain \"blocked\".", refused.Messages[0]);
        Assert.Equal("Facts[0] cannot contain \"blocked\".", refused.Messages[1]);
    }

    // ---- T23-29: how a hold's row is read ----------------------------------------------------------------

    private static readonly ListingDoubt Unsure = new(ListingHold.SourceFieldCheck, FieldKinds.Subject, FieldCheckReasons.NotListed);
    private static readonly ListingDoubt Word = ListingDoubt.OfWord(FieldKinds.Description, Guid.NewGuid(), "rifle");

    /// <summary>A row as the database can hold it: any three columns beside any findings.</summary>
    private static ListingHold Row(string? findings, ListingDoubt columns)
    {
        var hold = ListingHold.Open(Guid.NewGuid(), ListingHoldFindings.Of(columns), At);
        typeof(ListingHold).GetProperty(nameof(ListingHold.Findings))!.SetValue(hold, findings);
        return hold;
    }

    private static void SetColumns(ListingHold hold, ListingDoubt doubt)
    {
        typeof(ListingHold).GetProperty(nameof(ListingHold.Source))!.SetValue(hold, doubt.Source);
        typeof(ListingHold).GetProperty(nameof(ListingHold.Field))!.SetValue(hold, doubt.Field);
        typeof(ListingHold).GetProperty(nameof(ListingHold.Reason))!.SetValue(hold, doubt.Reason);
    }

    [Fact]
    public void T23_29_ARowFromBeforeT23_IsOneEntry_AndOneRenewedByThatRelease_IsOneMore()
    {
        var old = Row(null, Unsure);
        Assert.Equal([Unsure], old.ReadFindings().Entries);
        Assert.False(old.IsTold(ListingStatus.Paused));
        Assert.True(old.IsTold(ListingStatus.Held));
        // A text that cannot be read is no reason to lose the hold.
        Assert.Equal([Unsure], Row("{", Unsure).ReadFindings().Entries);

        var hold = ListingHold.Open(Guid.NewGuid(), new ListingHoldFindings([Word, Unsure], 3), At);
        Assert.Equal((ListingHold.SourceProhibitedList, FieldKinds.Description, ListingDoubt.ListedWord), (hold.Source, hold.Field, hold.Reason));
        Assert.True(hold.IsTold(ListingStatus.Paused));
        var findings = hold.ReadFindings();
        Assert.Equal([Word, Unsure], findings.Entries);
        Assert.Equal(3, findings.LeftOut);
        Assert.Equal([ListingHold.SourceProhibitedList, ListingHold.SourceFieldCheck], findings.Sources);

        // The release before T23 writes the three columns only.
        var renewed = Unsure with { Field = FieldKinds.Location };
        SetColumns(hold, renewed);
        Assert.Equal([renewed, .. findings.Entries], hold.ReadFindings().Entries);
        Assert.True(hold.IsTold(ListingStatus.Paused));
    }

    [Fact]
    public void T23_29_AHoldWithoutADoubt_StaysOpen_AndKeepsItsLastColumns()
    {
        var hold = ListingHold.Open(Guid.NewGuid(), new ListingHoldFindings([Word], 9), At);
        hold.SetFindings(ListingHoldFindings.None, told: true, At.AddMinutes(1));
        Assert.True(hold.ReadFindings().IsEmpty);
        Assert.Equal(0, hold.ReadFindings().LeftOut);
        Assert.Equal((ListingHold.SourceProhibitedList, ListingDoubt.ListedWord, null), (hold.Source, hold.Reason, hold.EndedAt));
        Assert.True(hold.IsTold(ListingStatus.Paused));

        // Renewed by the release before T23 after that: one entry again.
        SetColumns(hold, Unsure);
        Assert.Equal([Unsure], hold.ReadFindings().Entries);
        Assert.Throws<ArgumentException>(() => ListingHold.Open(Guid.NewGuid(), ListingHoldFindings.None, At));
    }

    // ---- What the hash of a released text covers (3.2) -----------------------------------------------------

    private static string Hash(string json)
        => ListingTextHash.Of(Dealoware.Application.Artifacts.Mapping.ArtifactMapper.ToContent(JsonSerializer.Deserialize<CreateArtifactRequest>(json)!));

    private const string Listing = """
        {"entities":[{"name":"Lamp","description":"Oak","properties":[{"name":"color","type":"string","value":"green"},{"name":"size","type":"string","value":"big"}],"facts":["one","two"]},{"name":"Shade","description":"Linen"}],
         "intent":"sell","values":[{"amount":5,"currency":"USD"},{"amount":6,"currency":"EUR"}],"locations":["by the mill","by the river"],"location":{"city":"Austin","state":"TX","zip":"78701"},"kind":"single"}
        """;

    /// <summary>What is no text, how a text is written, and the order the database does not keep, change nothing.</summary>
    [Theory]
    [InlineData("\"amount\":5", "\"amount\":7")]
    [InlineData("\"single\"", "\"repeatable\"")]
    [InlineData("\"78701\"", "\"78702\"")]
    [InlineData("\"Lamp\"", "\" LAMP. \"")]
    [InlineData("{\"amount\":5,\"currency\":\"USD\"},{\"amount\":6,\"currency\":\"EUR\"}", "{\"amount\":6,\"currency\":\"EUR\"},{\"amount\":5,\"currency\":\"USD\"}")]
    [InlineData("{\"name\":\"color\",\"type\":\"string\",\"value\":\"green\"},{\"name\":\"size\",\"type\":\"string\",\"value\":\"big\"}", "{\"name\":\"size\",\"type\":\"string\",\"value\":\"big\"},{\"name\":\"color\",\"type\":\"string\",\"value\":\"green\"}")]
    [InlineData(
        "{\"name\":\"Lamp\",\"description\":\"Oak\",\"properties\":[{\"name\":\"color\",\"type\":\"string\",\"value\":\"green\"},{\"name\":\"size\",\"type\":\"string\",\"value\":\"big\"}],\"facts\":[\"one\",\"two\"]},{\"name\":\"Shade\",\"description\":\"Linen\"}",
        "{\"name\":\"Shade\",\"description\":\"Linen\"},{\"name\":\"Lamp\",\"description\":\"Oak\",\"properties\":[{\"name\":\"size\",\"type\":\"string\",\"value\":\"big\"},{\"name\":\"color\",\"type\":\"string\",\"value\":\"green\"}],\"facts\":[\"one\",\"two\"]}")]
    public void T23_25_TheHash_StaysWithTheText(string was, string now)
    {
        Assert.Contains(was, Listing, StringComparison.Ordinal);
        Assert.Equal(ListingHold.ReleasedTextHashLength, Hash(Listing).Length);
        Assert.Equal(Hash(Listing), Hash(Listing.Replace(was, now, StringComparison.Ordinal)));
    }

    /// <summary>Any word changed, added, taken away or moved to another field gives another hash.</summary>
    [Theory]
    [InlineData("\"Lamp\"", "\"Lamps\"")]
    [InlineData("\"name\":\"Lamp\",\"description\":\"Oak\"", "\"name\":\"Oak\",\"description\":\"Lamp\"")]
    [InlineData("\"name\":\"Lamp\",\"description\":\"Oak\"", "\"name\":\"Lamp Oak\",\"description\":\"\"")]
    [InlineData("\"name\":\"color\",\"type\":\"string\",\"value\":\"green\"", "\"name\":\"green\",\"type\":\"string\",\"value\":\"color\"")]
    [InlineData("[\"one\",\"two\"]", "[\"two\",\"one\"]")]
    [InlineData("[\"one\",\"two\"]", "[\"one two\"]")]
    [InlineData("\"by the mill\",\"by the river\"", "\"by the river\",\"by the mill\"")]
    [InlineData("\"Austin\"", "\"Dallas\"")]
    [InlineData("\"sell\"", "\"rent out\"")]
    [InlineData("\"EUR\"", "\"GBP\"")]
    [InlineData("\"Linen\"", "\"Linen\",\"facts\":[\"three\"]")]
    public void T23_25_TheHash_ChangesWithAnyWordAndItsField(string was, string now)
    {
        Assert.Contains(was, Listing, StringComparison.Ordinal);
        Assert.NotEqual(Hash(Listing), Hash(Listing.Replace(was, now, StringComparison.Ordinal)));
    }

    // ---- Support ------------------------------------------------------------------------------------------

    private static CheckedText Text(string text, string field = "Entities[0]: Description") => new(FieldKinds.Description, field, text);

    private static ProhibitedListCheck CheckOf(IReadOnlyList<ProhibitedEntry> rows)
        => new(new Rows(rows), new NoHolds(), NullLogger<ProhibitedListCheck>.Instance);

    private sealed class Rows(IReadOnlyList<ProhibitedEntry> rows) : IProhibitedListRepository
    {
        public Task<IReadOnlyList<ProhibitedEntry>> GetLiveAsync(CancellationToken cancellationToken = default) => Task.FromResult(rows);
    }

    /// <summary>These tests check no stored listing.</summary>
    private sealed class NoHolds : IListingHoldRepository
    {
        public Task<ListingHold?> GetOpenAsync(Guid artifactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, ListingHold>> GetOpenOfAsync(IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<ListingHold?> GetNewestReleasedAsync(Guid artifactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void Add(ListingHold hold) => throw new NotSupportedException();

        public Task<int> EndAtRemovalAsync(Guid artifactId, DateTimeOffset now, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

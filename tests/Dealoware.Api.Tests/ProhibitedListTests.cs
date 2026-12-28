using System.Text;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Prohibited;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23a (E1.6, A5, task document 3.2, 3.7, 3.11, Appendix A), with no database: the form in which a
/// text and an entry are compared, one for both sides; the rules of the list; and T23-62's starting
/// rows, word by word with their outcomes. The rows in the two databases are
/// <see cref="PhotosAndProhibitedListMigrationTests"/>'.
/// </summary>
public class ProhibitedListTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    // ---- The form --------------------------------------------------------------------------------

    /// <summary>"Gun" and "sale" in Korean, each syllable as one character.</summary>
    private const string KoreanEntry = "\uCD1D\uAE30 \uD310\uB9E4";

    [Theory]
    [InlineData("Ghost GUN", "ghost gun")]
    [InlineData("\uFF47\uFF48\uFF4F\uFF53\uFF54 \uFF47\uFF55\uFF4E", "ghost gun")] // full width
    [InlineData("ghost-gun", "ghost gun")]
    [InlineData("  ghost /\t gun! ", "ghost gun")]
    [InlineData("gh\u00F6st g\u00FAn", "ghost gun")] // accents
    [InlineData("gho\u0308st gu\u0301n", "ghost gun")] // the same as separate marks
    [InlineData("g\u0336h\u0336o\u0336s\u0336t\u0336 g\u0336u\u0336n\u0336", "ghost gun")] // struck through
    [InlineData("gh\u20DDost gun", "ghost gun")] // an enclosing mark
    [InlineData("gh\u200Bost g\u00ADun", "ghost gun")] // a zero-width space, a soft hyphen
    [InlineData("gh\u3164ost g\u115Fu\u1160n\uFFA0", "ghost gun")] // the four Hangul fillers
    [InlineData("gh\uFFFEost gun", "ghost gun")] // no character of any text
    [InlineData("1:1 Replica", "1 1 replica")]
    [InlineData("\u0661:\uFF11 replica", "1 1 replica")] // digits of other scripts
    [InlineData("\u3164 !", "")]
    public void TheForm_HidesNothing(string text, string words)
    {
        Assert.Equal(words, ProhibitedForm.WordsOf(text));
        // The form of the form is itself, in T61's matching form too: an entry can go through T61's matcher.
        Assert.Equal(words, ProhibitedForm.WordsOf(words));
        Assert.Equal(words, FieldTextMatcher.MatchingForm(words));
    }

    [Fact]
    public void TheForm_TakesAVeryLongRunOfMarks_AndABrokenCharacter()
    {
        Assert.Equal("stolen", ProhibitedForm.WordsOf("st" + new string('\u0301', 100_000) + "olen"));
        Assert.Equal("stolen a b", ProhibitedForm.WordsOf("stolen a\uD800b"));
    }

    [Fact]
    public void AKoreanWord_IsFoundInBothItsForms_ByT61sMatcher_WithOneFormOnBothSides()
    {
        var letters = KoreanEntry.Normalize(NormalizationForm.FormD);
        Assert.NotEqual(KoreanEntry, letters);

        foreach (var written in new[] { KoreanEntry, letters })
        {
            var entry = ProhibitedEntry.Term(written, null, ProhibitedOutcome.Hold, At);
            Assert.Equal((written, KoreanEntry), (entry.Text, entry.Normalized));

            var matcher = new FieldTextMatcher([(FieldKinds.Every, FieldTermLists.Refuse, entry.Normalized)]);
            foreach (var word in new[] { KoreanEntry, letters, KoreanEntry.Insert(1, "\u200B"), letters.Insert(1, "\u200B"), KoreanEntry.Replace(' ', '-') })
            {
                var found = matcher.FindInForm(FieldKinds.Description, ProhibitedForm.Of($"\uC624\uB298 {word}, 100"));
                Assert.Equal((FieldAnswer.Deny, KoreanEntry), (found.Answer, found.Word));
            }

            // Another word that begins with the same syllable is not it.
            Assert.Equal(FieldAnswer.NotSure, matcher.FindInForm(FieldKinds.Description, ProhibitedForm.Of("\uCD1D\uAE30\uD310 \uB9E4")).Answer);
        }
    }

    [Fact]
    public void EveryStartingWord_IsFoundByT61sMatcher_InAnyOfItsDisguises_AndOnlyAsWholeWords()
    {
        foreach (var row in ProhibitedListStart.Rows.Where(r => r.Kind == ProhibitedEntry.KindTerm))
        {
            var form = ProhibitedForm.WordsOf(row.Text);
            var matcher = new FieldTextMatcher([(FieldKinds.Every, FieldTermLists.Refuse, form)]);
            FieldAnswer Answer(string text) => matcher.FindInForm(FieldKinds.Description, ProhibitedForm.Of(text)).Answer;

            Assert.Equal(FieldAnswer.Deny, Answer($"One {row.Text.ToUpperInvariant()}, cheap"));
            Assert.Equal(FieldAnswer.Deny, Answer(string.Concat(row.Text.Select(c => char.IsLetter(c) ? $"{c}\u0336" : c.ToString()))));
            Assert.Equal(FieldAnswer.NotSure, Answer($"x{row.Text}x"));
        }
    }

    // ---- The starting rows -----------------------------------------------------------------------

    [Fact]
    public void T23_62_TheStartingRows_AreTheApprovedOnes_ThePicturesCategory_AndTheAppendix_WithTheirOutcomes()
    {
        // The four approved kinds of things and the pictures of question 2: refused.
        Assert.Equal(
            [
                (ProhibitedListStart.StolenProperty, "Stolen property", "block"),
                (ProhibitedListStart.Weapons, "Weapons", "block"),
                (ProhibitedListStart.IdentityDocuments, "Another person's identity documents", "block"),
                (ProhibitedListStart.ControlledSubstances, "Controlled substances", "block"),
                (ProhibitedListStart.SexualGoryOrHatefulPictures, "Sexual, gory or hateful pictures", "block"),
            ],
            ProhibitedListStart.Rows.Where(r => r.Kind == ProhibitedEntry.KindCategory).Select(r => (r.Id, r.Text, r.Outcome!)).ToArray());

        AssertWords(ProhibitedListStart.StolenProperty, "stolen property, stolen goods", "serial number removed, vin removed, icloud locked");
        AssertWords(
            ProhibitedListStart.Weapons,
            "assault rifle, ghost gun, live grenade, pipe bomb, live ammunition, bump stock",
            "guns, firearm, handgun, pistol, revolver, rifle, shotgun, ammo, ammunition, silencer, grenade, explosives, switchblade, brass knuckles");
        AssertWords(
            ProhibitedListStart.IdentityDocuments,
            "fake id, fake passport, fake driver's license, passport for sale",
            "social security card, birth certificate, green card");
        AssertWords(
            ProhibitedListStart.ControlledSubstances,
            "cocaine, heroin, fentanyl, methamphetamine, crystal meth, mdma, magic mushrooms",
            "oxycodone, oxycontin, xanax, adderall, vicodin, percocet, ketamine, marijuana, cannabis, thc, meth, steroids, prescription pills, weed for sale");
        // The two approved words are two of these three.
        AssertWords(null, "", "stolen, counterfeit, 1:1 replica");
        AssertWords(ProhibitedListStart.SexualGoryOrHatefulPictures, "", "");

        Assert.Equal(61, ProhibitedListStart.Rows.Count);
        Assert.Equal(61, ProhibitedListStart.Rows.Select(r => r.Id).Distinct().Count());
        Assert.Equal(61, ProhibitedListStart.Rows.Select(r => (r.Kind, ProhibitedForm.WordsOf(r.Text))).Distinct().Count());
        Assert.All(ProhibitedListStart.Rows, r => Assert.Null(ProhibitedListRules.ShapeProblem(r.Kind, r.Text, r.CategoryId, r.Outcome)));
        // A term's block is its category's, so the operator changes it in one place.
        Assert.DoesNotContain(ProhibitedListStart.Rows, r => r.Kind == ProhibitedEntry.KindTerm && r.Outcome == ProhibitedOutcome.Block);
        Assert.Equal(TimeSpan.Zero, ProhibitedListStart.At.Offset);

        // Left out on purpose: honest listings use them.
        foreach (var honest in new[] { "gun", "weed", "lsd", "passport", "suppressor", "driver's license" })
            Assert.DoesNotContain(ProhibitedListStart.Rows, r => ProhibitedForm.WordsOf(r.Text) == ProhibitedForm.WordsOf(honest));
    }

    private static void AssertWords(Guid? category, string block, string hold)
    {
        static string[] Words(string words) => words.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var rows = ProhibitedListStart.Rows.Where(r => r.Kind == ProhibitedEntry.KindTerm && r.CategoryId == category).ToList();
        Assert.Equal(Words(block), rows.Where(r => r.Outcome is null).Select(r => r.Text));
        Assert.Equal(Words(hold), rows.Where(r => r.Outcome == ProhibitedOutcome.Hold).Select(r => r.Text));
    }

    // ---- The rules -------------------------------------------------------------------------------

    [Theory]
    [InlineData("phrase", "x", false, "hold", ProhibitedListProblem.UnknownKind)]
    [InlineData(null, "x", false, "hold", ProhibitedListProblem.UnknownKind)]
    [InlineData("term", null, false, "hold", ProhibitedListProblem.EmptyText)]
    [InlineData("term", "  ", false, "hold", ProhibitedListProblem.EmptyText)]
    [InlineData("term", "?! \u3164", false, "hold", ProhibitedListProblem.EmptyText)]
    [InlineData("term", "x", false, "refuse", ProhibitedListProblem.UnknownOutcome)]
    [InlineData("term", "x", true, "Hold", ProhibitedListProblem.UnknownOutcome)]
    [InlineData("term", "x", false, null, ProhibitedListProblem.NoOutcome)]
    [InlineData("term", "x", true, null, null)]
    [InlineData("term", "x", true, "block", null)]
    [InlineData("term", "x", false, "hold", null)]
    [InlineData("category", "x", false, null, ProhibitedListProblem.NoOutcome)]
    [InlineData("category", "x", true, "block", ProhibitedListProblem.CategoryInCategory)]
    [InlineData("category", "x", false, "hold", null)]
    public void ARowByItself_HasAKind_AText_AndAnOutcomeOfItsOwnOrItsCategorys(string? kind, string? text, bool inCategory, string? outcome, ProhibitedListProblem? problem)
        => Assert.Equal(problem, ProhibitedListRules.ShapeProblem(kind, text, inCategory ? Guid.NewGuid() : null, outcome));

    [Fact]
    public void AText_IsAtMost100Characters_AsWrittenAndInItsForm()
    {
        static ProhibitedListProblem? Of(string text) => ProhibitedListRules.ShapeProblem("term", text, null, "hold");
        Assert.Null(Of(new string('x', 100)));
        Assert.Null(Of("  " + new string('x', 100) + "  "));
        Assert.Equal(ProhibitedListProblem.LongText, Of(new string('x', 101)));
        // One character that is eighteen in the form: 100 of the column's cannot hold it.
        Assert.Equal(ProhibitedListProblem.LongText, Of(new string('\uFDFA', 20)));
    }

    [Fact]
    public void AnAdd_ASecondTimeTheSameWords_AnUnknownCategory_AndOver1000LiveRows_AreRefused()
    {
        var weapons = ProhibitedEntry.Category("Weapons", ProhibitedOutcome.Block, At);
        var rifle = ProhibitedEntry.Term("Rifle", weapons.Id, null, At);
        List<ProhibitedEntry> live = [weapons, rifle];
        ProhibitedListProblem? Add(string kind, string text, Guid? category = null, string? outcome = "hold")
            => ProhibitedListRules.ProblemOfAdd(live, kind, text, category, outcome);

        Assert.Equal(ProhibitedListProblem.Repeated, Add("term", "r\u0336ifle!"));
        Assert.Equal(ProhibitedListProblem.Repeated, Add("term", "rifle", weapons.Id, null));
        Assert.Equal(ProhibitedListProblem.Repeated, Add("category", "WEAPONS"));
        // A category and a term may have the same words.
        Assert.Null(Add("term", "weapons"));
        Assert.Null(Add("category", "rifle"));
        Assert.Equal(ProhibitedListProblem.UnknownCategory, Add("term", "pistol", Guid.NewGuid()));
        Assert.Equal(ProhibitedListProblem.UnknownCategory, Add("term", "pistol", rifle.Id));
        Assert.Equal(ProhibitedListProblem.NoOutcome, Add("term", "pistol", null, null));

        live.AddRange(Enumerable.Range(0, ProhibitedListRules.MaxLive - 3).Select(i => ProhibitedEntry.Term("word " + i, null, "hold", At)));
        Assert.Equal(999, live.Count);
        Assert.Null(Add("term", "the last one"));
        live.Add(ProhibitedEntry.Term("the last one", null, "hold", At));
        Assert.Equal(ProhibitedListProblem.ListFull, Add("term", "one more"));
        Assert.Equal(ProhibitedListProblem.ListFull, Add("category", "one more"));
        // A full list can still change.
        Assert.Null(ProhibitedListRules.ProblemOfChange(live, rifle, "rifles", null, "hold"));
    }

    [Fact]
    public void AChange_KeepsTheKind_MayKeepItsOwnWords_AndNotTakeAnothers()
    {
        var weapons = ProhibitedEntry.Category("Weapons", ProhibitedOutcome.Block, At);
        var rifle = ProhibitedEntry.Term("rifle", weapons.Id, null, At);
        var pistol = ProhibitedEntry.Term("pistol", null, "hold", At);
        ProhibitedEntry[] live = [weapons, rifle, pistol];

        Assert.Null(ProhibitedListRules.ProblemOfChange(live, rifle, "Rifle", null, "hold"));
        Assert.Equal(ProhibitedListProblem.Repeated, ProhibitedListRules.ProblemOfChange(live, rifle, "Pistol", weapons.Id, null));
        Assert.Equal(ProhibitedListProblem.NoOutcome, ProhibitedListRules.ProblemOfChange(live, weapons, "Weapons", null, null));
        Assert.Equal(ProhibitedListProblem.CategoryInCategory, ProhibitedListRules.ProblemOfChange(live, weapons, "Weapons", weapons.Id, "hold"));

        rifle.Change(" Long  rifle ", null, "block", At.AddDays(1));
        Assert.Equal(
            ("term", "Long  rifle", "long rifle", null, "block", At, At.AddDays(1), 1u),
            (rifle.Kind, rifle.Text, rifle.Normalized, rifle.CategoryId, rifle.Outcome, rifle.CreatedAt, rifle.UpdatedAt, rifle.Version));
        Assert.Throws<ArgumentException>(() => rifle.Change("rifle", null, null, At.AddDays(2)));
        Assert.Equal((At.AddDays(1), 1u), (rifle.UpdatedAt, rifle.Version));
        Assert.Throws<ArgumentException>(() => ProhibitedEntry.Category("Weapons", "none", At));
    }

    [Fact]
    public void ADelete_IsRefusedForACategoryWithWords_AndForTheThreeThePhotoCheckUses()
    {
        var weapons = ProhibitedEntry.Category("Weapons", ProhibitedOutcome.Block, At);
        var rifle = ProhibitedEntry.Term("rifle", weapons.Id, null, At);
        Assert.Equal(ProhibitedListProblem.CategoryHasWords, ProhibitedListRules.ProblemOfDelete([weapons, rifle], weapons));
        Assert.Null(ProhibitedListRules.ProblemOfDelete([weapons, rifle], rifle));
        Assert.Null(ProhibitedListRules.ProblemOfDelete([weapons], weapons));

        foreach (var row in ProhibitedListStart.Rows.Where(r => r.Kind == ProhibitedEntry.KindCategory))
        {
            var category = ProhibitedEntry.Category(row.Text, row.Outcome!, At);
            typeof(ProhibitedEntry).GetProperty(nameof(ProhibitedEntry.Id))!.SetValue(category, row.Id);
            ProhibitedListProblem? expected = row.Text is "Weapons" or "Controlled substances" or "Sexual, gory or hateful pictures"
                ? ProhibitedListProblem.CategoryOfThePhotoCheck
                : null;
            Assert.Equal(expected, ProhibitedListRules.ProblemOfDelete([category], category));
        }

        Assert.True(rifle.Delete(At.AddDays(1)));
        Assert.False(rifle.Delete(At.AddDays(2)));
        Assert.Equal((At.AddDays(1), At.AddDays(1), 1u), (rifle.DeletedAt, rifle.UpdatedAt, rifle.Version));
    }

    [Fact]
    public void AMatch_DoesWhatTheTermSays_OrElseItsCategory()
    {
        var weapons = ProhibitedEntry.Category("Weapons", ProhibitedOutcome.Block, At);
        Assert.Equal("block", ProhibitedListRules.OutcomeOf(ProhibitedEntry.Term("a", weapons.Id, null, At), weapons));
        Assert.Equal("hold", ProhibitedListRules.OutcomeOf(ProhibitedEntry.Term("a", weapons.Id, "hold", At), weapons));
        Assert.Equal("hold", ProhibitedListRules.OutcomeOf(ProhibitedEntry.Term("a", null, "hold", At), null));
        Assert.Throws<ArgumentException>(() => ProhibitedListRules.OutcomeOf(ProhibitedEntry.Term("a", weapons.Id, null, At), null));
        Assert.Throws<ArgumentException>(() => ProhibitedListRules.OutcomeOf(ProhibitedEntry.Term("a", null, "hold", At), weapons));
        Assert.Throws<ArgumentException>(() => ProhibitedListRules.OutcomeOf(weapons, null));
    }
}

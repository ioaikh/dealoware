using System.Diagnostics;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-08 (E1.8, task document 2.4, "Matching words"): the term lists' matching: whole words and
/// phrases, in any case, with any punctuation, in the checking form; an entry for one kind or for
/// all; accepted only when the whole text is an entry; a refused entry wins. The largest listing the
/// validator takes, against 1,000 entries, is read in one pass.
/// </summary>
public class FieldTextMatcherTests
{
    private const string Accept = FieldTermLists.Accept;
    private const string Refuse = FieldTermLists.Refuse;

    private static FieldFinding Find(string text, params (string Kind, string List, string Term)[] entries)
        => new FieldTextMatcher(entries).Find(FieldKinds.Description, text);

    [Theory]
    [InlineData("text me", "Please TEXT ME tonight")]
    [InlineData("text me", "text-me")]
    [InlineData("text me", "(text)   me!")]
    [InlineData("text me", "text\r\nme")]
    [InlineData("Text, Me.", "text me")]
    [InlineData("whatsapp", "On WhatsApp.")]
    [InlineData("whatsapp", "whats\u200Bapp")]
    [InlineData("whatsapp", "\uFF37hats\uFF21pp")]
    [InlineData("whatsapp", "WHATS\u00ADAPP")]
    [InlineData("whatsapp", "whats\uFFFEapp")]
    [InlineData("whats\uFFFEapp", "on whatsapp")]
    [InlineData("caf\u00E9", "the CAFE\u0301 on 5th")]
    [InlineData("\u00FCber", "\u00DCBER")]
    [InlineData("line 6", "a Line \u0666 amplifier")]
    [InlineData("the end", "this is the end")]
    [InlineData("the start", "the start of it")]
    public void T61_08_ARefusedEntry_AsWholeWordsAnywhere_IsADeny_WithTheEntry(string entry, string text)
    {
        var finding = Find(text, (FieldKinds.Every, Refuse, entry));
        Assert.Equal(FieldFinding.Deny(FieldCheckReasons.RefusedWord, FieldTextMatcher.MatchingForm(entry)), finding);
    }

    [Theory]
    [InlineData("text me", "context menu")]
    [InlineData("text me", "text the menu, me too")]
    [InlineData("text me", "me text")]
    [InlineData("text me", "text")]
    [InlineData("arm", "a warm farm")]
    [InlineData("line 6", "line 61")]
    [InlineData("whatsapp", "whats app")]
    [InlineData("text me", "")]
    [InlineData("text me", "\u2014 !!! \u200B")]
    public void T61_08_PartOfAWord_OrThePhraseBroken_IsNotSure(string entry, string text)
        => Assert.Equal(FieldFinding.NotSure(FieldCheckReasons.NotListed), Find(text, (FieldKinds.Every, Refuse, entry)));

    [Fact]
    public void T61_08_AnAcceptedEntry_AllowsOnlyTheWholeText()
    {
        (string, string, string)[] entries = [(FieldKinds.Description, Accept, "road bike")];
        Assert.Equal(FieldFinding.Allow(FieldCheckReasons.AcceptedWord), Find(" Road-Bike! ", entries));
        Assert.Equal(FieldAnswer.NotSure, Find("a road bike", entries).Answer);
        Assert.Equal(FieldAnswer.NotSure, Find("road bike for sale", entries).Answer);
        Assert.Equal(FieldAnswer.NotSure, Find("road", entries).Answer);
    }

    [Fact]
    public void T61_08_DenyWins_AlsoOverAnAcceptedPhraseThatHoldsTheWord()
    {
        (string, string, string)[] entries =
        [
            (FieldKinds.Every, Accept, "text me a joke"),
            (FieldKinds.Every, Refuse, "joke"),
            (FieldKinds.Every, Accept, "joke"),
        ];
        Assert.Equal(FieldFinding.Deny(FieldCheckReasons.RefusedWord, "joke"), Find("Text me a joke", entries));
        Assert.Equal(FieldFinding.Deny(FieldCheckReasons.RefusedWord, "joke"), Find("joke", entries));
        // The first refused entry of the text is the one named.
        Assert.Equal("text me", Find("text me a joke", [.. entries, (FieldKinds.Every, Refuse, "text me")]).Word);
    }

    [Fact]
    public void T61_08_AnEntryOfOneKind_IsForThatKind_AndAllIsForEvery()
    {
        var matcher = new FieldTextMatcher(
        [
            (FieldKinds.Subject, Refuse, "bikes"),
            (FieldKinds.Every, Refuse, "whatsapp"),
            (FieldKinds.Intent, Accept, "bikes"),
        ]);
        foreach (var kind in FieldKinds.All)
        {
            Assert.Equal(FieldAnswer.Deny, matcher.Find(kind, "my whatsapp").Answer);
            Assert.Equal(
                kind switch
                {
                    FieldKinds.Subject => FieldAnswer.Deny,
                    FieldKinds.Intent => FieldAnswer.Allow,
                    _ => FieldAnswer.NotSure
                },
                matcher.Find(kind, "bikes").Answer);
        }
    }

    [Fact]
    public void T61_08_TheMatchingForm_IsWordsWithOneSpace_AndAnEntryHas1To100Characters()
    {
        Assert.Equal("text me now 2", FieldTextMatcher.MatchingForm("  Text--ME\t(now)  \uFF12. "));
        Assert.Equal(string.Empty, FieldTextMatcher.MatchingForm("--- \u200B"));
        Assert.False(FieldCheckTerm.IsTerm("---"));
        Assert.False(FieldCheckTerm.IsTerm(null));
        Assert.True(FieldCheckTerm.IsTerm(new string('a', 100)));
        Assert.False(FieldCheckTerm.IsTerm(new string('a', 101)));

        var entry = FieldCheckTerm.Create(FieldKinds.Every, Refuse, " Text ME! ", DateTimeOffset.UtcNow);
        Assert.Equal(("all", "refuse", "text me"), (entry.Kind, entry.List, entry.Term));
        Assert.Throws<ArgumentException>(() => FieldCheckTerm.Create("terms", Refuse, "x", DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => FieldCheckTerm.Create(FieldKinds.Every, "maybe", "x", DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => FieldCheckTerm.Create(FieldKinds.Every, Refuse, "!", DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// About the largest listing: 50 entities with a name and a description of 4,096 characters,
    /// against 1,000 entries that share the text's own words, so that a search for each entry would
    /// show. The bound is wide: it fails for a time that grows with the entries, not for a slow
    /// machine.
    /// </summary>
    [Fact]
    public void T61_08_TheLargestListing_AgainstTheMostEntries_IsReadInOnePass()
    {
        var words = Enumerable.Range(0, 1_000).Select(i => $"word{i}").ToArray();
        var entries = Enumerable.Range(0, FieldCheckTerm.MaxEntries)
            .Select(i => (FieldKinds.Every, Refuse, $"word{i} word{i} never"))
            .ToArray();
        var random = new Random(8);
        var texts = Enumerable.Range(0, 100).Select(_ =>
        {
            var text = new System.Text.StringBuilder(4_200);
            while (text.Length < 4_080)
                text.Append(words[random.Next(words.Length)]).Append(' ');
            return text.ToString();
        }).ToArray();
        Assert.True(texts.Sum(t => t.Length) > 400_000);

        var started = Stopwatch.StartNew();
        var matcher = new FieldTextMatcher(entries);
        foreach (var text in texts)
            Assert.Equal(FieldAnswer.NotSure, matcher.Find(FieldKinds.Description, text).Answer);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), started.Elapsed.ToString());
        Assert.Equal("word7 word7 never", matcher.Find(FieldKinds.Subject, texts[0] + "word7 Word7, never").Word);
    }
}

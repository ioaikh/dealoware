using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63b (E5.9, PRD decision 128, task document 2.4): the types of negotiation, a unit test of the
/// fixed table. T63-01.
/// </summary>
public class NegotiationTypeTests
{
    [Fact]
    public void T63_01_TheTable_IsTheIntentsTable_PairForPair_InItsOrder()
    {
        Assert.Equal(
            IntentComplement.GetPairs(),
            NegotiationTypes.Pairs.Select(p => (p.First, p.Second)).ToList());
        Assert.Equal(24, NegotiationTypes.Pairs.Count);
        foreach (var (_, _, type) in NegotiationTypes.Pairs)
            Assert.Contains(type, new[] { NegotiationTypes.Sale, NegotiationTypes.Rental, NegotiationTypes.Service, NegotiationTypes.Exchange });
    }

    /// <summary>The table of 2.4 as the document gives it, pair for pair, typed out here and not read from the code.</summary>
    private static readonly (string First, string Second, string Type)[] TheDocumentsTable =
    [
        ("buy", "sell", "sale"),
        ("order", "fulfill", "sale"),
        ("acquire", "dispose", "sale"),
        ("import", "export", "sale"),
        ("provide", "consume", "service"),
        ("deliver", "receive", "service"),
        ("perform", "commission", "service"),
        ("rent", "rent out", "rental"),
        ("lease", "lease out", "rental"),
        ("borrow", "lend", "rental"),
        ("hire", "hire out", "rental"),
        ("visit", "host", "service"),
        ("stay", "accommodate", "rental"),
        ("book", "list", "rental"),
        ("see", "show", "service"),
        ("watch", "stream", "service"),
        ("attend", "present", "service"),
        ("access", "grant", "service"),
        ("subscribe", "publish", "service"),
        ("seek", "offer", "sale"),
        ("rent in", "rent out", "rental"),
        ("lease in", "lease out", "rental"),
        ("exchange", "exchange", "exchange"),
        ("swap", "swap", "exchange"),
    ];

    [Fact]
    public void T63_01_EachPairsType_IsTheDocumentsTable_AndEachWordOfIt()
    {
        Assert.Equal(TheDocumentsTable, NegotiationTypes.Pairs);
        foreach (var (first, second, type) in TheDocumentsTable)
            Assert.Equal((type, type), (NegotiationTypes.Of(first), NegotiationTypes.Of(second)));
    }

    [Fact]
    public void T63_01_EachOfThe44Words_HasExactlyOneType_BothWordsOfEachPairTheSame()
    {
        var words = IntentComplement.GetAllIntents();
        Assert.Equal(44, words.Count);
        foreach (var word in words)
        {
            // Exactly one: every pair that holds the word gives it the same type, and that is its type.
            var types = NegotiationTypes.Pairs
                .Where(p => p.First == word || p.Second == word)
                .Select(p => p.Type)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            Assert.Equal([NegotiationTypes.Of(word)], types);
            Assert.NotEqual(NegotiationTypes.Other, NegotiationTypes.Of(word));
        }

        foreach (var (first, second, type) in NegotiationTypes.Pairs)
            Assert.Equal((type, type), (NegotiationTypes.Of(first), NegotiationTypes.Of(second)));

        // The two words of two pairs each: their pairs have the same type.
        Assert.Equal(NegotiationTypes.Rental, NegotiationTypes.Of("rent out"));
        Assert.Equal(NegotiationTypes.Rental, NegotiationTypes.Of("lease out"));
    }

    [Fact]
    public void T63_01_TheCounts_5Sale_8Rental_9Service_2Exchange()
    {
        var counts = NegotiationTypes.Pairs.GroupBy(p => p.Type).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(5, counts[NegotiationTypes.Sale]);
        Assert.Equal(8, counts[NegotiationTypes.Rental]);
        Assert.Equal(9, counts[NegotiationTypes.Service]);
        Assert.Equal(2, counts[NegotiationTypes.Exchange]);
        Assert.False(counts.ContainsKey(NegotiationTypes.Other));
    }

    [Theory]
    [InlineData("buy", "sale")]
    [InlineData("seek", "sale")]
    [InlineData("offer", "sale")]
    [InlineData("deliver", "service")]
    [InlineData("host", "service")]
    [InlineData("subscribe", "service")]
    [InlineData("borrow", "rental")]
    [InlineData("list", "rental")]
    [InlineData("accommodate", "rental")]
    [InlineData("rent in", "rental")]
    [InlineData("swap", "exchange")]
    [InlineData("exchange", "exchange")]
    public void T63_01_TheOwnersJudgmentCalls_AsTheDocumentsTable(string intent, string type)
        => Assert.Equal(type, NegotiationTypes.Of(intent));

    [Theory]
    [InlineData("  SELL ", "sale")]
    [InlineData("Rent Out", "rental")]
    [InlineData("\tLEASE IN\n", "rental")]
    [InlineData("Swap", "exchange")]
    public void T63_01_TheNormalFormIsApplied(string intent, string type)
        => Assert.Equal(type, NegotiationTypes.Of(intent));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("barter")]
    [InlineData("rent  out")]
    [InlineData("rent\tout")]
    [InlineData("rentout")]
    [InlineData("sale")]
    public void T63_01_AWordNotInTheTable_ABlankOne_AndOneWithOtherInnerSpacing_AreOther(string? intent)
        => Assert.Equal(NegotiationTypes.Other, NegotiationTypes.Of(intent));

    [Theory]
    [InlineData("sell", "buy", "sale")]
    [InlineData("Lease Out", "lease in", "rental")]
    [InlineData("perform", "commission", "service")]
    [InlineData("swap", "swap", "exchange")]
    // The listing's intent outside the table: the caller's is taken as given, and decides nothing.
    [InlineData("barter my bike", "rent", "other")]
    [InlineData("barter my bike", "sell", "other")]
    public void T63_01_ANegotiationsType_IsItsListingsIntents_PartyBs_WhateverPartyAs(string listingIntent, string callerIntent, string type)
    {
        var (negotiation, refusal) = Negotiation.StartFromListing(
            Guid.NewGuid(), "participant:buyer", callerIntent, "participant:seller", listingIntent);
        Assert.Null(refusal);

        Assert.Equal(type, NegotiationTypes.Of(negotiation!));
        Assert.Equal(NegotiationTypes.Of(negotiation!.PartyBIntent), NegotiationTypes.Of(negotiation));
    }

    [Fact]
    public void T63_01_TheStoredCodes_AreTheFive_AtMost16Characters()
    {
        Assert.Equal(["sale", "rental", "service", "exchange", "other"], NegotiationTypes.All);
        Assert.All(NegotiationTypes.All, code => Assert.True(code.Length <= NegotiationTypes.CodeMax));
        Assert.All(NegotiationTypes.All, code => Assert.True(NegotiationTypes.IsCode(code)));
        Assert.False(NegotiationTypes.IsCode("Sale"));
        Assert.False(NegotiationTypes.IsCode(null));
        Assert.False(NegotiationTypes.IsCode("general"));
    }
}

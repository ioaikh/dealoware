using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 spec §5.2 and §6.3 (T12-08): the table of intents that pair, in the domain, with no
/// host. 24 pairs, 44 words, 46 ordered entries; each word's partners in the order of the
/// pairs; the normal form; <c>Negotiation.Create</c> over the table; and the factory of the
/// start from a listing.
/// </summary>
public class NegotiationStartTableTests
{
    /// <summary>The 24 pairs of spec §5.2, in its order: the 20 built ones, then the four added.</summary>
    private static readonly (string First, string Second)[] SpecPairs =
    [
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
        ("rent in", "rent out"),
        ("lease in", "lease out"),
        ("exchange", "exchange"),
        ("swap", "swap"),
    ];

    /// <summary>The 46 ordered (word, partner) entries the pairs make.</summary>
    private static HashSet<(string, string)> OrderedEntries()
    {
        var entries = new HashSet<(string, string)>();
        foreach (var (first, second) in SpecPairs)
        {
            entries.Add((first, second));
            entries.Add((second, first));
        }

        return entries;
    }

    private static IEnumerable<string> Words()
        => SpecPairs.SelectMany(p => new[] { p.First, p.Second }).Distinct(StringComparer.Ordinal);

    [Fact]
    public void T12_08_TheTable_IsExactlyTheSpecs24Pairs_44Words_And46OrderedEntries()
    {
        Assert.Equal(SpecPairs, IntentComplement.GetPairs());
        Assert.Equal(24, IntentComplement.GetPairs().Count);

        Assert.Equal(44, Words().Count());
        Assert.Equal(Words().Order(StringComparer.Ordinal), IntentComplement.GetAllIntents().Order(StringComparer.Ordinal));

        var entries = OrderedEntries();
        Assert.Equal(46, entries.Count);

        // AreComplementary is true for exactly the 46 entries, over every ordered pair of words.
        var words = Words().ToList();
        var accepted = new HashSet<(string, string)>();
        foreach (var a in words)
            foreach (var b in words)
                if (IntentComplement.AreComplementary(a, b))
                    accepted.Add((a, b));
        Assert.Equal(entries.OrderBy(e => e), accepted.OrderBy(e => e));
    }

    [Fact]
    public void T12_08_PartnersOf_GivesEachWordsPartners_InTheOrderOfThePairs()
    {
        foreach (var word in Words())
        {
            var expected = new List<string>();
            foreach (var (first, second) in SpecPairs)
            {
                if (first == word)
                    expected.Add(second);
                else if (second == word)
                    expected.Add(first);
            }

            Assert.Equal(expected.Distinct(), IntentComplement.PartnersOf(word));
        }

        // The cases spec §5.2 states in words.
        Assert.Equal(["rent", "rent in"], IntentComplement.PartnersOf("rent out"));
        Assert.Equal(["lease", "lease in"], IntentComplement.PartnersOf("lease out"));
        Assert.Equal(["rent out"], IntentComplement.PartnersOf("rent in"));
        Assert.Equal(["lease out"], IntentComplement.PartnersOf("lease in"));
        Assert.Equal(["rent out"], IntentComplement.PartnersOf("rent"));
        Assert.Equal(["exchange"], IntentComplement.PartnersOf("exchange"));
        Assert.Equal(["swap"], IntentComplement.PartnersOf("swap"));
        Assert.Equal(["sell"], IntentComplement.PartnersOf("buy"));
    }

    [Theory]
    [InlineData("barter")]
    [InlineData("rent  out")]
    [InlineData("rent\tout")]
    [InlineData("trade")]
    [InlineData("Exchange my bike for a laptop")]
    [InlineData("")]
    public void T12_08_AWordNotInTheTable_HasNoPartners(string intent)
    {
        Assert.Empty(IntentComplement.PartnersOf(intent));
        Assert.False(IntentComplement.IsInTable(intent));
    }

    [Theory]
    [InlineData("rent", "rent in")]
    [InlineData("lease", "lease in")]
    [InlineData("exchange", "swap")]
    [InlineData("rent", "rent")]
    [InlineData("buy", "buy")]
    [InlineData("lend", "lend")]
    [InlineData("rent in", "lease out")]
    [InlineData("rent in", "rent in")]
    public void T12_08_TheseAreNotPartners(string a, string b)
    {
        Assert.False(IntentComplement.AreComplementary(a, b));
        Assert.False(IntentComplement.AreComplementary(b, a));
    }

    [Fact]
    public void T12_08_TheNormalForm_TrimsAndLowerCases_AndKeepsInnerSpaces()
    {
        Assert.Equal("rent out", IntentComplement.Normalize(" Rent Out "));
        Assert.Equal("rent in", IntentComplement.Normalize("RENT IN"));
        Assert.True(IntentComplement.AreComplementary(" Rent Out ", "RENT IN"));
        Assert.Equal(["rent", "rent in"], IntentComplement.PartnersOf(" Rent Out "));
        Assert.True(IntentComplement.IsInTable("\tLEASE OUT\n"));

        Assert.Equal("rent  out", IntentComplement.Normalize("rent  out"));
        Assert.False(IntentComplement.IsInTable("rent  out"));
        Assert.False(IntentComplement.AreComplementary("rent  out", "rent"));
    }

    [Fact]
    public void T12_08_NegotiationCreate_AcceptsEachOfThe46Entries_AndRefusesTheNonPairs()
    {
        var words = Words().ToList();
        var entries = OrderedEntries();
        foreach (var a in words)
        {
            foreach (var b in words)
            {
                var (negotiation, errors) = Negotiation.Create(Guid.NewGuid(), "participant:a", "participant:b", a, b);
                if (entries.Contains((a, b)))
                {
                    Assert.True(negotiation is not null, $"{a}/{b}: {string.Join("; ", errors)}");
                    Assert.Empty(errors);
                }
                else
                {
                    Assert.Null(negotiation);
                    Assert.Contains(errors, e => e.Contains("complementary", StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    // Decision 84: nothing that works today changes. The 40 ordered entries of the 20 built pairs.
    [Fact]
    public void T12_08_EachOfThe40BuiltOrderedEntries_IsStillAccepted()
    {
        var built = SpecPairs.Take(20).SelectMany(p => new[] { (p.First, p.Second), (p.Second, p.First) }).ToList();
        Assert.Equal(40, built.Distinct().Count());
        foreach (var (a, b) in built)
        {
            Assert.True(IntentComplement.AreComplementary(a, b), $"{a}/{b}");
            var (negotiation, errors) = Negotiation.Create(Guid.NewGuid(), "participant:a", "participant:b", a, b);
            Assert.True(negotiation is not null, $"{a}/{b}: {string.Join("; ", errors)}");
        }
    }

    // ---- The factory of the start from a listing (spec §6.3) ----

    [Fact]
    public void T12_08_StartFromListing_MakesTheCallerPartyA_AndTheOwnerPartyB_InNormalForm()
    {
        var listing = Guid.NewGuid();
        var startsAt = new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.FromHours(2));
        var endsAt = startsAt.AddDays(3);

        var (negotiation, refusal) = Negotiation.StartFromListing(
            listing, "participant:caller", " RENT IN ", "participant:owner", "  Rent Out ", startsAt, endsAt);

        Assert.Null(refusal);
        Assert.NotNull(negotiation);
        Assert.Equal(listing, negotiation.ArtifactId);
        Assert.Equal("participant:caller", negotiation.PartyAParticipantId);
        Assert.Equal("participant:owner", negotiation.PartyBParticipantId);
        Assert.Equal("rent in", negotiation.PartyAIntent);
        Assert.Equal("rent out", negotiation.PartyBIntent);
        Assert.Equal(NegotiationStatus.Open, negotiation.Status);
        Assert.Equal(startsAt.ToUniversalTime(), negotiation.StartsAt);
        Assert.Equal(TimeSpan.Zero, negotiation.StartsAt!.Value.Offset);
        Assert.Equal(endsAt.ToUniversalTime(), negotiation.EndsAt);
    }

    [Fact]
    public void T12_08_StartFromListing_OwnListingComesFirst_ThenTheIntents_ThenTheTimes()
    {
        var at = DateTimeOffset.UtcNow;

        // Own listing, with intents that do not pair and times that are wrong: row 9.
        var (own, ownRefusal) = Negotiation.StartFromListing(Guid.NewGuid(), "participant:x", "lend", "participant:x", "sell", at, at);
        Assert.Null(own);
        Assert.Equal(StartRefusalKind.OwnListing, ownRefusal!.Kind);

        // Intents that do not pair, and wrong times: row 11, naming the listing's intent and partners.
        var (intents, intentRefusal) = Negotiation.StartFromListing(Guid.NewGuid(), "participant:a", "lease", "participant:b", " Rent Out", at, at);
        Assert.Null(intents);
        Assert.Equal(StartRefusalKind.IntentsNotComplementary, intentRefusal!.Kind);
        Assert.Equal("rent out", intentRefusal.ListingIntent);
        Assert.Equal(["rent", "rent in"], intentRefusal.Partners);

        // Only the times: row 6.
        var (times, timesRefusal) = Negotiation.StartFromListing(Guid.NewGuid(), "participant:a", "buy", "participant:b", "sell", at, at);
        Assert.Null(times);
        Assert.Equal(StartRefusalKind.EndsNotAfterStarts, timesRefusal!.Kind);
    }

    [Theory]
    [InlineData("barter", "buy")]
    [InlineData("rent  out", "sell")]
    [InlineData("Exchange my bike for a laptop", "trade")]
    public void T12_08_StartFromListing_AListingIntentNotInTheTable_IsNeverRefusedForTheIntents(string listingIntent, string callerIntent)
    {
        var (negotiation, refusal) = Negotiation.StartFromListing(
            Guid.NewGuid(), "participant:a", callerIntent, "participant:b", listingIntent);

        Assert.Null(refusal);
        Assert.Equal(IntentComplement.Normalize(callerIntent), negotiation!.PartyAIntent);
        Assert.Equal(IntentComplement.Normalize(listingIntent), negotiation.PartyBIntent);
    }
}

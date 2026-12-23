using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.SearchProof;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11e (plan §7): the speed proof tool's own logic, spec §13. The data maker's shares and word
/// placement (§13.3), the timed searches (§13.5), the pass mark and the time limit (§13.6,
/// §10.2), the reference count each answer is checked against (§13.6 rule 6), and the record's
/// shape and that it holds nothing private (§13.8). These run on any database: they plan the
/// data in memory and touch none. The one PostgreSQL test makes the data twice from one seed.
/// </summary>
public class ListingSearchProofToolTests
{
    private const long Planned = 40_000;
    private static readonly ProofWords Words = ProofWords.Load();
    private static readonly Lazy<ListingPlanner> Planner = new(() => new ListingPlanner(ProofDataSpec.DefaultSeed, Planned, Words, "participant:the-caller"));
    private static readonly Lazy<List<PlannedListing>> Data = new(() =>
    {
        var planner = Planner.Value;
        var list = new List<PlannedListing>((int)Planned);
        for (long i = 0; i < Planned; i++)
            list.Add(planner.Plan(i));
        return list;
    });

    private static void Near(double expected, double actual, double tolerance, string what)
        => Assert.True(Math.Abs(expected - actual) <= tolerance, $"{what}: {actual:0.0000}, expected {expected:0.0000} ± {tolerance:0.0000}");

    // ---- §13.3: the word lists -----------------------------------------------------------------

    [Fact]
    public void Spec13_3_TheWordLists_Hold20000OrdinaryWords_AndEveryClassGroup_NoneTwice()
    {
        Assert.Equal(20_000, Words.Background.Count);
        Assert.Equal(20_000, Words.Background.Distinct().Count());
        foreach (var (group, count) in ProofWords.Groups)
            Assert.Equal(count, Words[group].Count);
        var placed = Words.PlacedWords.ToList();
        Assert.Equal(276, placed.Count);
        Assert.Empty(placed.Intersect(Words.Background));
        Assert.DoesNotContain(Words[ProofWords.InNoListing][0], placed);
        Assert.Matches("^[0-9a-f]{64}$", Words.Fingerprint);
    }

    // ---- §13.3: the shares ---------------------------------------------------------------------

    [Fact]
    public void Spec13_3_Statuses_Active80_Paused5_Held1_Reserved4_Completed5_Removed5()
    {
        var data = Data.Value;
        foreach (var (status, share) in ProofDataSpec.Statuses)
            Near(share, data.Count(l => l.Status == status) / (double)data.Count, 0.006, status.ToString());

        // A removed listing keeps Active in its Status column, so the removal rule is what hides it.
        Assert.All(data.Where(l => l.Status == ListingStatus.Removed), l =>
        {
            Assert.Equal((int)ListingStatus.Active, l.StoredStatus);
            Assert.NotNull(l.DeletedAt);
        });
        // A listing moved from Active has version 1 and a change time after its creation; the rest version 0.
        Assert.All(data, l => Assert.Equal(l.Status == ListingStatus.Active ? 0u : 1u, l.Version));
        Assert.All(data.Where(l => l.UpdatedAt is not null), l => Assert.True(l.UpdatedAt >= l.CreatedAt && l.UpdatedAt <= ProofDataSpec.End));
    }

    [Fact]
    public void Spec13_3_CategoriesIntentsLocationsValuesPeriodsAndEntities_FollowTheirShares()
    {
        var data = Data.Value;
        double Share(Func<PlannedListing, bool> f) => data.Count(f) / (double)data.Count;

        foreach (var (category, share) in ProofDataSpec.Categories)
            Near(share, Share(l => l.Category == category), 0.01, category);
        foreach (var (intent, share) in ProofDataSpec.Intents)
            Near(share, Share(l => l.Intent == intent), 0.01, intent);

        Near(0.85, Share(l => l.State is not null), 0.01, "location");
        Assert.All(data.Where(l => l.State is not null), l =>
        {
            Assert.NotNull(l.City);
            Assert.Matches("^[0-9]{5}$", l.Zip!);
            Assert.Contains(l.State, UsStates.Codes);
            Assert.Equal(l.State, ProofGeography.StateOfCity(int.Parse(l.City!["Town ".Length..]) - 1));
        });
        var located = data.Where(l => l.State is not null).ToList();
        Near(0.12, located.Count(l => l.State == ProofDataSpec.LargestState) / (double)located.Count, 0.01, "largest state");
        Near(0.08, located.Count(l => l.State == ProofDataSpec.EightPercentState) / (double)located.Count, 0.01, "state of M2");
        Assert.True(located.Count(l => l.State == ProofDataSpec.SmallestState) / (double)located.Count < 0.003, "smallest state under 0.2%, with room for chance");

        Near(0.25, Share(l => l.Values.Count == 0), 0.01, "no value");
        Near(0.70, Share(l => l.Values.Count == 1), 0.01, "one value");
        Near(0.05, Share(l => l.Values.Count == 2), 0.005, "two values");
        Assert.All(data.SelectMany(l => l.Values), v => Assert.InRange(v.Amount, 1m, 1_000_000m));
        Assert.All(data.Where(l => l.Values.Count > 0), l => Assert.Equal("USD", l.Values[0].Currency));
        var amounts = data.SelectMany(l => l.Values).Select(v => v.Amount).ToList();
        Assert.True(amounts.Count(a => a < 1000) > amounts.Count(a => a >= 1000), "small amounts are more common");

        Near(0.30, Share(l => l.Periods.Count == 1), 0.01, "a time period");
        Assert.All(data.SelectMany(l => l.Periods), p => Assert.True(p.End > p.Start));

        Near(0.10, Share(l => l.Entities.Count == 2), 0.01, "two entities");
        var properties = data.SelectMany(l => l.Entities).Select(e => e.Properties.Count).ToList();
        Assert.InRange(properties.Min(), 0, 0);
        Assert.InRange(properties.Max(), 6, 6);
        Near(3.0, properties.Average(), 0.1, "properties an entity");
    }

    [Fact]
    public void Spec13_3_Owners_AreOneForTwentyListings_AndCreationTimes_RiseEvenlyOverTwoYears()
    {
        var data = Data.Value;
        var owners = data.Where(l => !l.IsCaller).Select(l => l.Owner).Distinct().Count();
        Assert.InRange(owners, (int)(Planned / 20 * 0.9), (int)(Planned / 20));
        Assert.Equal(500_000, ProofDataSpec.OwnersFor(ProofDataSpec.Listings));

        for (var i = 1; i < data.Count; i++)
            Assert.True(data[i].CreatedAt > data[i - 1].CreatedAt, "rows in the order of their creation times");
        Assert.True(data[0].CreatedAt >= ProofDataSpec.Start && data[^1].CreatedAt <= ProofDataSpec.End);
        Near(0.5, ListingPlanner.OldCount(Planned) / (double)Planned, 0.002, "older than a year");
        Assert.All(data, l => Assert.Equal(0, l.CreatedAt.UtcTicks % 10));
    }

    // ---- §13.3: where the words are placed -----------------------------------------------------

    [Fact]
    public void Spec13_3_EachClassWord_IsPlacedAtItsShare()
    {
        var data = Data.Value;
        foreach (var (group, share, label) in ProofDataSpec.Classes.Where(c => c.Share >= 0.004))
        {
            foreach (var word in Words[group])
            {
                var held = data.Count(l => !l.IsCaller && l.PlacedWords.Contains(word)) / (double)data.Count;
                // The 10% words are kept out of N18's state and category, about 1.5% of listings.
                var expected = group == ProofWords.Share10 ? share * 0.985 : share;
                Near(expected, held, Math.Max(expected * 0.15, 0.0015), $"{label} {word}");
            }
        }

        // The 0.001% words: 200 of them, 0.4 listings each here on average.
        var rare = Words[ProofWords.Share0001].Sum(w => data.Count(l => l.PlacedWords.Contains(w)));
        Assert.InRange(rare, 40, 130);
        Assert.DoesNotContain(data, l => l.PlacedWords.Contains(Words[ProofWords.InNoListing][0]));
    }

    [Fact]
    public void Spec13_3_ClassWords_AreSpreadOverNamesDescriptionsAndPropertyValues()
    {
        var data = Data.Value.Take(10_000).ToList();
        int name = 0, description = 0, property = 0;
        foreach (var listing in data)
        {
            foreach (var word in listing.PlacedWords)
            {
                var token = " " + word;
                if (listing.Entities.Any(e => e.Name.Contains(token, StringComparison.Ordinal)))
                    name++;
                else if (listing.Entities.Any(e => e.Properties.Any(p => p.Value.Contains(token, StringComparison.Ordinal))))
                    property++;
                else if (listing.Entities.Any(e => e.Description.Contains(token, StringComparison.Ordinal)))
                    description++;
                else
                    Assert.Fail($"{word} is not in the listing's text");
            }
        }

        var total = (double)(name + description + property);
        // By thirds; an entity with no property takes the word in its description instead.
        Near(1 / 3.0, name / total, 0.04, "names");
        Near(1 / 3.0, property / total, 0.08, "property values");
        Near(1 / 3.0, description / total, 0.08, "descriptions");
    }

    [Fact]
    public void Spec13_3_OldOnlyWords_AreHeldOnlyByListingsOlderThanAYear_At1To5Percent()
    {
        var data = Data.Value;
        var old = Words[ProofWords.OldOnly];
        for (var j = 0; j < old.Count; j++)
        {
            var holders = data.Where(l => l.PlacedWords.Contains(old[j])).ToList();
            Assert.All(holders, l => Assert.True(l.CreatedAt < ProofDataSpec.YearAgo));
            Near(ProofDataSpec.OldOnlyShares[j], holders.Count / (double)data.Count, ProofDataSpec.OldOnlyShares[j] * 0.15, old[j]);
        }

        Assert.All(ProofDataSpec.OldOnlyShares, s => Assert.InRange(s, 0.01, 0.05));
    }

    [Fact]
    public void Spec13_5_N19_ACommonWord_HasUnderItsFilter_ExactlyItsPlacedShownMatches_From1To50()
    {
        var data = Data.Value;
        var words = Planner.Value.FewUnderFilter;
        Assert.Equal(Words[ProofWords.FewUnderFilter], words.Select(f => f.Word));
        foreach (var f in words)
        {
            Assert.Equal(ProofDataSpec.FewUnderFilterCategory, f.Category);
            Assert.InRange(f.Share, 0.01, 0.05);
            Assert.Equal(f.State, ProofGeography.StateOfCity(int.Parse(f.City["Town ".Length..]) - 1));

            var holders = data.Where(l => l.PlacedWords.Contains(f.Word)).ToList();
            // Common, and spread over time: older and newer than a year alike.
            Near(f.Share, holders.Count / (double)data.Count, f.Share * 0.25, f.Word);
            Near(0.5, holders.Count(l => l.CreatedAt < ProofDataSpec.YearAgo) / (double)holders.Count, 0.05, f.Word + " older than a year");

            // Under its filter: exactly the placed number shown (1 to 50), and a few not shown.
            var under = data.Where(l => l.Category == f.Category && l.State == f.State && l.City == f.City).ToList();
            var shownUnder = under.Count(l => l.PlacedWords.Contains(f.Word) && l.IsActive && !l.IsCaller);
            Assert.Equal(f.Shown, shownUnder);
            Assert.InRange(shownUnder, 1, 50);
            Assert.InRange(under.Count(l => l.PlacedWords.Contains(f.Word) && !l.IsActive), 0, ProofDataSpec.FewUnderFilterHidden);
            // The filter leaves the word fewer matches than a page: some shown listings under it do not hold it, or all do and they are few.
            Assert.True(under.Count(l => l.IsActive && !l.IsCaller) >= shownUnder);
        }
    }

    [Fact]
    public void Spec13_5_N18_No10PercentWordIsShownUnderItsStateAndCategory()
    {
        var under = Data.Value.Where(l => l.State == ProofDataSpec.VoidState && l.Category == ProofDataSpec.VoidCategory).ToList();
        Assert.NotEmpty(under);
        Assert.All(under, l => Assert.Empty(l.PlacedWords.Intersect(Words[ProofWords.Share10])));
    }

    [Fact]
    public void Spec13_3_TheCaller_Owns100ActiveListings_EachHoldingEvery10PercentWord_TheNewestAmongThem()
    {
        var data = Data.Value;
        var callers = data.Where(l => l.IsCaller).ToList();
        Assert.Equal(100, callers.Count);
        Assert.All(callers, l =>
        {
            Assert.Equal("participant:the-caller", l.Owner);
            Assert.Equal(ListingStatus.Active, l.Status);
            Assert.Superset(Words[ProofWords.Share10].ToHashSet(), l.PlacedWords.ToHashSet());
        });
        Assert.True(data[^1].IsCaller, "the newest listing is the caller's, so a first page must leave it out");
        Assert.DoesNotContain(data.Where(l => !l.IsCaller), l => l.Owner == "participant:the-caller");
    }

    [Fact]
    public void Spec13_3_OneSeed_GivesTheSameData_AndAnotherSeed_OtherData()
    {
        var a = new ListingPlanner(7, 2_000, Words, "participant:c");
        var b = new ListingPlanner(7, 2_000, Words, "participant:c");
        var c = new ListingPlanner(8, 2_000, Words, "participant:c");
        foreach (var i in new long[] { 0, 1, 999, 1_999 })
        {
            Assert.Equal(JsonSerializer.Serialize(a.Plan(i)), JsonSerializer.Serialize(b.Plan(i)));
            Assert.NotEqual(JsonSerializer.Serialize(a.Plan(i)), JsonSerializer.Serialize(c.Plan(i)));
        }
    }

    [Fact]
    public void Spec13_3_OrdinaryText_DrawsTheNthMostCommonWordAbout1OverNAsOften()
    {
        var text = string.Join(' ', Data.Value.Take(5_000).SelectMany(l => l.Entities).Select(e => e.Name + " " + e.Description))
            .ToLowerInvariant().Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
        var first = text.GetValueOrDefault(Words.Background[0]);
        var tenth = text.GetValueOrDefault(Words.Background[9]);
        var hundredth = text.GetValueOrDefault(Words.Background[99]);
        Near(10, first / (double)tenth, 3, "the 1st against the 10th");
        Near(10, tenth / (double)hundredth, 4, "the 10th against the 100th");
    }

    // ---- §13.5: the timed searches -------------------------------------------------------------

    private static readonly IReadOnlyList<FewUnderFilterWord> N19Words =
        Words[ProofWords.FewUnderFilter].Select((w, j) => new FewUnderFilterWord(w, 0.01, "goods", ProofDataSpec.FewUnderFilter[j].State, "Town " + (j + 1), 30)).ToList();

    private static ProofSearches Searches()
        => new(Words, "sel", N19Words,
        [
            .. Words[ProofWords.Share10].Select(w => new ProofCursor("N14", w, "cursor-" + w, 100, 4950)),
            .. Words[ProofWords.Share04].Select(w => new ProofCursor("B3", w, "cursor-" + w, 20, 950))
        ]);

    [Fact]
    public void Spec13_5_TheRun_Has36Searches_EachOnceARound_InOneFixedMixedOrder()
    {
        var ids = ProofSearches.All.Select(s => s.Id).ToList();
        Assert.Equal(36, ids.Count);
        Assert.Equal(
            ["N1", "N2", "N3", "N4", "N5", "N6", "N7", "N8", "N9", "N10", "N11", "N12", "N13", "N14", "N15", "N16", "N17", "N18", "N19",
             "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "M1", "M2", "B1", "B2", "B3", "B4", "B5", "B6"],
            ids);
        var order = ProofSearches.RoundOrder();
        Assert.Equal(order, ProofSearches.RoundOrder());
        Assert.Equal(ids.Order(), order.Order());
        Assert.NotEqual(ids, order);
        // Mixed: no two searches of one kind (N, F, M, B) stand three in a row.
        for (var i = 2; i < order.Count; i++)
            Assert.False(order[i][0] == order[i - 1][0] && order[i][0] == order[i - 2][0] && order[i][0] != 'N', string.Join(",", order));
        Assert.Equal(200, ProofSearches.Rounds);
    }

    [Fact]
    public void Spec13_5_JudgedSearches_AreAllButB4ToB6()
    {
        Assert.Equal(["B4", "B5", "B6"], ProofSearches.All.Where(s => !s.Judged).Select(s => s.Id));
        Assert.All(ProofSearches.All.Where(s => s.Id.StartsWith('B')), s => Assert.Equal("best", s.Sort));
        Assert.All(ProofSearches.All.Where(s => !s.Id.StartsWith('B')), s => Assert.Equal("newest", s.Sort));
    }

    [Fact]
    public void Spec13_5_AWordOfAClass_ACityAndAZip_DifferOnEachRound()
    {
        var searches = Searches();
        foreach (var id in new[] { "N1", "N2", "N3", "N4", "N5", "N6", "N7", "B1", "B2", "B4", "B5", "B6" })
            Assert.NotEqual(searches.CallFor(id, 0).Value("q"), searches.CallFor(id, 1).Value("q"));
        Assert.Equal(200, Enumerable.Range(0, 200).Select(r => searches.CallFor("N1", r).Value("q")).Distinct().Count());
        Assert.Equal(200, Enumerable.Range(0, 200).Select(r => searches.CallFor("F6", r).Value("city")).Distinct().Count());
        Assert.Equal(200, Enumerable.Range(0, 200).Select(r => searches.CallFor("F7", r).Value("zip")).Distinct().Count());
        Assert.All(Enumerable.Range(0, 200), r =>
        {
            var call = searches.CallFor("F6", r);
            Assert.Equal(ProofGeography.StateOfCity(int.Parse(call.Value("city")["Town ".Length..]) - 1), call.Value("state"));
        });
    }

    [Fact]
    public void Spec13_6_InOneRound_NoTwoSearchesShareAClassWord_WhereTheListAllowsIt()
    {
        var s = Searches();
        for (var round = 0; round < ProofSearches.Rounds; round++)
        {
            foreach (var (group, uses) in ProofSearches.Uses)
            {
                var taken = uses.Select(u => s.Word(group, u, round)).ToList();
                if (Words[group].Count >= uses.Count)
                    Assert.Equal(uses.Count, taken.Distinct().Count());
                else
                    Assert.All(taken.GroupBy(w => w), g => Assert.Equal(uses.Count / Words[group].Count, g.Count()));
            }

            // The words the calls really send agree with the table of uses.
            var calls = ProofSearches.All.ToDictionary(x => x.Id, x => ListingSearchRules.Words(s.CallFor(x.Id, round).Value("q")));
            Assert.Equal(s.Word(ProofWords.Share01, "B1", round), calls["B1"].Single());
            Assert.Equal(s.Word(ProofWords.Share04, "B3", round), calls["B3"].Single());
            Assert.Equal(s.Word(ProofWords.Share10, "N13", round), calls["N13"][0]);
            Assert.Equal(s.Word(ProofWords.Share1, "N13", round), calls["N13"][1]);
        }

        // No search that is recorded and not judged reads a word before a judged search that reads
        // the same word in that round: its read must not warm the judged one.
        var order = ProofSearches.RoundOrder().Select((id, place) => (id, place)).ToDictionary(x => x.id, x => x.place);
        for (var round = 0; round < ProofSearches.Rounds; round++)
        {
            var sent = ProofSearches.All.ToDictionary(x => x.Id, x => ListingSearchRules.Words(s.CallFor(x.Id, round).Value("q")));
            foreach (var recorded in ProofSearches.All.Where(x => !x.Judged))
            {
                foreach (var judged in ProofSearches.All.Where(x => x.Judged && sent[x.Id].Intersect(sent[recorded.Id]).Any()))
                    Assert.True(order[judged.Id] < order[recorded.Id], $"round {round}: {recorded.Id} reads a word of {judged.Id} before it");
            }
        }

        // Round 0: the cold calls of B1 to B3 read words that no other search reads in that round.
        var round0 = ProofSearches.All.ToDictionary(x => x.Id, x => ListingSearchRules.Words(s.CallFor(x.Id, 0).Value("q")));
        foreach (var b in new[] { "B1", "B2", "B3" })
            Assert.DoesNotContain(round0.Where(p => p.Key != b).SelectMany(p => p.Value), w => w == round0[b].Single());
    }

    [Fact]
    public void Spec13_5_EachSearch_SendsTheParametersTheSpecNames()
    {
        var s = Searches();
        string P(string id) => PlanCapture.Describe(s.CallFor(id, 0));
        Assert.Equal("q=sell", P("N8"));
        Assert.Equal("q=sel", P("N9"));
        Assert.Equal(100, s.CallFor("N10", 0).Limit);
        Assert.Equal(10, ListingSearchRules.Words(s.CallFor("N11", 0).Value("q")).Distinct().Count());
        Assert.EndsWith(" sell", s.CallFor("N12", 0).Value("q"));
        Assert.Contains(ListingSearchRules.Words(s.CallFor("N13", 0).Value("q"))[1], Words[ProofWords.Share1]);
        Assert.Equal(4950, s.CallFor("N14", 0).Offset);
        Assert.StartsWith("cursor-", s.CallFor("N14", 0).Value("cursor"));
        Assert.Equal("q=" + Words[ProofWords.InNoListing][0], P("N15"));
        Assert.Equal("q=the", P("N16"));
        Assert.Contains(s.CallFor("N17", 0).Value("q"), Words[ProofWords.OldOnly]);
        Assert.Equal(ProofDataSpec.VoidState, s.CallFor("N18", 0).Value("state"));
        Assert.Equal(ProofDataSpec.VoidCategory, s.CallFor("N18", 0).Value("category"));
        Assert.Equal(["q", "category", "state", "city"], s.CallFor("N19", 1).Parameters.Select(p => p.Key));
        Assert.Equal(N19Words[1].Word, s.CallFor("N19", 1).Value("q"));
        Assert.Equal(N19Words[1].City, s.CallFor("N19", 1).Value("city"));
        Assert.Equal(N19Words[2].State, s.CallFor("N19", 2).Value("state"));
        Assert.Equal("sell", s.CallFor("F1", 0).Value("intent"));
        Assert.Equal("property", s.CallFor("F3", 0).Value("category"));
        Assert.Equal(ProofDataSpec.SmallestState, s.CallFor("F5", 0).Value("state"));
        Assert.Equal(["valueUnit", "valueMin", "valueMax"], s.CallFor("F8", 0).Parameters.Skip(1).Select(p => p.Key));
        Assert.Equal(["timeFrom", "timeTo"], s.CallFor("F9", 0).Parameters.Skip(1).Select(p => p.Key));
        Assert.Equal(["q", "category", "state", "valueUnit", "valueMin", "valueMax", "timeFrom", "timeTo"], s.CallFor("M2", 0).Parameters.Select(p => p.Key));
        Assert.Equal(ProofDataSpec.EightPercentState, s.CallFor("M2", 0).Value("state"));
        Assert.Equal("best", s.CallFor("B3", 0).Value("sort"));
        Assert.Equal(950, s.CallFor("B3", 0).Offset);
        Assert.Contains("cursor=(page 20)", P("B3"));
        Assert.DoesNotContain("cursor-", P("B3"));
        // The month of F9, M1 and M2, and the value range, as the spec gives them.
        Assert.Equal(TimeSpan.FromDays(31) - TimeSpan.FromSeconds(1),
            DateTimeOffset.Parse(ProofDataSpec.TimeTo, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.Parse(ProofDataSpec.TimeFrom, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("/search/artifacts?q=sell", s.CallFor("N8", 0).PathAndQuery());
    }

    // ---- §13.6 and §10.2: the pass mark and the time limit -------------------------------------

    [Fact]
    public void Spec13_6_The95thPercentile_IsThe190thOf200Calls()
    {
        var times = Enumerable.Range(1, 200).Select(i => (double)i).Reverse().ToList();
        Assert.Equal(190, ProofStats.Percentile95(times));
        Assert.Equal(100.5, ProofStats.Median(times));
        Assert.Equal(19, ProofStats.Percentile95(Enumerable.Range(1, 20).Select(i => (double)i).ToList()));
    }

    [Fact]
    public void Spec13_6_AJudgedSearch_PassesOnlyAtOrBelow500ms_AndWithNoFailedCall()
    {
        Assert.True(ProofStats.Pass(judged: true, 500, 0));
        Assert.False(ProofStats.Pass(judged: true, 500.001, 0));
        Assert.False(ProofStats.Pass(judged: true, 10, 1));
        Assert.Null(ProofStats.Pass(judged: false, 9_000, 200));
    }

    [Fact]
    public void Spec13_6_EachSearchIsJudgedAlone_TheColdFirstCallCounted_And422IsAFailedCall()
    {
        var calls = Enumerable.Range(0, 200).Select(i => new CallResult
        {
            Search = "N7", Round = i, Sequence = 1000 + i, Status = 200, Milliseconds = i == 0 ? 3_000 : 10, Results = 50,
            HasNextCursor = true, Ids = [], Right = true
        }).ToList();
        var summary = ProofStats.Summarize(ProofSearches.Find("N7"), "q=x", calls);
        Assert.Equal(3_000, summary.FirstMs);
        Assert.Equal(3_000, summary.SlowestMs);
        Assert.Equal(10, summary.P95Ms);
        Assert.True(summary.Pass);

        // Eleven slow calls put the 190th over the mark.
        for (var i = 1; i <= 10; i++)
            calls[i] = new CallResult { Search = "N7", Round = i, Sequence = 1000 + i, Status = 200, Milliseconds = 600, Results = 50, HasNextCursor = true, Ids = [], Right = true };
        Assert.False(ProofStats.Summarize(ProofSearches.Find("N7"), "q=x", calls).Pass);

        var refused = calls.Select(c => c.Round == 5
            ? new CallResult { Search = "B6", Round = 5, Sequence = c.Sequence, Status = 422, Milliseconds = 2_001, Results = 0, HasNextCursor = false, Ids = [], Right = false }
            : new CallResult { Search = "B6", Round = c.Round, Sequence = c.Sequence, Status = 200, Milliseconds = 1, Results = 50, HasNextCursor = true, Ids = [], Right = true }).ToList();
        var b6 = ProofStats.Summarize(ProofSearches.Find("B6"), "q=x", refused);
        Assert.Equal(1, b6.TimeLimitRefusals);
        Assert.Null(b6.Pass);
        var asJudged = ProofStats.Summarize(ProofSearches.Find("B1"), "q=x", refused.Select(c => new CallResult
        {
            Search = "B1", Round = c.Round, Sequence = c.Sequence, Status = c.Status, Milliseconds = c.Milliseconds, Results = c.Results,
            HasNextCursor = c.HasNextCursor, Ids = c.Ids, Right = c.Right
        }).ToList());
        Assert.Equal(1, asJudged.FailedCalls);
        Assert.False(asJudged.Pass);
    }

    [Fact]
    public void Spec10_2_TheTimeLimit_Stays2000AtTwiceTheSlowest_OrIsRaisedToTwiceRoundedUpTo500_AndAbove5000GoesToOwner()
    {
        Assert.Equal(new TimeLimitCheck(1_000, "N17", 2_000, false, false), ProofStats.TimeLimit(1_000, "N17"));
        Assert.Equal(new TimeLimitCheck(1_000.5, "N17", 2_500, true, false), ProofStats.TimeLimit(1_000.5, "N17"));
        Assert.Equal(3_000, ProofStats.TimeLimit(1_500, "N18").LimitMs);
        Assert.Equal(3_500, ProofStats.TimeLimit(1_501, "N18").LimitMs);
        Assert.Equal(new TimeLimitCheck(2_500, "M1", 5_000, true, false), ProofStats.TimeLimit(2_500, "M1"));
        Assert.True(ProofStats.TimeLimit(2_501, "M1").GoesToOwner);
    }

    [Fact]
    public void Spec13_6_TheSlowestNewestFirstCall_LeavesBestMatchOut()
    {
        var searches = Searches();
        var calls = new List<CallResult>();
        var n = 0;
        foreach (var s in ProofSearches.All)
        {
            calls.Add(new CallResult
            {
                Search = s.Id, Round = 0, Sequence = n++, Status = 200, Results = 0, HasNextCursor = false, Ids = [], Right = true,
                Milliseconds = s.Id switch { "B6" => 9_000, "N17" => 1_200, _ => 5 }
            });
        }

        var run = ProofCommand.Summarize(searches, calls, 1, DateTimeOffset.UnixEpoch, 1, 0);
        Assert.Equal("N17", run.TimeLimit.SlowestNewestSearch);
        Assert.Equal(2_500, run.TimeLimit.LimitMs);
        Assert.Equal(36, run.Searches.Count);
    }

    // ---- §13.6 rule 6: the reference count each answer is checked against ----------------------

    private static SearchCall Call(params (string Key, string Value)[] p)
        => new("N1", 0, p.Select(x => new KeyValuePair<string, string>(x.Key, x.Value)).ToList(), 50, 0);

    [Fact]
    public void Spec13_6_TheReference_IsTheSpecsMatch_EachWordWhole_TheLastAsAStart_IgnoredWordsLeftOut()
    {
        static bool Ignored(string w) => w is "the" or "of" or "can";

        var (where, parameters) = AnswerChecker.Reference(Call(("q", "Red the LAMP")), "participant:c", Ignored)!.Value;
        Assert.Contains("a.\"DeletedAt\" IS NULL AND a.\"Status\" = 0 AND a.\"OwnerParticipantId\" <> @caller", where);
        Assert.Contains("phraseto_tsquery('english', @w0)", where);
        Assert.Contains("to_tsquery('english', @last || ':*')", where);
        Assert.DoesNotContain("@w1", where);
        Assert.Equal(["participant:c", "red", "lamp"], parameters.Select(p => p.Value));

        // A last word under 3 letters matches whole; an ignored last word is left out.
        Assert.Contains("phraseto_tsquery('english', @last)", AnswerChecker.Reference(Call(("q", "lamp tv")), "c", Ignored)!.Value.Where);
        var trashCan = AnswerChecker.Reference(Call(("q", "trash can")), "c", Ignored)!.Value;
        Assert.DoesNotContain("@last", trashCan.Where);
        Assert.Contains("@w0", trashCan.Where);

        // Every word ignored: the last as a start with no English rule, from 3 letters; under 3, no search.
        Assert.Contains("to_tsquery('simple', @last || ':*')", AnswerChecker.Reference(Call(("q", "of the")), "c", Ignored)!.Value.Where);
        Assert.Null(AnswerChecker.Reference(Call(("q", "the of")), "c", Ignored));
        Assert.Null(AnswerChecker.Reference(Call(("q", "%")), "c", Ignored));
    }

    [Fact]
    public void Spec13_6_TheReference_AddsEachFilterOfSpec7_3And9_5()
    {
        var (where, parameters) = AnswerChecker.Reference(Call(
            ("q", "lamp"), ("intent", " Sell "), ("category", "Goods"), ("state", "tx"), ("city", "Town 5"), ("zip", "10010"),
            ("valueUnit", "usd"), ("valueMin", "10"), ("valueMax", "500"), ("timeFrom", ProofDataSpec.TimeFrom), ("timeTo", ProofDataSpec.TimeTo)),
            "c", _ => false)!.Value;
        Assert.Contains("lower(btrim(a.\"Intent\")) = lower(@intent)", where);
        Assert.Contains("a.\"Category\" = @category", where);
        Assert.Contains("a.\"LocationState\" = @state", where);
        Assert.Contains("lower(a.\"LocationCity\") = lower(@city)", where);
        Assert.Contains("a.\"LocationZip\" = @zip", where);
        Assert.Contains("v.\"Currency\" = @unit AND v.\"Amount\" >= @min AND v.\"Amount\" <= @max", where);
        Assert.Contains("t.\"Start\" <= @to AND t.\"End\" >= @from", where);
        var p = parameters.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal("Sell", p["intent"]);
        Assert.Equal("goods", p["category"]);
        Assert.Equal("TX", p["state"]);
        Assert.Equal("USD", p["unit"]);
        Assert.Equal(10m, p["min"]);
    }

    // ---- §13.8: the record -------------------------------------------------------------------

    private const string Key = "dlw_AbCdEfGh_secretpartofthekey0123456789";
    private const string CallerSub = "participant:0c0ffee0-1111-4222-8333-444455556666";

    private static ProofInputs Inputs(string planLine = "Index Scan using \"IX_Artifacts_Search_Newest\"")
    {
        var make = new MakeResult
        {
            Seed = 20261129, Listings = 10_000_000, WordsFingerprint = new string('a', 64), CallerSub = CallerSub,
            StartedAt = DateTimeOffset.UnixEpoch, FillMilliseconds = 7_200_000,
            Steps = [new TimedStep("fill: the rows", 3_600_000), new TimedStep("index 1: IX_Artifacts_Search_Words", 900_000)],
            RowsWritten = new() { ["Artifacts"] = 10_000_000 }, Catalog = [], CatalogMatchesMigration = true, FewUnderFilter = N19Words.ToList()
        };
        var counts = new CountResult
        {
            Rows = new() { ["Artifacts"] = 10_000_000 }, ListingsOutOfCreationOrder = 0, CreationOrderCorrelation = 1,
            Statuses = new() { ["Active"] = 8_000_000 }, Categories = new() { ["goods"] = 5_000_000 }, Intents = new() { ["sell"] = 5_000_000 },
            Shapes = new() { ["listings with a location"] = 8_500_000 }, ActiveListings = 8_000_000,
            Words = [new WordCount("share-10", "beside", 800_000, 0.1)], MostMatchedStart = "sel", MostMatchedStartMatches = 4_100_000,
            TheAloneMatches = 90_000, OldOnlyWordsOnNewListings = 0, Share10UnderVoid = 0,
            FewUnderFilter = [new FewUnderFilterCount("ridden", "goods", "CA", "Town 7", 0.01, 50_000, 50_000, 30, 30)], CallerListings = 100, CallerListingsActiveWithEvery10Word = 100,
            Sizes = new() { ["index 1: IX_Artifacts_Search_Words"] = 1_000_000_000 }
        };
        var calls = ProofSearches.All.Select((s, i) => new CallResult
        {
            Search = s.Id, Round = 0, Sequence = i, Status = 200, Milliseconds = 12.5, Results = 50, HasNextCursor = true, Ids = [Guid.NewGuid()], Right = true
        }).ToList();
        var run = ProofCommand.Summarize(Searches(), calls, 1, DateTimeOffset.UnixEpoch, 1.5, 0);
        var plans = new PlansResult([new SearchPlan { Search = "N7", Parameters = "q=beside", Statements = 7, Statement2 = "SELECT", Plan = [planLine], ExecutionMs = 3.2 }]);
        var writes = new WritesResult
        {
            Writes = [new WriteSummary { Write = "listing create", Calls = 200, Failed = 0, FirstMs = 30, MedianMs = 9, P95Ms = 15, SlowestMs = 31 }],
            CapListingTexts = new() { ["SearchNames (cap 5,000)"] = 5_000 }
        };
        var machine = new MachineResult
        {
            Processor = "A processor", LogicalProcessors = 20, MemoryBytes = 64L << 30, OperatingSystem = "An OS", Disk = "An SSD", DiskRead = "536870912 bytes copied, 0.5 s, 1.1 GB/s",
            CacheEmptied = "drop_caches", ToolCommit = new string('b', 40), EngineCommit = new string('b', 40),
            EngineSearchSettings = "3 places, work_mem 32 MB (Search__Places=3, Search__WorkMemMegabytes=32)",
            Container = new() { ["processors"] = "2", ["memory bytes"] = "4294967296", ["shared memory bytes"] = "1073741824", ["data"] = "volume proof-data" },
            SharedMemory = "1.0G", PostgresVersion = "PostgreSQL 16", PostgresSettings = new() { ["shared_buffers"] = "131072 × 8kB (source: command line)" }
        };
        return new ProofInputs(make, counts, new CursorsResult([new ProofCursor("N14", "beside", "abc", 100, 4950)]), run, plans, writes, machine);
    }

    [Fact]
    public void Spec13_8_TheRecord_HoldsEveryItem()
    {
        var text = ProofRecord.Build(Inputs());
        foreach (var heading in new[] { "## 1. The data", "## 2. The machine", "## 3. The timed searches", "## 4. The plans", "## 5. Sizes and build times", "## 6. The time limit", "## 7. The writes", "## 8. What this proof is" })
            Assert.Contains(heading, text);
        Assert.Contains("| Seed | 20261129 |", text);
        Assert.Contains("| Tool commit | " + new string('b', 40) + " |", text);
        Assert.Contains("| Engine commit | " + new string('b', 40) + " |", text);
        Assert.Contains("| The engine's search settings (spec §10.2) | 3 places, work_mem 32 MB (Search__Places=3, Search__WorkMemMegabytes=32) |", text);
        foreach (var s in ProofSearches.All)
            Assert.Contains($"| {s.Id} | {s.Description} |", text);
        Assert.Contains("| B6 |", text);
        Assert.Contains("not judged", text);
        Assert.Contains("the time limit stays 2,000 ms", text);
        Assert.Contains("IX_Artifacts_Search_Newest", text);
        Assert.Contains("index 1: IX_Artifacts_Search_Words", text);
        Assert.Contains("| listing create | 200 | 0 |", text);
        Assert.Contains("| Container: shared memory bytes | 1073741824 |", text);
        Assert.Contains("| How the cache was emptied | drop_caches |", text);
        Assert.Contains("| beside | 800,000 |", text.Replace("| share-10 ", "", StringComparison.Ordinal));
        Assert.Contains(ProofRecord.LocalProofStatement, text);
    }

    [Fact]
    public async Task Spec13_8_TheRecord_HoldsNothingPrivate_AndIsNotWrittenWhenItWould()
    {
        var connection = "Host=db.internal.example;Port=5432;Database=d;Username=u;Password=pw-0123456789;SSL Mode=VerifyFull;Root Certificate=/secret/ca.pem";
        var text = ProofRecord.Build(Inputs());
        Assert.Empty(ProofRecord.FindPrivate(text, ProofRecord.PrivateValues(Inputs().Make, Key, connection)));

        // Each private value, slipped into a plan line, is found.
        foreach (var leak in new[] { Key, "AbCdEfGh", "secretpartofthekey0123456789", CallerSub, CallerSub["participant:".Length..], "pw-0123456789", "db.internal.example", "Password=" })
        {
            var leaked = ProofRecord.Build(Inputs("Filter: " + leak));
            Assert.NotEmpty(ProofRecord.FindPrivate(leaked, ProofRecord.PrivateValues(Inputs().Make, Key, connection)));
        }

        var folder = Path.Combine(Path.GetTempPath(), "proof-record-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = new ProofFiles(folder);
            await File.WriteAllTextAsync(files.PathOf(ProofFiles.CallerKey), Key);
            await Assert.ThrowsAsync<ProofException>(() => ProofRecord.WriteAsync(Inputs("Filter: " + Key), files, connection));
            Assert.False(files.Exists(ProofFiles.Record));
            await ProofRecord.WriteAsync(Inputs(), files, connection);
            Assert.DoesNotContain(Key, await File.ReadAllTextAsync(files.PathOf(ProofFiles.Record)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Spec13_8_TheOutputFolder_IsRefusedInsideAGitWorkTree()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "Dealoware.sln")))
            repo = repo.Parent;
        Assert.NotNull(repo);
        Assert.Throws<ProofException>(() => new ProofFiles(Path.Combine(repo!.FullName, "proof-out")));
        Assert.False(Directory.Exists(Path.Combine(repo.FullName, "proof-out")));
        Assert.Null(ProofFiles.InsideGitWorkTree(Path.GetTempPath()));
    }

    [Fact]
    public void Spec13_6_TheCheck_WantsNewestInTheReferencesOrder_AndBestAsASetOrderedByRank()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var newest = Call(("q", "lamp"));
        var page = new ReferencePage([a, b, c], new Dictionary<Guid, long> { [a] = 0, [b] = 0, [c] = 0 });
        Assert.Null(AnswerChecker.Compare(newest, page, [a, b, c]));
        Assert.Equal("not the listings of the reference, in its order", AnswerChecker.Compare(newest, page, [b, a, c]));
        Assert.Equal("2 results, not 3", AnswerChecker.Compare(newest, page, [a, b]));
        Assert.Equal("a result twice on one page", AnswerChecker.Compare(newest, page, [a, a, b]));

        var best = Call(("q", "lamp"), ("sort", "best"));
        var ranked = new ReferencePage([a, b, c], new Dictionary<Guid, long> { [a] = 9, [b] = 5, [c] = 5 });
        Assert.Null(AnswerChecker.Compare(best, ranked, [a, b, c]));
        Assert.Equal("not in the order of the rank", AnswerChecker.Compare(best, ranked, [b, a, c]));
        // A tie of rank in another order than the reference's (creation time, then ID) is wrong too.
        Assert.Equal("not in the reference's order (rank, then creation time, then ID)", AnswerChecker.Compare(best, ranked, [a, c, b]));
        Assert.Equal("not the listings of the reference", AnswerChecker.Compare(best, ranked, [a, b, Guid.NewGuid()]));

        // The rank of spec §6.2: every kept word whole, joined with "or"; 0 when none is kept.
        var (rank, parameters) = AnswerChecker.RankSql(Call(("q", "the red lamp")), w => w == "the");
        Assert.Equal("round(ts_rank('{0.1, 0.2, 0.4, 1.0}', a.\"SearchWords\", phraseto_tsquery('english', @r0) || phraseto_tsquery('english', @r1), 0) * 1000000)::bigint", rank);
        Assert.Equal(["red", "lamp"], parameters.Select(p => p.Value));
        Assert.Equal("CAST(0 AS bigint)", AnswerChecker.RankSql(Call(("q", "the")), w => w == "the").Sql);
    }

    [Fact]
    public void Spec13_8_TheCatalogCheck_FindsAMissingOrChangedIndex()
    {
        List<CatalogItem> before = [new("index", "Artifacts", "IX_A", "CREATE INDEX IX_A ON t (a)"), new("primary key", "Artifacts", "PK", "PRIMARY KEY (\"Id\")")];
        Assert.True(DataMaker.CatalogEquals(before, before.AsEnumerable().Reverse().ToList(), out _));
        Assert.False(DataMaker.CatalogEquals(before, [before[0]], out var missing));
        Assert.Contains("1 item(s) missing", missing);
        Assert.False(DataMaker.CatalogEquals(before, [before[0] with { Definition = "CREATE INDEX IX_A ON t (b)" }, before[1]], out _));
    }

    // ---- T12-22: the write timings start from the listing (T12 spec §11.5) -----------------------

    [Fact]
    public void T12_22_TheWriteTimings_StartWithTheFirstPartnerOfEachIntentOfTheData_OrBuy()
    {
        // T12 spec §11.5, rule 3, for every intent of the data (spec §13.3).
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sell"] = "buy", ["buy"] = "sell", ["rent"] = "rent out", ["offer"] = "seek", ["exchange"] = "exchange",
            ["swap"] = "swap", ["lease"] = "lease out", ["trade"] = "buy", ["barter"] = "buy", ["gift"] = "buy"
        };
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), ProofDataSpec.Intents.Select(i => i.Intent).Order(StringComparer.Ordinal));
        foreach (var (intent, _) in ProofDataSpec.Intents)
        {
            var chosen = WriteTimer.CallerIntentFor(intent);
            Assert.Equal(expected[intent], chosen);
            // From the engine's own table: its first partner, or "buy" for a word not in it.
            var partners = Dealoware.Domain.Negotiations.IntentComplement.PartnersOf(intent);
            Assert.Equal(partners.Count > 0 ? partners[0] : "buy", chosen);
        }

        // The intent is read in normal form, and the first partner is taken when there are two.
        Assert.Equal("buy", WriteTimer.CallerIntentFor(" Sell "));
        Assert.Equal("rent", WriteTimer.CallerIntentFor("rent out"));
        Assert.Equal("buy", WriteTimer.CallerIntentFor("rent  out"));
    }

    [Fact]
    public async Task T12_22_TheStart_SendsTheListingAndThePartnerIntentOnly_AndReturnsTheNewId()
    {
        var listing = Guid.NewGuid();
        var id = Guid.NewGuid();
        var handler = new StartStub(System.Net.HttpStatusCode.Created, $"{{\"id\":\"{id}\"}}");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") };

        Assert.Equal(id, await WriteTimer.StartNegotiationAsync(client, listing, "rent", CancellationToken.None));

        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/negotiations", handler.Path);
        using var sent = JsonDocument.Parse(handler.Body!);
        Assert.Equal(["artifactId", "callerIntent"], sent.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(listing, sent.RootElement.GetProperty("artifactId").GetGuid());
        Assert.Equal("rent out", sent.RootElement.GetProperty("callerIntent").GetString());
    }

    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(409)]
    [InlineData(500)]
    public async Task T12_22_AStartThatIsNot201_StopsTheWriteStep_NamingTheStatus(int status)
    {
        var listing = Guid.NewGuid();
        var handler = new StartStub((System.Net.HttpStatusCode)status, $"{{\"id\":\"{Guid.NewGuid()}\"}}");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") };

        var error = await Assert.ThrowsAsync<ProofException>(() => WriteTimer.StartNegotiationAsync(client, listing, "sell", CancellationToken.None));
        Assert.Contains($"HTTP {status}", error.Message, StringComparison.Ordinal);
        Assert.Contains(listing.ToString(), error.Message, StringComparison.Ordinal);
    }

    /// <summary>The engine's answer to one start, and what the start sent.</summary>
    private sealed class StartStub(System.Net.HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri!.AbsolutePath;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    // ---- The one PostgreSQL test (plan §7) ------------------------------------------------------

    [PostgresOnlyFact("Makes the speed proof's data in PostgreSQL; DB_HOST is not set.")]
    public async Task T11_47_TheDataMaker_At5000Listings_MadeTwiceFromOneSeed_GivesTheSameCounts()
    {
        const string name = "dealoware_ci_listing_search_proof";
        var folder = Path.Combine(Path.GetTempPath(), "proof-tool-" + Guid.NewGuid().ToString("N"));
        var counts = new List<string>();
        try
        {
            for (var pass = 0; pass < 2; pass++)
            {
                await ListingSearchDatabase.RecreatePostgresAsync(name);
                var database = new ProofDatabase(ListingSearchDatabase.PostgresConnectionString(name));
                var files = new ProofFiles(Path.Combine(folder, pass.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                var made = await DataMaker.MakeAsync(database, Words, 11, 5_000, files, TextWriter.Null);
                Assert.True(made.CatalogMatchesMigration);
                // A foreign key of another table into a listing table is in the catalog: it goes and comes back.
                Assert.Contains(made.Catalog, c => c is { Kind: "foreign key", Table: "ListingReservations", Name: "FK_ListingReservations_Artifacts_ArtifactId" });
                Assert.Equal(5_000, made.RowsWritten["Artifacts"]);
                var count = await DataCounter.CountAsync(database, Words, made, files, TextWriter.Null);

                Assert.Equal(5_000, count.Rows["Artifacts"]);
                Assert.Equal(100, count.CallerListings);
                Assert.Equal(100, count.CallerListingsActiveWithEvery10Word);
                Assert.Equal(0, count.OldOnlyWordsOnNewListings);
                Assert.Equal(0, count.Share10UnderVoid);
                Assert.All(count.FewUnderFilter, f =>
                {
                    Assert.Equal(f.Placed, f.ShownUnderFilter);
                    Assert.InRange(f.ShownUnderFilter, 1, 50);
                    Assert.True(f.OlderThanAYear > 0 && f.Newer > 0, "spread over time");
                });
                if (pass == 0)
                {
                    await CheckReferencePagesAsync(database, made);
                    await CheckOwnerRowsAsync(database, made);
                }

                Assert.Equal(5_000, count.Shapes["listings in step (mark equals version)"]);
                Assert.Equal(0, count.Words.Single(w => w.Group == ProofWords.InNoListing).ActiveMatches);
                Assert.InRange(count.Words.Single(w => w.Word == ProofWords.Share50Word).ShareOfActive, 0.45, 0.6);
                // The counts of spec §13.3; the sizes and the order on disk are PostgreSQL's, not the data's.
                counts.Add(JsonSerializer.Serialize(count with { Sizes = [], CreationOrderCorrelation = 0, ListingsOutOfCreationOrder = 0 }));
                NpgsqlClear(database);
            }

            Assert.Equal(counts[0], counts[1]);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The answer checker's reference (spec §13.6 rule 6), run on the made data for a few calls:
    /// newest first gives the newest shown matches in order, N19 gives exactly its placed matches,
    /// best match orders by the rank of §6.2, and a page in another order is found wrong.
    /// </summary>
    private static async Task CheckReferencePagesAsync(ProofDatabase database, MakeResult made)
    {
        var searches = new ProofSearches(Words, "sel", made.FewUnderFilter);
        var checker = new AnswerChecker(database, made.CallerSub);
        await using var connection = await database.OpenAsync();
        var calls = new[] { "N7", "N8", "N15", "N16", "F2", "B2", "B6" }.Select(id => searches.CallFor(id, 0))
            .Concat(Enumerable.Range(0, 3).Select(r => searches.CallFor("N19", r))).ToList();
        await checker.LearnIgnoredAsync(connection, calls, CancellationToken.None);

        var sell = await checker.ExpectedPageAsync(connection, searches.CallFor("N8", 0), CancellationToken.None);
        Assert.Equal(50, sell.Ids.Count);
        var rows = await ProofDatabase.RowsAsync(connection,
            "SELECT \"Id\", \"CreatedAt\", \"OwnerParticipantId\", \"Status\", \"DeletedAt\" FROM \"Artifacts\" WHERE \"Id\" = ANY(@ids)",
            CancellationToken.None, ("ids", sell.Ids.ToArray()));
        var byId = rows.ToDictionary(r => (Guid)r[0]!);
        Assert.All(sell.Ids, id =>
        {
            Assert.NotEqual(made.CallerSub, (string)byId[id][2]!);
            Assert.Equal(0, (int)byId[id][3]!);
            Assert.Null(byId[id][4]);
        });
        var times = sell.Ids.Select(id => (DateTime)byId[id][1]!).ToList();
        Assert.Equal(times.OrderByDescending(t => t), times);
        Assert.Null(AnswerChecker.Compare(searches.CallFor("N8", 0), sell, sell.Ids));
        Assert.NotNull(AnswerChecker.Compare(searches.CallFor("N8", 0), sell, sell.Ids.Reverse().ToList()));
        Assert.NotNull(AnswerChecker.Compare(searches.CallFor("N8", 0), sell, sell.Ids.Skip(1).ToList()));

        Assert.Empty((await checker.ExpectedPageAsync(connection, searches.CallFor("N15", 0), CancellationToken.None)).Ids);
        Assert.NotEmpty((await checker.ExpectedPageAsync(connection, searches.CallFor("N16", 0), CancellationToken.None)).Ids);

        for (var r = 0; r < 3; r++)
        {
            var page = await checker.ExpectedPageAsync(connection, searches.CallFor("N19", r), CancellationToken.None);
            Assert.Equal(made.FewUnderFilter[r].Shown, page.Ids.Count);
        }

        var best = await checker.ExpectedPageAsync(connection, searches.CallFor("B6", 0), CancellationToken.None);
        Assert.NotEmpty(best.Ids);
        var ranks = best.Ids.Select(id => best.Ranks[id]).ToList();
        Assert.Equal(ranks.OrderByDescending(x => x), ranks);
        Assert.Contains(ranks, x => x > 0);
        Assert.Null(AnswerChecker.Compare(searches.CallFor("B6", 0), best, best.Ids));
        if (ranks.Distinct().Count() > 1)
            Assert.NotNull(AnswerChecker.Compare(searches.CallFor("B6", 0), best, best.Ids.Reverse().ToList()));
    }

    /// <summary>
    /// T12-22 (T12 spec §11.5, rules 1 and 2), on the made data: the write timings' sample gives
    /// each listing's intent and owner, and before the starts one active participant row is
    /// written for each sampled owner that has none, with the owner's ID as its <c>Sub</c> and the
    /// ID inside it as its <c>Id</c>. An owner who already has a row is left as it is.
    /// </summary>
    private static async Task CheckOwnerRowsAsync(ProofDatabase database, MakeResult made)
    {
        var sample = await WriteTimer.SampleListingsAsync(database, made, WriteTimer.Count, CancellationToken.None);
        Assert.InRange(sample.Count, 1, WriteTimer.Count);
        Assert.Equal(sample.Count, sample.Select(s => s.Id).Distinct().Count());
        Assert.All(sample, s => Assert.Contains(s.Intent, ProofDataSpec.Intents.Select(i => i.Intent)));
        var owners = sample.Select(s => s.Owner).Distinct(StringComparer.Ordinal).ToList();
        Assert.DoesNotContain(made.CallerSub, owners);
        Assert.True(owners.Count > 3, "the sample spans several owners");

        await using var connection = await database.OpenAsync();
        var stored = await ProofDatabase.RowsAsync(connection,
            "SELECT \"Id\", \"OwnerParticipantId\", \"Intent\" FROM \"Artifacts\" WHERE \"Id\" = ANY(@ids)",
            CancellationToken.None, ("ids", sample.Select(s => s.Id).ToArray()));
        var byId = stored.ToDictionary(r => (Guid)r[0]!);
        Assert.All(sample, s =>
        {
            Assert.Equal((string)byId[s.Id][1]!, s.Owner);
            Assert.Equal((string)byId[s.Id][2]!, s.Intent);
        });

        // The filled table's owners have no rows; three are written first, then the whole sample.
        Assert.Equal(0L, await ProofDatabase.ScalarAsync<long>(connection,
            "SELECT count(*) FROM \"Participants\" WHERE \"Sub\" = ANY(@subs)", CancellationToken.None, ("subs", owners.ToArray())));
        Assert.Equal(3, await WriteTimer.AddOwnerRowsAsync(database, owners.Take(3), CancellationToken.None));
        Assert.Equal(owners.Count - 3, await WriteTimer.AddOwnerRowsAsync(database, sample.Select(s => s.Owner), CancellationToken.None));
        Assert.Equal(0, await WriteTimer.AddOwnerRowsAsync(database, sample.Select(s => s.Owner), CancellationToken.None));

        var rows = await ProofDatabase.RowsAsync(connection,
            "SELECT \"Id\", \"Sub\", \"IsActive\", \"DeletedAt\" FROM \"Participants\" WHERE \"Sub\" = ANY(@subs)",
            CancellationToken.None, ("subs", owners.ToArray()));
        Assert.Equal(owners.Order(StringComparer.Ordinal), rows.Select(r => (string)r[1]!).Order(StringComparer.Ordinal));
        Assert.All(rows, r =>
        {
            Assert.Equal("participant:" + ((Guid)r[0]!).ToString("D"), (string)r[1]!);
            Assert.True((bool)r[2]!);
            Assert.Null(r[3]);
        });
    }

    private static void NpgsqlClear(ProofDatabase database)
    {
        using var pooled = new Npgsql.NpgsqlConnection(database.ConnectionString);
        Npgsql.NpgsqlConnection.ClearPool(pooled);
    }
}

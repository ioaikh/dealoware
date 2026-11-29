using System.Globalization;
using Dealoware.Application.Search;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §8: the orders, pages and the cursor. A walk (T11-26), ties (T11-27), changes
/// between pages (T11-28), the cursor's coding (T11-29), cursors that cannot be read (T11-30)
/// and cursors built by hand (T11-31), each in their parts on both databases; and on
/// PostgreSQL the stored time (T11-32). The ranking parts of T11-26 and T11-27 are T11c's.
/// Runs on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchPageTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private const string PostgresOnly = "Compares with the time PostgreSQL stores, to the microsecond; DB_HOST is not set.";

    private static readonly string[] Sorts = ["newest", "best"];

    private static readonly long MaxTicks = DateTimeOffset.MaxValue.UtcTicks;

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchPageTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // ---- T11-26 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_26_AWalk_OfTwentyFiveByTen_Is10And10And5_InOrder_NoneRepeatedNoneMissed_InBothOrders()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var newestFirst = Enumerable.Reverse(await SeedAsync(_factory, owner.Sub, word, 25)).ToList();

        foreach (var sort in Sorts)
        {
            var pages = await WalkAsync(searcher.Client, Url(word, "&sort=" + sort), limit: 10);
            Assert.Equal(new[] { 10, 10, 5 }, pages.Select(p => p.Count));
            Assert.Equal(newestFirst, pages.SelectMany(p => p));

            // A different limit on a later page.
            var first = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=10"));
            var second = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=7&cursor=" + Next(first)));
            Assert.Equal(newestFirst.Skip(10).Take(7), Ids(second));
            var rest = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=100&cursor=" + Next(second)));
            Assert.Equal(newestFirst.Skip(17), Ids(rest));
            Assert.Null(Next(rest));
        }
    }

    [Fact]
    public async Task T11_26_WithExactlyTwentyMatches_TheSecondPageOfTen_HasNoNextCursor()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        await SeedAsync(_factory, owner.Sub, word, 20);

        foreach (var sort in Sorts)
        {
            var pages = await WalkAsync(searcher.Client, Url(word, "&sort=" + sort), limit: 10);
            Assert.Equal(new[] { 10, 10 }, pages.Select(p => p.Count));
        }
    }

    // ---- T11-27 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_27_ListingsWithTheSameCreationTime_AreWalkedOneAPage_EachExactlyOnce_InBothOrders()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
            ids.Add(await CreateListingAsync(owner.Client, $"{word} tie {i}"));

        // Four of them share one creation time, set in the database; two stand on either side.
        var tie = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
        await ReadAsync(_factory, db => db.Artifacts.Where(a => ids.Skip(1).Take(4).Contains(a.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, tie)));
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == ids[0])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, tie.AddSeconds(-1))));
        await ReadAsync(_factory, db => db.Artifacts.Where(a => a.Id == ids[5])
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, tie.AddSeconds(1))));

        foreach (var sort in Sorts)
        {
            var walked = (await WalkAsync(searcher.Client, Url(word, "&sort=" + sort), limit: 1)).SelectMany(p => p).ToList();
            Assert.Equal(6, walked.Count);
            Assert.Equal(ids.Order(), walked.Order());
            Assert.Equal(ids[5], walked[0]);
            Assert.Equal(ids[0], walked[5]);

            // The same order a page of all of them gives: the ID breaks the tie.
            Assert.Equal(Ids(await OkAsync(searcher.Client, Url(word, "&sort=" + sort))), walked);
        }
    }

    // ---- T11-28 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_28_AListingCreatedPausedOrRemovedAfterTheFirstPage_IsOnNoLaterPage_AndShiftsNone()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        foreach (var sort in Sorts)
        {
            var word = Word();
            var newestFirst = new List<Guid>();
            for (var i = 0; i < 6; i++)
                newestFirst.Insert(0, await CreateListingAsync(owner.Client, $"{word} item {i}"));

            var first = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=2"));
            Assert.Equal(newestFirst.Take(2), Ids(first));

            // Between pages: a new listing, one paused, one removed.
            var created = await CreateListingAsync(owner.Client, $"{word} new");
            await PauseOkAsync(owner.Client, newestFirst[2]);
            await RemoveOkAsync(owner.Client, newestFirst[4]);

            var rest = new List<Guid>();
            var cursor = Next(first);
            while (cursor is not null)
            {
                var page = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=2&cursor=" + cursor));
                rest.AddRange(Ids(page));
                cursor = Next(page);
            }

            Assert.Equal(new[] { newestFirst[3], newestFirst[5] }, rest);
            Assert.DoesNotContain(created, rest);
        }
    }

    // ---- T11-29 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_29_TheCursor_DecodesToItsText_IsAtMost102Base64UrlCharacters_WithTheStoredTimeAndTheID_AndNothingElse()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var ids = await SeedAsync(_factory, owner.Sub, word, 3);

        foreach (var sort in Sorts)
        {
            var page = await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&limit=2"));
            var cursor = Next(page)!;
            Assert.InRange(cursor.Length, 1, 102);
            Assert.Matches("^[A-Za-z0-9_-]+$", cursor);

            var last = Ids(page)[^1];
            Assert.Equal(ids[1], last);
            var stored = await ReadAsync(_factory, db => db.Artifacts.AsNoTracking().Where(a => a.Id == last).Select(a => a.CreatedAt).SingleAsync());
            var time = stored.UtcTicks.ToString(CultureInfo.InvariantCulture);
            // The rank is the one the find returned for that listing: 0 on SQLite, PostgreSQL's on PostgreSQL (T11c).
            var rank = await ReadAsync(_factory, async db => (await new Infrastructure.Persistence.ArtifactRepository(db).FindSearchPageAsync(
                new ListingSearchPageQuery(searcher.Sub, [word], ListingSearchOrder.Best, After: null, Take: 3, ListingSearchLastWord.Start))).Single(p => p.Id == last).Rank);
            if (ListingSearchDatabase.OnPostgres)
                Assert.True(rank > 0, $"rank {rank}");
            else
                Assert.Equal(0, rank);
            var expected = sort == "best" ? $"1:b:{rank}:{time}:{last:N}" : $"1:n:{time}:{last:N}";
            Assert.Equal(expected, Decode(cursor));

            // Nothing of the owner, the search text or a filter.
            var text = Decode(cursor);
            Assert.DoesNotContain(owner.Sub, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("participant", text, StringComparison.OrdinalIgnoreCase);
        }

        // The longest cursor of all: 76 characters of text, 102 coded.
        Assert.Equal(102, ListingSearch.Cursor.MaxLength);
        var longest = ListingSearch.Cursor.Encode('b', [long.MaxValue, (ulong)MaxTicks], Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"));
        Assert.Equal(102, longest.Length);
        Assert.Equal(76, Decode(longest).Length);
    }

    // ---- T11-30 -------------------------------------------------------------------------------

    private static readonly string Id = new('a', 32);

    private const string Time = "638000000000000000";

    public static TheoryData<string, string> Unreadable()
    {
        var valid = Encode($"1:n:{Time}:{Id}");
        var data = new TheoryData<string, string>
        {
            { "too long", new string('A', 103) },
            { "too long, readable", Encode($"1:b:{long.MaxValue}:{MaxTicks}:{Id}") + "AAAA" },
            { "a character outside the set", valid[..^1] + "+" },
            { "a dollar", valid[..^1] + "$" },
            { "padding", Encode("1:n:" + Time + ":" + Id + "a") + "=" },
            { "a length that cannot be decoded", "AAAAA" },
            { "bytes that are not such text", Encode(new byte[] { 0x31, 0x3A, 0x6E, 0x3A, 0xFF, 0xFE, 0x00, 0x7A }) },
            { "a capital in the text", Encode($"1:N:{Time}:{Id}") },
            { "three parts", Encode($"1:n:{Time}") },
            { "six parts", Encode($"1:b:0:{Time}:{Id}:0") },
            { "five parts of newest", Encode($"1:n:0:{Time}:{Id}") },
            { "four parts of best", Encode($"1:b:{Time}:{Id}") },
            { "version 2", Encode($"2:n:{Time}:{Id}") },
            { "version 01", Encode($"01:n:{Time}:{Id}") },
            { "order x", Encode($"1:x:{Time}:{Id}") },
            { "order a", Encode($"1:a:{Time}:{Id}") },
            { "an empty order", Encode($"1::{Time}:{Id}") },
            { "a time with a sign", Encode($"1:n:-{Time}:{Id}") },
            { "a time with a plus", Encode($"1:n:+{Time}:{Id}") },
            { "a time with a zero in front", Encode($"1:n:0{Time}:{Id}") },
            { "a time with a letter", Encode($"1:n:63800000000000000a:{Id}") },
            { "a time of 20 digits", Encode($"1:n:{new string('1', 20)}:{Id}") },
            { "a time over its bound", Encode($"1:n:{MaxTicks + 1}:{Id}") },
            { "an empty time", Encode($"1:n::{Id}") },
            { "a rank with a sign", Encode($"1:b:-1:{Time}:{Id}") },
            { "a rank with a zero in front", Encode($"1:b:01:{Time}:{Id}") },
            { "a rank with a letter", Encode($"1:b:1a:{Time}:{Id}") },
            { "a rank of 20 digits", Encode($"1:b:{new string('1', 20)}:{Time}:{Id}") },
            { "a rank over its bound", Encode($"1:b:9223372036854775808:{Time}:{Id}") },
            { "an ID with capitals", Encode($"1:n:{Time}:{new string('A', 32)}") },
            { "an ID with hyphens", Encode($"1:n:{Time}:{Guid.Empty:D}") },
            { "an ID of 31 digits", Encode($"1:n:{Time}:{new string('a', 31)}") },
            { "an ID of 33 digits", Encode($"1:n:{Time}:{new string('a', 33)}") },
            { "a second spelling", SecondSpelling(valid) },
        };
        return data;
    }

    /// <summary>
    /// The same bytes, spelt with the unused low bits of the last character set: a decoder that
    /// ignores those bits reads the same cursor.
    /// </summary>
    private static string SecondSpelling(string cursor)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        Assert.NotEqual(0, cursor.Length % 4);
        var last = alphabet.IndexOf(cursor[^1]);
        var other = cursor[..^1] + alphabet[last ^ 1];
        return other;
    }

    [Theory]
    [MemberData(nameof(Unreadable))]
    public async Task T11_30_ACursorThatCannotBeRead_IsRefusedWithRow21_AndSendsNoStatementOfSearch(string way, string cursor)
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        Assert.False(string.IsNullOrEmpty(way));
        foreach (var sort in new[] { "", "&sort=best" })
        {
            _factory.CommandCounter.Reset();
            await AssertRefusedAsync(searcher.Client, Url("lamp", sort + "&cursor=" + Uri.EscapeDataString(cursor)), ListingSearch.CursorMessage);
            Assert.Empty(SearchStatements(_factory.CommandCounter.Statements));
        }
    }

    [Fact]
    public void T11_30_TheSecondSpelling_DecodesToTheSameBytes_SoOnlyTheRecodingCheckRefusesIt()
    {
        var valid = Encode($"1:n:{Time}:{Id}");
        var other = SecondSpelling(valid);
        Assert.NotEqual(valid, other);
        var standard = other.Replace('-', '+').Replace('_', '/');
        standard += new string('=', (4 - standard.Length % 4) % 4);
        var bytes = new byte[standard.Length];
        if (Convert.TryFromBase64String(standard, bytes, out var written))
            Assert.Equal($"1:n:{Time}:{Id}", System.Text.Encoding.ASCII.GetString(bytes, 0, written));
        Assert.False(ListingSearch.Cursor.TryDecode(other, out _));
        Assert.True(ListingSearch.Cursor.TryDecode(valid, out var place));
        Assert.Equal('n', place!.Order);
    }

    [Fact]
    public async Task T11_30_ARankOf0AndATimeOf0_AreRead_AndACursorOfTheOtherOrder_IsRefusedWithRow22()
    {
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();

        await OkAsync(searcher.Client, Url(word, "&sort=best&cursor=" + Encode($"1:b:0:{Time}:{Id}")));
        await OkAsync(searcher.Client, Url(word, "&cursor=" + Encode($"1:n:0:{Id}")));
        await OkAsync(searcher.Client, Url(word, "&sort=best&cursor=" + Encode($"1:b:5:0:{Id}")));

        var newest = Encode($"1:n:{Time}:{Id}");
        var best = Encode($"1:b:0:{Time}:{Id}");
        foreach (var url in new[] { Url(word, "&sort=best&cursor=" + newest), Url(word, "&sort=newest&cursor=" + best), Url(word, "&cursor=" + best) })
        {
            _factory.CommandCounter.Reset();
            await AssertRefusedAsync(searcher.Client, url, ListingSearch.CursorOrderMessage);
            Assert.Empty(SearchStatements(_factory.CommandCounter.Statements));
        }
    }

    // ---- T11-31 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_31_CursorsBuiltByHand_AreAnswered200_AndNeverBringBackAListingThatIsNotShown()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var shown = await CreateListingAsync(owner.Client, $"{word} shown");
        var paused = await CreateListingAsync(owner.Client, $"{word} paused");
        await PauseOkAsync(owner.Client, paused);
        var removed = await CreateListingAsync(owner.Client, $"{word} removed");
        await RemoveOkAsync(owner.Client, removed);
        var own = await CreateListingAsync(searcher.Client, $"{word} own");
        var hidden = new[] { paused, removed, own };

        var future = new DateTimeOffset(9000, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        var yearOne = new DateTimeOffset(1, 6, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        var cursors = new List<(string Sort, string Cursor)>();
        foreach (var id in new[] { Guid.NewGuid(), paused, removed, own, shown })
        {
            cursors.Add(("newest", Encode($"1:n:{future}:{id:N}")));
            cursors.Add(("newest", Encode($"1:n:{MaxTicks}:{id:N}")));
            cursors.Add(("newest", Encode($"1:n:{yearOne}:{id:N}")));
            cursors.Add(("best", Encode($"1:b:{long.MaxValue}:{future}:{id:N}")));
            cursors.Add(("best", Encode($"1:b:{long.MaxValue}:{MaxTicks}:{id:N}")));
            cursors.Add(("best", Encode($"1:b:0:{future}:{id:N}")));
            cursors.Add(("best", Encode($"1:b:0:{yearOne}:{id:N}")));
        }

        foreach (var (sort, cursor) in cursors)
        {
            var found = Ids(await OkAsync(searcher.Client, Url(word, "&sort=" + sort + "&cursor=" + cursor)));
            Assert.DoesNotContain(found, hidden.Contains);
            Assert.True(found.Count == 0 || found.SequenceEqual(new[] { shown }), string.Join(',', found));
        }

        // A place after every listing, in each order, gives every shown listing.
        Assert.Equal(new[] { shown }, Ids(await OkAsync(searcher.Client, Url(word, "&cursor=" + Encode($"1:n:{future}:{Id}")))));
        Assert.Equal(new[] { shown }, Ids(await OkAsync(searcher.Client, Url(word, "&sort=best&cursor=" + Encode($"1:b:{long.MaxValue}:{future}:{Id}")))));
        // A place before every listing gives none.
        Assert.Empty(Ids(await OkAsync(searcher.Client, Url(word, "&cursor=" + Encode($"1:n:{yearOne}:{Id}")))));

        // A cursor sent with another q gives a page of that other search, from the same place.
        var other = Word();
        var otherOld = await CreateListingAsync(owner.Client, $"{other} old");
        var otherNew = await CreateListingAsync(owner.Client, $"{other} new");
        var page = await OkAsync(searcher.Client, Url(word, "&limit=1"));
        Assert.Equal(new[] { shown }, Ids(page));
        var cursorOfWord = Encode($"1:n:{future}:{Id}");
        Assert.Equal(new[] { otherNew, otherOld }, Ids(await OkAsync(searcher.Client, Url(other, "&cursor=" + cursorOfWord))));
        var atOtherNew = await ReadAsync(_factory, db => db.Artifacts.AsNoTracking().Where(a => a.Id == otherNew).Select(a => a.CreatedAt).SingleAsync());
        Assert.Equal(new[] { otherOld }, Ids(await OkAsync(searcher.Client,
            Url(other, "&cursor=" + Encode($"1:n:{atOtherNew.UtcTicks}:{otherNew:N}")))));
    }

    // ---- T11-32 -------------------------------------------------------------------------------

    [PostgresOnlyFact(PostgresOnly)]
    public async Task T11_32_OnPostgres_TheCursorsTime_IsTheStoredTime_NotTheOneInMemory_AndTheWalkMissesAndRepeatsNone()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();

        // Three listings whose times in memory have digits finer than a microsecond: PostgreSQL
        // keeps each to the microsecond. Two of them share their stored time.
        var times = new[] { "2026-11-03T10:00:00.1234567Z", "2026-11-03T10:00:00.1234568Z", "2026-11-03T10:00:00.9999994Z" };
        var ids = new List<Guid>();
        await ReadAsync(_factory, async db =>
        {
            foreach (var time in times)
            {
                var id = Guid.NewGuid();
                ids.Add(id);
                await Dealoware.Api.Tests.ListingSearchSupport.InsertAsThePreviousReleaseAsync(db, id, owner.Sub, $"{word} item", createdAt: time);
            }

            await Dealoware.Api.Tests.ListingSearchSupport.SettleAsync(db);
            return 0;
        });

        var walked = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await OkAsync(searcher.Client, Url(word, "&limit=1" + (cursor is null ? string.Empty : "&cursor=" + cursor)));
            var id = Assert.Single(Ids(page));
            walked.Add(id);
            cursor = Next(page);
            if (cursor is null)
                break;

            var stored = await ReadAsync(_factory, db => db.Database
                .SqlQueryRaw<long>(
                    "SELECT (extract(epoch FROM \"CreatedAt\") * 1000000)::bigint AS \"Value\" FROM \"Artifacts\" WHERE \"Id\" = {0}", id)
                .SingleAsync());
            var storedTicks = DateTimeOffset.UnixEpoch.UtcTicks + stored * 10;
            var inMemory = DateTimeOffset.Parse(times[ids.IndexOf(id)], CultureInfo.InvariantCulture).UtcTicks;
            Assert.NotEqual(inMemory, storedTicks);
            Assert.Equal($"1:n:{storedTicks}:{id:N}", Decode(cursor));
        } while (true);

        Assert.Equal(ids.Order(), walked.Order());
        Assert.Equal(ids[2], walked[0]);
    }
}

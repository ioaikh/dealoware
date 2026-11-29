using System.Globalization;
using System.Net;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §4: who is shown. Not the caller's own listings (T11-06), only Active listings
/// that are not removed (T11-07, but its filter clause, which is T11d's), and never an owner
/// (T11-08), in both orders and on every page. T11-09 is the seven existing tests that now
/// search as a second participant. T11d adds T11-07's filter clause. Runs on SQLite, and in the PostgreSQL CI job, which runs
/// this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchWhoTests : IClassFixture<ListingSearchWebApplicationFactory>, IClassFixture<ListingSearchSlowFactory>, IDisposable
{
    private static readonly string[] Sorts = ["newest", "best"];

    private readonly ListingSearchWebApplicationFactory _factory;
    private readonly ListingSearchSlowFactory _hooked;

    public ListingSearchWhoTests(ListingSearchWebApplicationFactory factory, ListingSearchSlowFactory hooked)
    {
        _factory = factory;
        _hooked = hooked;
        _hooked.Hook.Reset();
    }

    public void Dispose() => _hooked.Hook.Reset();

    [Fact]
    public async Task T11_06_EachParticipant_FindsTheOthersListings_AndNeverTheirOwn_WithAKeyAndAToken_InBothOrders_OnEveryPage()
    {
        var a = await RegisterAsync(_factory, "a");
        var b = await RegisterAsync(_factory, "b");
        var word = Word();
        var ofA = new List<Guid>();
        var ofB = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ofA.Add(await CreateListingAsync(a.Client, $"{word} lamp {i}"));
            ofB.Add(await CreateListingAsync(b.Client, $"{word} lamp {i}"));
        }

        foreach (var (party, others) in new[] { (a, ofB), (b, ofA) })
        {
            foreach (var client in new[] { party.Client, await TokenClientAsync(_factory, party) })
            {
                foreach (var sort in Sorts)
                {
                    var pages = await WalkAsync(client, Url(word, "&sort=" + sort), limit: 1);
                    Assert.All(pages.Take(3), page => Assert.Single(page));
                    Assert.Equal(others.Order(), pages.SelectMany(p => p).Order());
                }
            }
        }
    }

    [Fact]
    public async Task T11_07_OnlyActiveListingsThatAreNotRemoved_AreShown_InBothOrders_AndOnLaterPages()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();

        // Two Active listings, with one in each other status made between them, so that a walk
        // of one listing a page meets each of them on a later page.
        var first = await CreateListingAsync(owner.Client, $"{word} first");
        var hidden = new List<Guid>();
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved, ListingStatus.Completed })
        {
            var id = await CreateListingAsync(owner.Client, $"{word} {status}");
            await SetStatusAsync(_factory, id, status);
            hidden.Add(id);
        }

        var removed = await CreateListingAsync(owner.Client, $"{word} removed");
        await SetRemovedAsync(_factory, removed);
        hidden.Add(removed);
        var removedAndPaused = await CreateListingAsync(owner.Client, $"{word} removed and paused");
        await SetStatusAsync(_factory, removedAndPaused, ListingStatus.Paused);
        await SetRemovedAsync(_factory, removedAndPaused);
        hidden.Add(removedAndPaused);
        var last = await CreateListingAsync(owner.Client, $"{word} last");

        foreach (var sort in Sorts)
        {
            Assert.Equal(new[] { last, first }, Ids(await OkAsync(searcher.Client, Url(word, "&sort=" + sort))));
            var pages = await WalkAsync(searcher.Client, Url(word, "&sort=" + sort), limit: 1);
            Assert.Equal(new[] { last, first }, pages.SelectMany(p => p));
            Assert.DoesNotContain(pages.SelectMany(p => p), hidden.Contains);
        }
    }

    /// <summary>
    /// Spec §4 ("every statement that reads a listing for the answer applies all four rules")
    /// and §8.2, rule 7: a listing that stops being shown after the find (statement 2) and
    /// before the page is loaded is not on the page, so the page holds fewer than <c>limit</c>;
    /// the cursor is still made from what the find returned, so it names that listing's place,
    /// and the next page goes on from there with the listings that remain.
    /// </summary>
    [Theory]
    [InlineData("paused")]
    [InlineData("removed")]
    [InlineData("moved to the caller")]
    public async Task T11_07_AListingThatStopsBeingShown_BetweenTheFindAndTheLoad_IsLeftOutOfItsPage_AndTheCursorStillNamesItsPlace(string change)
    {
        var owner = await RegisterAsync(_hooked, "owner");
        var searcher = await RegisterAsync(_hooked, "searcher");
        var session = await AdminSessionAsync(_hooked);
        foreach (var sort in Sorts)
        {
            var word = Word();
            var ids = new List<Guid>();
            for (var i = 0; i < 4; i++)
                ids.Add(await CreateListingAsync(owner.Client, $"{word} item {i}"));

            // Newest first: ids[3], ids[2], ids[1], ids[0]. The page of 2 ends with ids[2], which
            // changes just before the first statement that loads the page.
            var last = ids[2];
            _hooked.Hook.When = SlowSearchStatements.IsLoad;
            _hooked.Hook.Action = change switch
            {
                "paused" => () => PauseOkAsync(owner.Client, last),
                "removed" => () => RemoveOkAsync(owner.Client, last),
                _ => async () =>
                {
                    using var moved = await AdminSendAsync(_hooked, HttpMethod.Patch, $"/admin/api/artifacts/{last}", session,
                        JsonSerializer.Serialize(new { ownerParticipantId = searcher.Sub }), await AdminETagAsync(_hooked, session, last));
                    Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
                },
            };

            var page = await OkAsync(searcher.Client, Url(word, "&limit=2&sort=" + sort));
            Assert.Equal(1, _hooked.Hook.Ran);
            _hooked.Hook.Reset();
            Assert.Equal(new[] { ids[3] }, Ids(page));
            Assert.Equal(1, page.GetProperty("totalCount").GetInt32());

            var stored = await ReadAsync(_hooked, db => db.Artifacts.AsNoTracking().Where(a => a.Id == last).Select(a => a.CreatedAt).SingleAsync());
            var time = stored.UtcTicks.ToString(CultureInfo.InvariantCulture);
            var cursor = Next(page);
            Assert.NotNull(cursor);
            if (sort == "best")
            {
                // The rank is the find's own: PostgreSQL's (T11c), 0 on SQLite. The place is the
                // hidden listing's stored time and ID.
                var parts = Decode(cursor!).Split(':', 3);
                Assert.Equal("1", parts[0]);
                Assert.Equal("b", parts[1]);
                var rest = parts[2].Split(':', 2);
                var rank = long.Parse(rest[0], CultureInfo.InvariantCulture);
                if (ListingSearchDatabase.OnPostgres)
                    Assert.True(rank > 0, $"rank {rank}");
                else
                    Assert.Equal(0, rank);
                Assert.Equal($"{time}:{last:N}", rest[1]);
            }
            else
            {
                Assert.Equal($"1:n:{time}:{last:N}", Decode(cursor!));
            }

            var next = await OkAsync(searcher.Client, Url(word, "&limit=2&sort=" + sort + "&cursor=" + cursor));
            Assert.Equal(new[] { ids[1], ids[0] }, Ids(next));
            Assert.Null(Next(next));
        }
    }

    [Fact]
    public async Task T11_08_NoPageNoRefusalAndNoCursor_HoldsAnOwner()
    {
        var a = await RegisterAsync(_factory, "a");
        var b = await RegisterAsync(_factory, "b");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        for (var i = 0; i < 3; i++)
        {
            await CreateListingAsync(a.Client, $"{word} by a {i}");
            await CreateListingAsync(b.Client, $"{word} by b {i}");
        }

        var owners = new[] { a.Sub, b.Sub };
        foreach (var sort in Sorts)
        {
            string? cursor = null;
            var seen = 0;
            do
            {
                using var response = await searcher.Client.GetAsync(
                    Url(word, "&limit=2&sort=" + sort + (cursor is null ? string.Empty : "&cursor=" + cursor)));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync();
                AssertNoOwner(body, owners);
                var page = System.Text.Json.JsonDocument.Parse(body).RootElement;
                seen += Ids(page).Count;
                cursor = Next(page);
                if (cursor is not null)
                    AssertNoOwner(Decode(cursor), owners);
            } while (cursor is not null);

            Assert.Equal(6, seen);
        }

        // Nor does a refusal.
        foreach (var url in new[] { Url(word, "&sort=oldest"), Url(word, "&cursor=!!!"), Url(new string('a', 201)) })
        {
            using var response = await searcher.Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            AssertNoOwner(await response.Content.ReadAsStringAsync(), owners);
        }
    }

    // ---- T11d: T11-07's filter clause --------------------------------------------------------------

    [Fact]
    public async Task T11_07_WithEachFilterSet_OnlyActiveListingsThatAreNotRemoved_AreShown_InBothOrders_AndOnLaterPages()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var fields = ListingSearchFilterCalls.Full;

        // As above, each listing held by every filter.
        var first = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{word} first", fields);
        var hidden = new List<Guid>();
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved, ListingStatus.Completed })
        {
            var id = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{word} {status}", fields);
            await SetStatusAsync(_factory, id, status);
            hidden.Add(id);
        }

        var removed = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{word} removed", fields);
        await SetRemovedAsync(_factory, removed);
        hidden.Add(removed);
        var own = await ListingSearchFilterCalls.CreateWithAsync(searcher.Client, $"{word} own", fields);
        hidden.Add(own);
        var last = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{word} last", fields);

        foreach (var filter in ListingSearchFilterCalls.EachFilter.Append(ListingSearchFilterCalls.AllFilters))
        {
            foreach (var sort in Sorts)
            {
                Assert.Equal(new[] { last, first }, Ids(await OkAsync(searcher.Client, Url(word, filter + "&sort=" + sort))));
                var pages = await WalkAsync(searcher.Client, Url(word, filter + "&sort=" + sort), limit: 1);
                Assert.Equal(new[] { last, first }, pages.SelectMany(p => p));
                Assert.DoesNotContain(pages.SelectMany(p => p), hidden.Contains);
            }
        }
    }

    private static void AssertNoOwner(string text, IEnumerable<string> owners)
    {
        Assert.DoesNotContain("ownerParticipantId", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("participant:", text, StringComparison.OrdinalIgnoreCase);
        foreach (var owner in owners)
            Assert.DoesNotContain(owner, text, StringComparison.OrdinalIgnoreCase);
    }
}

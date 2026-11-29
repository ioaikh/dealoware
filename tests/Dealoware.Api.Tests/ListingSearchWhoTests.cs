using System.Net;
using Dealoware.Domain.Artifacts;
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
public class ListingSearchWhoTests : IClassFixture<ListingSearchWebApplicationFactory>
{
    private static readonly string[] Sorts = ["newest", "best"];

    private readonly ListingSearchWebApplicationFactory _factory;

    public ListingSearchWhoTests(ListingSearchWebApplicationFactory factory)
    {
        _factory = factory;
    }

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

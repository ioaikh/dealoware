using System.Net;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-10 (E6.7, task document 3.3): nobody finds the listings of a suspended or a removed owner: not
/// in search, its count or its pages, in both orders; not through the assistant doorway
/// (<c>get_listing</c>, <c>list_artifacts</c>); not in the default-strategy read. The listings keep
/// their status, so the reinstatement brings back those that were shown and no other. Runs on both
/// databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionSearchTests
{
    private static readonly string[] Sorts = ["newest", "best"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T24_10_TheListingsOfASuspendedOrARemovedOwner_AreNowhere_AndReturnWithTheirStatus(bool removed)
    {
        await using var host = new PlatformTestHost();
        var owner = await PartyAsync(host, "owner");
        var other = await PartyAsync(host, "other");
        var searcher = await PartyAsync(host, "searcher");
        var word = Word();

        // Shown: three of the owner's, with two of another owner's between them. Not shown anyway: a
        // paused and a removed one of the owner's.
        var ofOwner = new List<Guid>();
        var ofOther = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ofOwner.Add(await CreateListingAsync(owner.Client, $"{word} bike {i}"));
            if (i < 2)
                ofOther.Add(await CreateListingAsync(other.Client, $"{word} lamp {i}"));
        }

        var paused = await CreateListingAsync(owner.Client, $"{word} paused");
        await PauseOkAsync(owner.Client, paused);
        var gone = await CreateListingAsync(owner.Client, $"{word} gone");
        await RemoveOkAsync(owner.Client, gone);
        var all = ofOwner.Concat(ofOther).Order().ToList();

        await AssertShownAsync(all, notShown: [paused, gone]);

        if (removed)
            await SetDeletedAsync(DateTimeOffset.UtcNow);
        else
            await SuspendAsync(host, owner.Sub);
        await AssertShownAsync(ofOther, notShown: [.. ofOwner, paused, gone]);

        // Their status is as it was, the paused one's too.
        foreach (var id in ofOwner)
            Assert.Equal(ListingStatus.Active, (await ListingAsync(host, id)).StoredStatus);
        Assert.Equal(ListingStatus.Paused, (await ListingAsync(host, paused)).StoredStatus);

        if (removed)
            await SetDeletedAsync(null);
        else
            await ReinstateAsync(host, owner.Sub);
        await AssertShownAsync(all, notShown: [paused, gone]);

        Task SetDeletedAsync(DateTimeOffset? at)
            => ReadAsync(host, db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, at)));

        async Task AssertShownAsync(IReadOnlyList<Guid> shown, IReadOnlyList<Guid> notShown)
        {
            foreach (var sort in Sorts)
            {
                // One page, its count, and page by page.
                var page = await ListingSearchCalls.OkAsync(searcher.Client, Url(word, "&sort=" + sort));
                Assert.Equal(shown.Order(), Ids(page).Order());
                Assert.Equal(shown.Count, page.GetProperty("totalCount").GetInt32());
                Assert.Null(Next(page));
                Assert.Equal(shown.Order(), (await WalkAsync(searcher.Client, Url(word, "&sort=" + sort), limit: 1)).SelectMany(p => p).Order());
            }

            // The doorway: the list, and each listing by its ID.
            var listed = FieldsOf(await ReadOkAsync(searcher.Assistant, "list_artifacts", new { q = word }))
                .Where(f => f.Name.StartsWith("items.", StringComparison.Ordinal) && f.Name.EndsWith(".id", StringComparison.Ordinal) && f.Name.Count(c => c == '.') == 2)
                .Select(f => f.Value.GetGuid());
            Assert.Equal(shown.Order(), listed.Order());
            foreach (var id in shown)
            {
                await ReadOkAsync(searcher.Assistant, "get_listing", new { artifactId = id });
                Assert.Equal(HttpStatusCode.OK, await DefaultStrategyAsync(id));
            }

            foreach (var id in notShown)
            {
                using var refused = await InvokeAsync(searcher.Assistant, "get_listing", new { artifactId = id });
                await AssertNotFoundAsync(refused);
                Assert.Equal(HttpStatusCode.NotFound, await DefaultStrategyAsync(id));
            }
        }

        async Task<HttpStatusCode> DefaultStrategyAsync(Guid listing)
        {
            using var response = await searcher.Client.GetAsync($"/profile/default-strategy?artifactId={listing}");
            return response.StatusCode;
        }
    }

    /// <summary>
    /// The listing of an owner suspended between the find and the load of a page is left out of it, as
    /// a listing paused there is (T11-07): every statement that reads a listing for the answer has the
    /// rule.
    /// </summary>
    [Fact]
    public async Task T24_10_AnOwnerSuspendedBetweenTheFindAndTheLoad_IsLeftOutOfThePage()
    {
        await using var host = new ListingSearchSlowFactory();
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var searcher = await RegisterAsync(host, "searcher");
        foreach (var sort in Sorts)
        {
            var word = Word();
            await CreateListingAsync(owner.Client, $"{word} bike");
            var stays = await CreateListingAsync(other.Client, $"{word} lamp");
            host.Hook.When = SlowSearchStatements.IsLoad;
            host.Hook.Action = () => SuspendAsync(host, owner.Sub);

            var page = await ListingSearchCalls.OkAsync(searcher.Client, Url(word, "&sort=" + sort));

            Assert.Equal(1, host.Hook.Ran);
            host.Hook.Reset();
            Assert.Equal([stays], Ids(page));
            Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
            await ReinstateAsync(host, owner.Sub);
        }
    }
}

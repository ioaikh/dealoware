using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.ReportTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-30 and T24-31 (E6.8, task document 3.9): a person blocks another. The blocked one cannot start
/// about their listings, in the words of a paused listing; the other direction, the negotiations that
/// exist and search are as before. Runs on both databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class BlockTests : IClassFixture<SuspensionDealTests.Host>
{
    private readonly PlatformTestHost _host;

    public BlockTests(SuspensionDealTests.Host host)
    {
        _host = host.Engine;
    }

    private static Task<HttpResponseMessage> BlockAsync(HttpClient client, string sub) => client.PostAsJsonAsync("/blocks", new { participantId = sub });

    private static Task<HttpResponseMessage> UnblockAsync(HttpClient client, string sub) => client.DeleteAsync($"/blocks/{Uri.EscapeDataString(sub)}");

    private static async Task<string> TextAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return text;
    }

    private static async Task AssertFaultAsync(Task<HttpResponseMessage> sending, string fault)
    {
        var errors = JsonDocument.Parse(await TextAsync(sending, HttpStatusCode.BadRequest)).RootElement.GetProperty("errors").GetProperty("errors");
        Assert.Equal(fault, Assert.Single(errors.EnumerateArray()).GetString());
    }

    private Task<List<ParticipantBlock>> RowsAsync(string owner)
        => ReadAsync(_host, db => db.ParticipantBlocks.AsNoTracking().Where(b => b.OwnerSub == owner).ToListAsync());

    // ---- T24-30: block, list, unblock -------------------------------------------------------------

    [Fact]
    public async Task T24_30_Block_List_Unblock_TheRowStaysMarked_AndABlockAgainIsANewOne()
    {
        var person = await PlatformPartyAsync(_host);
        var first = await PlatformPartyAsync(_host);
        var second = await PlatformPartyAsync(_host);
        Assert.Equal("[]", await TextAsync(person.Client.GetAsync("/blocks"), HttpStatusCode.OK));

        string one;
        using (var response = await BlockAsync(person.Client, first.Sub))
        {
            one = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            Assert.Null(response.Headers.Location);
            var answer = JsonDocument.Parse(one).RootElement;
            Assert.Equal(["participantId", "createdAt"], answer.EnumerateObject().Select(p => p.Name));
            Assert.Equal(first.Sub, answer.GetProperty("participantId").GetString());
        }

        // Again: the same answer, and nothing new stored.
        Assert.Equal(one, await TextAsync(BlockAsync(person.Client, first.Sub), HttpStatusCode.OK));
        Assert.Single(await RowsAsync(person.Sub));

        var two = await TextAsync(BlockAsync(person.Client, second.Sub), HttpStatusCode.Created);
        // Newest first, each as it was answered.
        Assert.Equal($"[{two},{one}]", await TextAsync(person.Client.GetAsync("/blocks"), HttpStatusCode.OK));

        Assert.Equal(string.Empty, await TextAsync(UnblockAsync(person.Client, first.Sub), HttpStatusCode.NoContent));
        Assert.Equal($"[{two}]", await TextAsync(person.Client.GetAsync("/blocks"), HttpStatusCode.OK));
        // None there, once more, unknown and yourself: the same 204.
        foreach (var sub in new[] { first.Sub, $"participant:{Guid.NewGuid()}", person.Sub, "x" })
            Assert.Equal(string.Empty, await TextAsync(UnblockAsync(person.Client, sub), HttpStatusCode.NoContent));

        // The lifted one is marked, not deleted; a block again is a new row.
        var lifted = Assert.Single(await RowsAsync(person.Sub), r => r.BlockedSub == first.Sub);
        Assert.NotNull(lifted.RemovedAt);
        await TextAsync(BlockAsync(person.Client, first.Sub), HttpStatusCode.Created);
        var rows = (await RowsAsync(person.Sub)).Where(r => r.BlockedSub == first.Sub).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(lifted.RemovedAt, Assert.Single(rows, r => r.RemovedAt is not null).RemovedAt);
    }

    [Fact]
    public async Task T24_30_Yourself_AndEachFaultOfTheBody_Are400_AnUnknownOrRemovedPerson404_AndNothingIsStored()
    {
        var person = await PlatformPartyAsync(_host);
        var gone = await PlatformPartyAsync(_host);
        await ReadAsync(_host, db => db.Participants.Where(p => p.Sub == gone.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, DateTimeOffset.UtcNow)));

        await AssertFaultAsync(BlockAsync(person.Client, person.Sub), BlockEndpoints.Yourself);
        foreach (var body in new[] { "{}", """{"participantId":null}""", """{"participantId":" "}""" })
            await AssertFaultAsync(PostJsonAsync(person.Client, "/blocks", body), BlockEndpoints.ParticipantIdRequired);
        await AssertFaultAsync(PostJsonAsync(person.Client, "/blocks", """{"participantId":"a\u0000b"}"""), Dealoware.Domain.StoredText.NulFault("participantId"));
        foreach (var body in new[] { string.Empty, "null", "[]", """{"participantId":5}""" })
            await AssertStatusAsync(PostJsonAsync(person.Client, "/blocks", body), HttpStatusCode.BadRequest);
        foreach (var sub in new[] { $"participant:{Guid.NewGuid()}", "x", gone.Sub })
            Assert.Equal(string.Empty, await TextAsync(BlockAsync(person.Client, sub), HttpStatusCode.NotFound));
        Assert.Empty(await RowsAsync(person.Sub));

        using var nobody = _host.ClientFrom();
        await AssertStatusAsync(BlockAsync(nobody, person.Sub), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(nobody.GetAsync("/blocks"), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(UnblockAsync(nobody, person.Sub), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task T24_30_AnotherPersonsBlocks_AreNotReachable_NorIsABlockTold()
    {
        var person = await PlatformPartyAsync(_host);
        var blocked = await PlatformPartyAsync(_host);
        var third = await PlatformPartyAsync(_host);
        await TextAsync(BlockAsync(person.Client, blocked.Sub), HttpStatusCode.Created);

        foreach (var other in new[] { blocked, third })
        {
            Assert.Equal("[]", await TextAsync(other.Client.GetAsync("/blocks"), HttpStatusCode.OK));
            // Whatever they send lifts nothing: the block is not theirs.
            foreach (var sub in new[] { blocked.Sub, person.Sub })
                await TextAsync(UnblockAsync(other.Client, sub), HttpStatusCode.NoContent);
        }

        Assert.Null(Assert.Single(await RowsAsync(person.Sub)).RemovedAt);
        // A block back is one of its own.
        await TextAsync(BlockAsync(blocked.Client, person.Sub), HttpStatusCode.Created);
        Assert.Single(await RowsAsync(blocked.Sub));
        Assert.Single(await RowsAsync(person.Sub));
    }

    [Fact]
    public async Task T24_30_TheThousandAndFirstLiveBlock_Is409_ARepeatStillAnswers_AndALiftedOneMakesRoom()
    {
        var person = await PlatformPartyAsync(_host);
        var last = await PlatformPartyAsync(_host);
        var next = await PlatformPartyAsync(_host);
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        var lifted = Enumerable.Range(0, 5).Select(_ => ParticipantBlock.Create(person.Sub, $"participant:{Guid.NewGuid()}", at)).ToList();
        Assert.All(lifted, b => Assert.True(b.Remove(at)));
        await StoreAsync(_host, lifted.Concat(Enumerable.Range(0, 999).Select(_ => ParticipantBlock.Create(person.Sub, $"participant:{Guid.NewGuid()}", at))));

        var thousandth = await TextAsync(BlockAsync(person.Client, last.Sub), HttpStatusCode.Created);
        Assert.Equal(
            """{"error":"You have blocked 1,000 people. Unblock one first."}""",
            await TextAsync(BlockAsync(person.Client, next.Sub), HttpStatusCode.Conflict));
        Assert.Equal(thousandth, await TextAsync(BlockAsync(person.Client, last.Sub), HttpStatusCode.OK));

        // All of them in one answer, the newest first.
        var list = JsonDocument.Parse(await TextAsync(person.Client.GetAsync("/blocks"), HttpStatusCode.OK)).RootElement;
        Assert.Equal(1000, list.GetArrayLength());
        Assert.Equal(last.Sub, list[0].GetProperty("participantId").GetString());

        await TextAsync(UnblockAsync(person.Client, last.Sub), HttpStatusCode.NoContent);
        await TextAsync(BlockAsync(person.Client, next.Sub), HttpStatusCode.Created);
    }

    // ---- T24-31: what a block does, and what it does not -------------------------------------------

    [Fact]
    public async Task T24_31_TheBlockedPersonsStart_Is409_ByteForByteAsAPausedListing_AndAfterTheUnblock201()
    {
        var owner = await PlatformPartyAsync(_host);
        var pausedOwner = await PlatformPartyAsync(_host);
        var blocked = await PlatformPartyAsync(_host);
        var third = await PlatformPartyAsync(_host);
        var listing = await CreateIdAsync(owner.Client);
        var paused = await CreateIdAsync(pausedOwner.Client);
        await SetStatusAsync(_host, paused, ListingStatus.Paused);
        await TextAsync(BlockAsync(owner.Client, blocked.Sub), HttpStatusCode.Created);

        using (var refused = await StartAsync(blocked.Client, listing))
        using (var row8 = await StartAsync(blocked.Client, paused))
        {
            Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (refused.StatusCode, row8.StatusCode));
            Assert.Equal(await row8.Content.ReadAsByteArrayAsync(), await refused.Content.ReadAsByteArrayAsync());
            Assert.Equal(row8.Content.Headers.ContentType?.ToString(), refused.Content.Headers.ContentType?.ToString());
            Assert.Equal(row8.Headers.Select(h => h.Key).Order(), refused.Headers.Select(h => h.Key).Order());
        }

        Assert.Equal(0, await NegotiationCountAsync(_host, listing));

        // Theirs alone: another person starts, and the blocked one starts elsewhere.
        await StartIdAsync(third.Client, listing);
        await StartIdAsync(blocked.Client, await CreateIdAsync(third.Client));

        await TextAsync(UnblockAsync(owner.Client, blocked.Sub), HttpStatusCode.NoContent);
        await StartIdAsync(blocked.Client, listing);
        Assert.Equal(2, await NegotiationCountAsync(_host, listing));
    }

    [Fact]
    public async Task T24_31_TheOtherDirection_TheNegotiationsThatExist_AndSearch_AreUnchanged()
    {
        var owner = await PlatformPartyAsync(_host);
        var blocked = await PlatformPartyAsync(_host);
        var word = "w" + TestIds.Letters(12).ToLowerInvariant();
        var listing = await CreateIdAsync(owner.Client, ListingTestHarness.Body($"{word} bike"));
        var theirs = await CreateIdAsync(blocked.Client);
        var side = await SideAsync(owner, blocked, listing);

        async Task<string[]> SeenAsync() =>
        [
            await TextAsync(blocked.Client.GetAsync($"/search/artifacts?q={word}"), HttpStatusCode.OK),
            await TextAsync(blocked.Client.GetAsync($"/negotiations/{side.Negotiation}"), HttpStatusCode.OK),
            await TextAsync(blocked.Client.GetAsync($"/offers/{side.Offer}"), HttpStatusCode.OK),
            await TextAsync(blocked.Client.GetAsync("/profile"), HttpStatusCode.OK),
        ];
        var before = await SeenAsync();
        Assert.Contains(listing.ToString(), before[0], StringComparison.Ordinal);
        var rows = await SnapshotAsync(_host, listing);
        var mark = await EventTestSupport.MarkAsync(_host);
        await TextAsync(BlockAsync(owner.Client, blocked.Sub), HttpStatusCode.Created);

        Assert.Equal(before, await SeenAsync());
        Assert.Equal(rows, await SnapshotAsync(_host, listing));
        Assert.Equal(mark, await EventTestSupport.MarkAsync(_host));

        // The known limit (3.9): with a live negotiation about the listing, the blocked person gets the
        // paused listing's words where the sentence about that negotiation was.
        using (var again = await StartAsync(blocked.Client, listing))
            await NegotiationStartHelper.AssertErrorAsync(again, HttpStatusCode.Conflict, NegotiationEndpoints.ListingNotTakingNegotiations);

        // Both go on in the negotiation that exists, to its deal.
        var counter = await CreatedIdAsync(CounterAsync(blocked.Client, side.Offer, 450m));
        await OkAsync(AcceptAsync(owner.Client, counter));
        Assert.Equal("Agreed", await StatusReadAsync(blocked.Client, side.Negotiation));

        // And the one who blocked still starts with the one they blocked.
        await StartIdAsync(owner.Client, theirs);
    }
}

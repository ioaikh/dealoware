using System.Net;
using Dealoware.Api.Endpoints;
using Dealoware.Api.Photos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;
using Dealoware.Domain.Speed;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23d (E1.5, task document 3.5, section 7): "uploaded" at work: one photo at a time in each copy and
/// one for each person, two copies at the same photo, a store that is down, absent or never answers, a
/// client that hangs up, and the daily limit.
/// </summary>
[Collection("WebAppTests")]
public class ListingPhotoUploadTests
{
    private static readonly PhotoUploadTimes Quick = PhotoUploadTimes.Default with { Turn = TimeSpan.FromSeconds(1), LookAgain = TimeSpan.FromSeconds(1) };

    private static Task<int> BusyAsync(HttpResponseMessage response)
        => AssertRateLimitedAsync(response, most: ListingPhotoEndpoints.BusyRetryAfterSeconds, error: "photo_busy");

    [Fact]
    public void T23_12_TheTimes_StayUnderTheLoadBalancers60Seconds()
        => Assert.Equal(new PhotoUploadTimes(TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(PhotoUploadTimes.TurnSeconds), TimeSpan.FromSeconds(1)), PhotoUploadTimes.Default);

    [Fact]
    public async Task T23_12_InOneCopy_TheSamePhotoTwice_AndASecondOfTheSamePerson_Answer429AtOnce()
    {
        await using var host = new PhotoHost();
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var (first, second) = (await SentAsync(host, owner.Client, listing), await SentAsync(host, owner.Client, listing));
        var stop = new Stop();
        host.BeforePictures = stop.WaitAsync;

        var writing = UploadedAsync(owner.Client, first);
        await stop.Reached;
        // Not after the 10 seconds another person would wait.
        foreach (var slot in new[] { first, second })
        {
            using var busy = await UploadedAsync(owner.Client, slot).WaitAsync(TimeSpan.FromSeconds(8));
            await BusyAsync(busy);
        }

        Assert.False(writing.IsCompleted);
        stop.Open();
        using (var shown = await writing)
            await AnswerAsync(HttpStatusCode.OK, shown);
        foreach (var slot in new[] { first, second })
        {
            using var after = await UploadedAsync(owner.Client, slot);
            await AnswerAsync(HttpStatusCode.OK, after);
        }

        Assert.Equal((2, 1u), (host.Decoded, (await RowAsync(host, first.Photo)).Version));
        Assert.Equal(Pictures(first.Photo), FilesOf(host, first.Photo));
    }

    [Fact]
    public async Task T23_12_AnotherPersonsPhoto_WaitsForItsTurn_WithItsFileUnread_Then429()
    {
        await using var host = new PhotoHost(null, Quick);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var other = await ListingTestHarness.RegisterAsync(host, "other");
        var first = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        var second = await SentAsync(host, other.Client, await CreateIdAsync(other.Client));
        var read = new List<string>();
        host.Store.Before = (call, name, _) =>
        {
            if (call == HookedPhotoStore.Get)
                read.Add(name);
            return Task.CompletedTask;
        };
        var stop = new Stop();
        host.BeforePictures = stop.WaitAsync;

        var writing = UploadedAsync(owner.Client, first);
        await stop.Reached;
        using (var late = await UploadedAsync(other.Client, second))
            await BusyAsync(late);
        Assert.Equal([PhotoFiles.Original(first.Photo)], read);

        // It waits again, and the turn comes in time.
        var waiting = UploadedAsync(other.Client, second);
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted);
        stop.Open();
        using (var done = await writing)
            await AnswerAsync(HttpStatusCode.OK, done);
        using (var then = await waiting)
            await AnswerAsync(HttpStatusCode.OK, then);
        Assert.Equal([PhotoFiles.Original(first.Photo), PhotoFiles.Original(second.Photo)], read);
    }

    [Fact]
    public async Task T23_12_WhoeverSentNoFile_HoldsNoTurnWhileItLooksAgain_AndTakesOneAnewForAFileThatCame()
    {
        await using var host = new PhotoHost(null, Quick with { LookAgain = TimeSpan.FromSeconds(10) });
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var other = await ListingTestHarness.RegisterAsync(host, "other");
        var absent = await SlotAsync(owner.Client, await CreateIdAsync(owner.Client));
        var second = await SentAsync(host, other.Client, await CreateIdAsync(other.Client));
        var read = new List<string>();
        var missed = new Stop();
        missed.Open();
        host.Store.Before = (call, name, ct) =>
        {
            if (call != HookedPhotoStore.Get)
                return Task.CompletedTask;
            lock (read)
                read.Add(name);
            return name == PhotoFiles.Original(absent.Photo) ? missed.WaitAsync(ct) : Task.CompletedTask;
        };

        var first = UploadedAsync(owner.Client, absent);
        await missed.Reached;
        // A turn held for those 10 seconds would not come within this one's second.
        using (var shown = await UploadedAsync(other.Client, second))
            await AnswerAsync(HttpStatusCode.OK, shown);
        Assert.False(first.IsCompleted);

        Assert.True(host.Store.Files.Upload(absent.Fields, Picture()));
        using (var late = await first)
            await AnswerAsync(HttpStatusCode.OK, late);
        Assert.Equal(new[] { absent, second, absent }.Select(s => PhotoFiles.Original(s.Photo)), read);
    }

    [Fact]
    public async Task T23_12_InTwoCopies_BothAnswerThePhoto_OneRow_TwoFiles()
    {
        await using var host = new PhotoHost();
        await using var copy = new PhotoHost(host);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        using var there = ClientOf(copy, owner);
        var stop = new Stop();
        copy.BeforePictures = stop.WaitAsync;

        // Both have read the file; the first is done before the second has written anything.
        var second = UploadedAsync(there, slot);
        await stop.Reached;
        using (var first = await UploadedAsync(owner.Client, slot))
            await AnswerAsync(HttpStatusCode.OK, first);
        stop.Open();
        using (var answered = await second)
            Assert.Equal(slot.Photo, (await AnswerAsync(HttpStatusCode.OK, answered)).GetProperty("photoId").GetGuid());

        Assert.Equal((1, 1, 1u), (host.Decoded, copy.Decoded, (await RowAsync(host, slot.Photo)).Version));
        Assert.Equal(Pictures(slot.Photo), FilesOf(host, slot.Photo));
        Assert.Equal([slot.Photo], await ListedAsync(there, slot.Listing));
    }

    [Fact]
    public async Task T23_12_TheOtherCopyHasJustDeletedTheOriginal_ThePhotoIsAnsweredAMomentLater()
    {
        await using var host = new PhotoHost();
        await using var copy = new PhotoHost(host);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        using var there = ClientOf(copy, owner);
        // The first copy stands between the delete of the original and the row.
        var stop = new Stop();
        host.Store.Before = async (call, name, ct) =>
        {
            if (call != HookedPhotoStore.Delete)
                return;
            await host.Store.Files.DeleteAsync(name, ct);
            await stop.WaitAsync(ct);
        };
        var missed = new Stop();
        missed.Open();
        copy.Store.Before = (call, _, ct) => call == HookedPhotoStore.Get ? missed.WaitAsync(ct) : Task.CompletedTask;

        var first = UploadedAsync(owner.Client, slot);
        await stop.Reached;
        var second = UploadedAsync(there, slot);
        await missed.Reached;
        stop.Open();

        foreach (var call in new[] { first, second })
        {
            using var response = await call;
            Assert.Equal(slot.Photo, (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("photoId").GetGuid());
        }

        Assert.Equal((0, 1u), (copy.Decoded, (await RowAsync(host, slot.Photo)).Version));
    }

    [Fact]
    public async Task T23_06_ARefusal_NeverMarksAShownPhotoDeleted()
    {
        await using var host = new PhotoHost();
        await using var copy = new PhotoHost(host);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        using var there = ClientOf(copy, owner);
        var stop = new Stop();
        copy.Store.Before = (call, _, ct) => call == HookedPhotoStore.Get ? stop.WaitAsync(ct) : Task.CompletedTask;

        var second = UploadedAsync(there, slot);
        await stop.Reached;
        using (var first = await UploadedAsync(owner.Client, slot))
            await AnswerAsync(HttpStatusCode.OK, first);
        // The address still works, and what comes with it now is no picture.
        Assert.True(host.Store.Files.Upload(slot.Fields, "no picture"u8.ToArray()));
        stop.Open();

        using (var answered = await second)
            Assert.Equal(slot.Photo, (await AnswerAsync(HttpStatusCode.OK, answered)).GetProperty("photoId").GetGuid());
        Assert.Equal((1, null), (copy.Decoded, (await RowAsync(host, slot.Photo)).DeletedAt));
        Assert.Equal(Pictures(slot.Photo), FilesOf(host, slot.Photo));
    }

    [Theory]
    [InlineData(HookedPhotoStore.Get)]
    [InlineData(HookedPhotoStore.Put)]
    [InlineData(HookedPhotoStore.Delete)]
    public async Task T23_13_TheStoreIsDown_Is503_TheSlotStaysOpen_AndTheNextCallWorks(string downAt)
    {
        await using var host = new PhotoHost();
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        host.Store.Before = (call, _, _) => call == downAt ? Task.FromException(Down()) : Task.CompletedTask;

        using (var response = await UploadedAsync(owner.Client, slot))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        }

        Assert.True((await RowAsync(host, slot.Photo)).IsOpen(DateTimeOffset.UtcNow));
        Assert.Empty(await ListAsync(owner.Client, slot.Listing));

        host.Store.Before = null;
        using var next = await UploadedAsync(owner.Client, slot);
        await AnswerAsync(HttpStatusCode.OK, next);
        Assert.Equal(Pictures(slot.Photo), FilesOf(host, slot.Photo));
    }

    [Fact]
    public async Task T23_13_NoFileInTheStore_Is409_AndTheCallAfterTheUploadWorks()
    {
        await using var host = new PhotoHost(null, Quick);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SlotAsync(owner.Client, await CreateIdAsync(owner.Client));

        await RefusedAsync(HttpStatusCode.Conflict, "The photo did not arrive. Send it again.", await UploadedAsync(owner.Client, slot));
        Assert.True(host.Store.Files.Upload(slot.Fields, Picture()));

        using var next = await UploadedAsync(owner.Client, slot);
        await AnswerAsync(HttpStatusCode.OK, next);
    }

    [Fact]
    public async Task T23_13_TheClientHangsUp_TheWorkGoesOn_AndTheNextCallAnswersThePhoto()
    {
        await using var host = new PhotoHost();
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        var stop = new Stop();
        host.BeforePictures = stop.WaitAsync;
        using var client = new CancellationTokenSource();

        var call = UploadedAsync(owner.Client, slot, client.Token);
        await stop.Reached;
        await client.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        stop.Open();

        await UntilAsync(async () => (await RowAsync(host, slot.Photo)).ShownAt is not null, "The photo was not shown.");
        using var next = await UploadedAsync(owner.Client, slot);
        await AnswerAsync(HttpStatusCode.OK, next);
        Assert.Equal(1, host.Decoded);
    }

    [Theory]
    [InlineData(HookedPhotoStore.Get)]
    [InlineData(HookedPhotoStore.Put)]
    public async Task T23_13_AStoreThatNeverAnswers_Is503WhenTheTimeIsOver_AndTheTurnIsFree(string hangsAt)
    {
        await using var host = new PhotoHost(null, PhotoUploadTimes.Default with { All = TimeSpan.FromSeconds(2) });
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));
        host.Store.Before = (call, _, ct) => call == hangsAt ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;

        using (var response = await UploadedAsync(owner.Client, slot))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(host.LogCollector.Lines, l => l.Contains($"{slot.Photo:D}: unavailable (time-over)", StringComparison.Ordinal));
        Assert.True((await RowAsync(host, slot.Photo)).IsOpen(DateTimeOffset.UtcNow));

        host.Store.Before = null;
        using var next = await UploadedAsync(owner.Client, slot);
        await AnswerAsync(HttpStatusCode.OK, next);
    }

    [Fact]
    public async Task T23_13_TheTimeEndsAtTheDeleteOfARefusedFile_TheRefusalIsAnswered()
    {
        await using var host = new PhotoHost(null, PhotoUploadTimes.Default with { All = TimeSpan.FromSeconds(3) });
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client), "no picture"u8.ToArray());
        var hung = new Stop();
        host.Store.Before = (call, _, ct) => call == HookedPhotoStore.Delete ? hung.WaitAsync(ct) : Task.CompletedTask;

        using (var refused = await UploadedAsync(owner.Client, slot))
            Assert.Equal("not-an-image", (await AnswerAsync(HttpStatusCode.BadRequest, refused)).GetProperty("reason").GetString());

        await hung.Reached;
        Assert.NotNull((await RowAsync(host, slot.Photo)).DeletedAt);
        // The file is left to the clean-up.
        Assert.Equal([PhotoFiles.Original(slot.Photo)], FilesOf(host, slot.Photo));
        host.Store.Before = null;
        host.Clock.Move(TimeSpan.FromMinutes(11));
        await CleanUpAsync(host);
        Assert.Empty(FilesOf(host, slot.Photo));
    }

    [Fact]
    public async Task T23_18_APhotoStoppedAtTheTimeLimit_IsRefusedInItsOwnWords_AndFreesItsPlace()
    {
        await using var host = new PhotoHost();
        host.InsteadOfPictures = ReencodedPhoto.Refuse(PhotoFileRefusals.TookTooLong);
        var owner = await ListingTestHarness.RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client));

        using (var refused = await UploadedAsync(owner.Client, slot))
        {
            Assert.Equal(
                """{"error":"This photo took too long to prepare. Please add it again, or use a smaller picture.","reason":"took-too-long"}""",
                (await AnswerAsync(HttpStatusCode.BadRequest, refused)).GetRawText());
        }

        Assert.Contains(host.LogCollector.Lines, l => l.Contains($"{slot.Photo:D}: took-too-long, ", StringComparison.Ordinal));
        Assert.NotNull((await RowAsync(host, slot.Photo)).DeletedAt);
        Assert.Empty(FilesOf(host, slot.Photo));
        // Asked again: the photo is gone, so the same file is not tried a second time in its place.
        using (var again = await UploadedAsync(owner.Client, slot))
            Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(1, host.Decoded);
    }

    /// <summary>A database of its own on PostgreSQL, since the test writes the operator's setting.</summary>
    private sealed class LimitHost() : PhotoHost(SlotsPerDay(SpeedLimit.PhotoSlotsPerDayDefault))
    {
        protected override string? PostgresDatabaseName => "dealoware_ci_photo_limit";
    }

    [Fact]
    public async Task T23_14_The201stSlotIn24Hours_Is429_DeletedOnesCount_AndTheOperatorsChange_CountsAtOnce()
    {
        Assert.Equal(200, SpeedLimit.PhotoSlotsPerDayDefault);
        await using var host = new LimitHost();
        await ClearSpeedSettingsAsync(host);
        try
        {
            var owner = await ListingTestHarness.RegisterAsync(host, "owner");
            var (old, listing) = (await CreateIdAsync(owner.Client), await CreateIdAsync(owner.Client));
            var now = DateTimeOffset.UtcNow;
            await PastSlotsAsync(host, old, owner.Sub, 30, now.AddHours(-24).AddSeconds(-1), shown: true, deleted: true);
            await PastSlotsAsync(host, old, owner.Sub, 1, now.AddHours(-10));
            await PastSlotsAsync(host, old, owner.Sub, 198, now.AddHours(-5), shown: true, deleted: true);

            await SlotAsync(owner.Client, listing);
            await FullAsync(14);

            await SetSpeedSettingAsync(host, SpeedLimit.PhotoSlotsPerDayKey, "201");
            await SlotAsync(owner.Client, listing);
            await FullAsync(14);
            // Lowered: until enough of them are a day old.
            await SetSpeedSettingAsync(host, SpeedLimit.PhotoSlotsPerDayKey, "100");
            await FullAsync(19);

            // Another person has a day of their own.
            var other = await ListingTestHarness.RegisterAsync(host, "other");
            await SlotAsync(other.Client, await CreateIdAsync(other.Client));

            async Task FullAsync(int hours)
            {
                using var refused = await AskAsync(owner.Client, listing);
                Assert.InRange(await AssertRateLimitedAsync(refused, most: 86_400, error: "photo_limit"), hours * 3600 - 120, hours * 3600 + 1);
            }
        }
        finally
        {
            await ClearSpeedSettingsAsync(host);
        }
    }
}

using System.Net;
using Dealoware.Api.Photos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23d (E1.5, task document 3.5, T23-09 and T23-70): the clean-up: what it takes and what it leaves, a
/// photo deleted and a listing removed while the picture is written, what a stop in the middle leaves,
/// a store that is down; and that every write of a photo's row moves its version and its time.
/// </summary>
[Collection("WebAppTests")]
public class ListingPhotoCleanupTests
{
    private static async Task<(ListingParty Owner, Guid Listing)> ListingOfAsync(PhotoHost host)
    {
        var owner = await RegisterAsync(host, "owner");
        return (owner, await CreateIdAsync(owner.Client));
    }

    /// <summary>The photo's files are gone, and its row says since when.</summary>
    private static async Task SweptAsync(PhotoHost host, Guid photo)
    {
        Assert.Empty(FilesOf(host, photo));
        var row = await RowAsync(host, photo);
        Assert.NotNull(row.SweptAt);
        Assert.True(row.DeletedAt <= row.SweptAt);
        Assert.Equal(row.SweptAt, row.UpdatedAt);
    }

    [Fact]
    public async Task T23_09_ItTakesADeletedPhoto_ARemovedListings_AndAnOldSlot_EachAfterItsTime_AndLeavesTheRest()
    {
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        var (kept, deleted) = (await AddAsync(host, owner.Client, listing), await AddAsync(host, owner.Client, listing));
        var never = await SentAsync(host, owner.Client, listing);
        var removed = await CreateIdAsync(owner.Client);
        var with = await AddAsync(host, owner.Client, removed);
        using (var response = await DeleteAsync(owner.Client, listing, deleted))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await SetRemovedAsync(host, removed);

        host.Clock.Move(TimeSpan.FromMinutes(9));
        await CleanUpAsync(host);
        Assert.All([kept, deleted, with], photo => Assert.Equal(Pictures(photo), FilesOf(host, photo)));

        host.Clock.Move(TimeSpan.FromMinutes(2));
        await CleanUpAsync(host);
        await SweptAsync(host, deleted);
        await SweptAsync(host, with);
        Assert.Equal([PhotoFiles.Original(never.Photo)], FilesOf(host, never.Photo));

        host.Clock.Move(TimeSpan.FromMinutes(50));
        await CleanUpAsync(host);
        await SweptAsync(host, never.Photo);
        Assert.Equal(Pictures(kept), FilesOf(host, kept));
        Assert.Null((await RowAsync(host, kept)).DeletedAt);

        // Nothing is left to do, for this copy or the other.
        var version = (await RowAsync(host, deleted)).Version;
        await using var copy = new PhotoHost(host);
        copy.Clock.Move(TimeSpan.FromDays(1));
        await CleanUpAsync(copy);
        Assert.Equal(version, (await RowAsync(host, deleted)).Version);
        Assert.Equal([kept], await ListedAsync(owner.Client, listing));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T23_09_ThePhotoDeleted_OrTheListingRemoved_WhileThePictureIsWritten_ItIsNotShown_AndNoFileIsLeft(bool photoAlone)
    {
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        var slot = await SentAsync(host, owner.Client, listing);
        var stop = new Stop();
        host.BeforePictures = stop.WaitAsync;
        var writing = UploadedAsync(owner.Client, slot);
        await stop.Reached;

        if (photoAlone)
        {
            using var response = await DeleteAsync(owner.Client, listing, slot.Photo);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        else
        {
            await SetRemovedAsync(host, listing);
        }

        stop.Open();
        await NotFoundAsync(await writing);
        Assert.Null((await RowAsync(host, slot.Photo)).ShownAt);
        Assert.Equal(Pictures(slot.Photo), FilesOf(host, slot.Photo));

        host.Clock.Move(TimeSpan.FromMinutes(11));
        await CleanUpAsync(host);
        await SweptAsync(host, slot.Photo);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T23_09_AStopAfterThePicturesAreStored_OrAfterTheOriginalIsDeleted_NotShown_AndNoFileIsLeft(bool originalLeft)
    {
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        var slot = await SentAsync(host, owner.Client, listing);
        // What the engine leaves when it stops at that step.
        foreach (var name in Pictures(slot.Photo))
            await host.Store.Files.PutAsync(name, Picture());
        if (!originalLeft)
            await host.Store.Files.DeleteAsync(PhotoFiles.Original(slot.Photo));

        Assert.Empty(await ListAsync(owner.Client, listing));
        host.Clock.Move(TimeSpan.FromMinutes(61));
        await CleanUpAsync(host);
        await SweptAsync(host, slot.Photo);
        Assert.Empty(await ListAsync(owner.Client, listing));
    }

    [Fact]
    public async Task AStoreThatIsDown_LeavesThePhotosForTheNextPass_AndSaysSoOnce()
    {
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        var photos = new[] { await AddAsync(host, owner.Client, listing), await AddAsync(host, owner.Client, listing) };
        foreach (var photo in photos)
        {
            using var response = await DeleteAsync(owner.Client, listing, photo);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        host.Clock.Move(TimeSpan.FromMinutes(11));
        host.LogCollector.Clear();
        host.Store.Files.Fail = _ => Down();
        await CleanUpAsync(host);
        var line = Assert.Single(host.LogCollector.Lines, l => l.Contains("[Photos] The clean-up failed", StringComparison.Ordinal));
        Assert.Contains("|Warning|", line, StringComparison.Ordinal);
        Assert.Contains("(test-down)", line, StringComparison.Ordinal);
        foreach (var photo in photos)
            Assert.Null((await RowAsync(host, photo)).SweptAt);

        host.Store.Files.Fail = null;
        await CleanUpAsync(host);
        foreach (var photo in photos)
            await SweptAsync(host, photo);
    }

    [Fact]
    public async Task FiveFailuresInARow_EndAPass_AndFewerBetweenTwoThatWork_DoNot()
    {
        Assert.Equal(5, PhotoCleanupService.MostFailures);
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        // On PostgreSQL other tests' photos may be due too: they go first.
        while (await CleanUpAsync(host) > 0)
        {
        }

        await PastSlotsAsync(host, listing, owner.Sub, 10, DateTimeOffset.UtcNow.AddHours(-2), deleted: true);
        var due = await DueAsync();
        Assert.Equal(10, due.Count);
        var works = new HashSet<Guid> { due[4], due[9] };
        var asked = new HashSet<Guid>();
        host.Store.Before = (_, name, _) =>
        {
            var photo = due.Single(id => name.Contains(id.ToString("D"), StringComparison.Ordinal));
            asked.Add(photo);
            return works.Contains(photo) ? Task.CompletedTask : Task.FromException(Down());
        };

        // Eight fail, never five in a row: the pass goes to its end.
        host.LogCollector.Clear();
        Assert.Equal(2, await CleanUpAsync(host));
        Assert.Equal(10, asked.Count);
        Assert.Contains(
            host.LogCollector.Lines,
            l => l.Contains("[Photos] The clean-up failed on 8 photos (test-down) and removed 2", StringComparison.Ordinal));

        // All of the eight left fail: it ends at the fifth.
        asked.Clear();
        Assert.Equal(0, await CleanUpAsync(host));
        Assert.Equal((await DueAsync()).Take(5).Order(), asked.Order());

        async Task<IReadOnlyList<Guid>> DueAsync()
        {
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IListingPhotoRepository>()
                .GetDueForSweepAsync(host.Clock.GetUtcNow(), PhotoCleanupService.MostOfOnePass);
        }
    }

    [Fact]
    public void TheCleanUp_RunsEveryTenMinutes_OnlyWhereThereIsAStore()
    {
        Assert.Equal(TimeSpan.FromMinutes(10), PhotoCleanupService.Interval);
        using var with = new PhotoHost();
        using var without = new SpeedWebApplicationFactory();
        Assert.Single(with.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PhotoCleanupService>());
        Assert.Empty(without.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PhotoCleanupService>());
    }

    [Fact]
    public async Task T23_70_EveryWriteInTheDatabase_MovesTheVersion_AndTheTime()
    {
        await using var host = new PhotoHost();
        var (owner, listing) = await ListingOfAsync(host);
        var at = new DateTimeOffset(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);
        using var scope = host.Services.CreateScope();
        var photos = scope.ServiceProvider.GetRequiredService<IListingPhotoRepository>();

        var (shown, refused, left) = (await NewAsync(), await NewAsync(), await NewAsync());
        await WritesAsync(shown, 1, now => photos.ShowAsync(listing, shown, owner.Sub, 600, 300, now));
        var row = await RowAsync(host, shown);
        Assert.Equal((at.AddMinutes(1), 600, 300), (row.ShownAt, row.Width, row.Height));
        Assert.False(await photos.RefuseAsync(shown, at.AddHours(1)));
        await WritesAsync(shown, 2, now => photos.DeleteForOwnerAsync(listing, shown, owner.Sub, now));
        Assert.False(await photos.ShowAsync(listing, shown, owner.Sub, 1, 1, at.AddHours(1)));
        await WritesAsync(shown, 3, now => photos.SweepAsync(shown, now));
        Assert.Equal((at.AddMinutes(2), at.AddMinutes(3)), ((await RowAsync(host, shown)).DeletedAt, (await RowAsync(host, shown)).SweptAt));

        await WritesAsync(refused, 1, now => photos.RefuseAsync(refused, now));
        Assert.Equal(at.AddMinutes(1), (await RowAsync(host, refused)).DeletedAt);
        await WritesAsync(left, 1, now => photos.SweepAsync(left, now));
        Assert.Equal(at.AddMinutes(1), (await RowAsync(host, left)).DeletedAt);

        async Task<Guid> NewAsync()
        {
            var photo = ListingPhoto.Slot(listing, owner.Sub, at);
            await host.ReadAsync(db =>
            {
                db.ListingPhotos.Add(photo);
                return db.SaveChangesAsync();
            });
            return photo.Id;
        }

        // Each write changes the row once: the same again changes nothing.
        async Task WritesAsync(Guid photo, uint version, Func<DateTimeOffset, Task<bool>> write)
        {
            var now = at.AddMinutes(version);
            Assert.True(await write(now));
            Assert.False(await write(at.AddDays(1)));
            var after = await RowAsync(host, photo);
            Assert.Equal((version, now), (after.Version, after.UpdatedAt));
        }
    }
}

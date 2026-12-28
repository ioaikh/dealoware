using System.Net;
using Dealoware.Domain.Artifacts;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23d (task document 3.3, 3.5): the photo races that PostgreSQL's row locks settle: slots asked for at
/// once at nine photos, "uploaded" in two copies at once, and a delete against it. On PostgreSQL only
/// (<see cref="PostgresOnlyFactAttribute"/>); that CI job runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingPhotoRacePostgresTests
{
    [PostgresOnlyFact]
    public async Task T23_02_SixSlotsAtOnce_AtNinePhotos_GiveOne()
    {
        await using var host = new PhotoHost();
        var owner = await RegisterAsync(host, "owner");
        for (var round = 0; round < 3; round++)
        {
            var listing = await CreateIdAsync(owner.Client);
            await PastSlotsAsync(host, listing, owner.Sub, 9, DateTimeOffset.UtcNow.AddDays(-2), shown: true);

            var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => AskAsync(owner.Client, listing)));

            Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
            Assert.Equal(5, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
            foreach (var answer in answers)
                answer.Dispose();
        }
    }

    [PostgresOnlyFact]
    public async Task T23_12_UploadedInTwoCopiesAtOnce_BothAnswerThePhoto_OneRow_TwoFiles()
    {
        await using var host = new PhotoHost();
        await using var copy = new PhotoHost(host);
        var owner = await RegisterAsync(host, "owner");
        using var there = ClientOf(copy, owner);
        var listing = await CreateIdAsync(owner.Client);
        for (var round = 0; round < 5; round++)
        {
            var slot = await SentAsync(host, owner.Client, listing);

            foreach (var response in await Task.WhenAll(UploadedAsync(owner.Client, slot), UploadedAsync(there, slot)))
            {
                using (response)
                    Assert.Equal(slot.Photo, (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("photoId").GetGuid());
            }

            Assert.Equal(1u, (await RowAsync(host, slot.Photo)).Version);
            Assert.Equal(Pictures(slot.Photo), FilesOf(host, slot.Photo));
        }
    }

    [PostgresOnlyFact]
    public async Task T23_09_ADeleteAtTheSameMoment_AlwaysWins()
    {
        await using var host = new PhotoHost();
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        for (var round = 0; round < 5; round++)
        {
            var slot = await SentAsync(host, owner.Client, listing);
            var uploading = UploadedAsync(owner.Client, slot);
            using (var deleted = await DeleteAsync(owner.Client, listing, slot.Photo))
                Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using (var uploaded = await uploading)
                Assert.Contains(uploaded.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound });

            Assert.NotNull((await RowAsync(host, slot.Photo)).DeletedAt);
            Assert.Empty(await ListAsync(owner.Client, listing));
        }
    }
}

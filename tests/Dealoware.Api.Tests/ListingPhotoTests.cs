using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Photos;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23d (E1.5, task document 3.3, 3.4, section 7): the photo routes: a photo from its slot to every
/// answer that shows it, what is refused and in which words, who sees it, and that a photo touches
/// neither the listing's versions nor its offers. "Uploaded" at work is <see cref="ListingPhotoUploadTests"/>'s,
/// the clean-up <see cref="ListingPhotoCleanupTests"/>'s. CI runs them on both databases by their name.
/// </summary>
[Collection("WebAppTests")]
public class ListingPhotoTests(PhotoHost host) : IClassFixture<PhotoHost>
{
    private static readonly string[] Members = ["photoId", "cover", "large", "small", "expiresAt"];

    /// <summary>A photo's answer without its addresses, which are new each time.</summary>
    private static string Shape(JsonElement photo)
    {
        Assert.Equal(Members, photo.EnumerateObject().Select(p => p.Name));
        return $"{photo.GetProperty("photoId")} {photo.GetProperty("cover")} {Size("large")} {Size("small")}";

        string Size(string picture)
        {
            var part = photo.GetProperty(picture);
            Assert.Equal(["url", "width", "height"], part.EnumerateObject().Select(p => p.Name));
            return $"{part.GetProperty("width")}x{part.GetProperty("height")}";
        }
    }

    private static async Task<JsonElement> FoundAsync(HttpClient caller, string word, Guid listing)
    {
        using var response = await caller.GetAsync($"/search/artifacts?q={word}");
        return Assert.Single(
            (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("results").EnumerateArray().ToArray(),
            r => r.GetProperty("id").GetGuid() == listing);
    }

    private static async Task<JsonElement> OwnAsync(HttpClient owner, Guid listing)
    {
        using var response = await owner.GetAsync($"/artifacts/{listing}");
        return (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("photos");
    }

    [Fact]
    public async Task T23_01_APhoto_FromItsSlot_ToTheOwnersAnswers_AnotherCallersList_AndTheSearch()
    {
        // With the engine's own decoder, in its own process.
        await using var engine = new PhotoHost { WithTheRealDecoder = true };
        var owner = await RegisterAsync(engine, "owner");
        var other = await RegisterAsync(engine, "other");
        var word = "photo" + TestIds.Letters(12);
        var created = await CreateAsync(owner.Client, Body(word));
        var listing = created.GetProperty("id").GetGuid();
        Assert.Empty(created.GetProperty("photos").EnumerateArray());

        var slot = await SlotAsync(owner.Client, listing);
        Assert.Equal(["photoId", "upload"], slot.Answer.EnumerateObject().Select(p => p.Name));
        var upload = slot.Answer.GetProperty("upload");
        Assert.Equal(["url", "fields", "expiresAt"], upload.EnumerateObject().Select(p => p.Name));
        Assert.InRange(upload.GetProperty("expiresAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(9), DateTimeOffset.UtcNow.AddMinutes(10));
        Assert.True(engine.Store.Files.Upload(slot.Fields, Picture(3000, 1500)));

        using var response = await UploadedAsync(owner.Client, slot);
        // What the engine says of its decoder: on a busy machine it may have run out of its time.
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"{(int)response.StatusCode}: {string.Join(" / ", engine.LogCollector.Lines.Where(l => l.Contains("[Photos]", StringComparison.Ordinal)))}");
        var photo = await AnswerAsync(HttpStatusCode.OK, response);
        Assert.Equal($"{slot.Photo} True 2048x1024 480x240", Shape(photo));
        Assert.InRange(photo.GetProperty("expiresAt").GetDateTimeOffset(), DateTimeOffset.UtcNow.AddMinutes(9), DateTimeOffset.UtcNow.AddMinutes(10));
        foreach (var (picture, width, height) in new[] { ("large", 2048, 1024), ("small", 480, 240) })
        {
            var file = engine.Store.Files.Open(photo.GetProperty(picture).GetProperty("url").GetString()!);
            Assert.Equal(PhotoHeader.Jpeg, PhotoHeader.TypeOf(file));
            var size = SKBitmap.DecodeBounds(file);
            Assert.Equal((width, height), (size.Width, size.Height));
        }

        // The original is gone, and the same call again answers the same.
        Assert.Equal(Pictures(slot.Photo), FilesOf(engine, slot.Photo));
        using (var again = await UploadedAsync(owner.Client, slot))
            Assert.Equal(Shape(photo), Shape(await AnswerAsync(HttpStatusCode.OK, again)));

        // A second one stands after it and is no cover.
        var second = await AddAsync(engine, owner.Client, listing, Picture(300, 400));
        string[] both = [Shape(photo), $"{second} False 300x400 300x400"];
        Assert.Equal(both, (await ListAsync(owner.Client, listing)).Select(Shape));
        Assert.Equal(both, (await ListAsync(other.Client, listing)).Select(Shape));
        Assert.Equal(both, (await OwnAsync(owner.Client, listing)).EnumerateArray().Select(Shape));
        using (var mine = await owner.Client.GetAsync("/artifacts"))
            Assert.Equal(both, (await AnswerAsync(HttpStatusCode.OK, mine))[0].GetProperty("photos").EnumerateArray().Select(Shape));
        Assert.Equal(both, (await EditOkAsync(owner.Client, listing, Body(word, "rent"), 0)).GetProperty("photos").EnumerateArray().Select(Shape));

        var found = await FoundAsync(other.Client, word, listing);
        Assert.Equal(2, found.GetProperty("photoCount").GetInt32());
        Assert.Equal(engine.Store.Files.Open(photo.GetProperty("small").GetProperty("url").GetString()!), engine.Store.Files.Open(found.GetProperty("cover").GetString()!));
    }

    [Fact]
    public async Task T23_02_TheEleventhSlot_Is409_AndAnOldSlot_FreesItsPlace()
    {
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var now = DateTimeOffset.UtcNow;
        await PastSlotsAsync(host, listing, owner.Sub, 8, now.AddDays(-2), shown: true);
        await PastSlotsAsync(host, listing, owner.Sub, 3, now.AddDays(-2), shown: true, deleted: true);
        await PastSlotsAsync(host, listing, owner.Sub, 1, now.AddMinutes(-21));

        var ninth = await SlotAsync(owner.Client, listing);
        await SlotAsync(owner.Client, listing);
        await RefusedAsync(HttpStatusCode.Conflict, "This listing already has 10 photos.", await AskAsync(owner.Client, listing));

        // Too old to start, and for a minute more still counted.
        Assert.True(host.Store.Files.Upload(ninth.Fields, Picture()));
        await AgeAsync(ninth.Photo, TimeSpan.FromMinutes(20));
        await RefusedAsync(HttpStatusCode.Conflict, "This upload has expired. Ask for a new one.", await UploadedAsync(owner.Client, ninth));
        await RefusedAsync(HttpStatusCode.Conflict, ListingPhotoEndpoints.Full, await AskAsync(owner.Client, listing));
        await AgeAsync(ninth.Photo, TimeSpan.FromMinutes(21));
        await SlotAsync(owner.Client, listing);
        Assert.Equal(8, (await ListAsync(owner.Client, listing)).Length);
    }

    private Task AgeAsync(Guid photo, TimeSpan age)
    {
        var at = DateTimeOffset.UtcNow - age;
        return host.ReadAsync(db => db.ListingPhotos.Where(p => p.Id == photo).ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, at)));
    }

    [Fact]
    public async Task T23_02_ThreeTypes_AndNoOther()
    {
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);

        foreach (var type in new[] { "image/heic", "image/gif", "text/html", "", null })
        {
            using var refused = await AskAsync(owner.Client, listing, type);
            await DoorwayTestSupport.AssertFaultsAsync(refused, ("contentType", "A photo is image/jpeg, image/png or image/webp."));
        }

        foreach (var type in PhotoHeader.Types)
            Assert.Equal(type, (await SlotAsync(owner.Client, listing, type)).Fields["Content-Type"]);
        Assert.Equal(PhotoHeader.Png, (await SlotAsync(owner.Client, listing, "IMAGE/PNG")).Fields["Content-Type"]);
        Assert.Equal(4, await host.ReadAsync(db => db.ListingPhotos.CountAsync(p => p.ArtifactId == listing)));
    }

    public static TheoryData<string> NoPictures => new() { "pdf", "svg", "gif", "html", "cut-off" };

    private static byte[] FileOf(string kind) => kind switch
    {
        "pdf" => "%PDF-1.7\n1 0 obj\n<<>>\nendobj\n"u8.ToArray(),
        "svg" => "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>"u8.ToArray(),
        "gif" => [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0, 0x3B],
        "html" => "<!DOCTYPE html><html><body>photo.jpg</body></html>"u8.ToArray(),
        _ => Picture()[..^(Picture().Length / 3)]
    };

    [Theory]
    [MemberData(nameof(NoPictures))]
    public async Task T23_06_AFileThatIsNoPicture_IsRefusedOnce_AndNothingOfItIsLeft(string kind)
    {
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        await PastSlotsAsync(host, listing, owner.Sub, 9, DateTimeOffset.UtcNow.AddDays(-2), shown: true);
        var slot = await SentAsync(host, owner.Client, listing, FileOf(kind));

        using (var refused = await UploadedAsync(owner.Client, slot))
        {
            Assert.Equal(
                """{"error":"This file could not be read as a photo. Use a JPEG, PNG or WebP picture.","reason":"not-an-image"}""",
                (await AnswerAsync(HttpStatusCode.BadRequest, refused)).GetRawText());
        }

        Assert.Empty(FilesOf(host, slot.Photo));
        await NotFoundAsync(await UploadedAsync(owner.Client, slot));
        // Its place is free again.
        await SlotAsync(owner.Client, listing);
    }

    [Fact]
    public async Task T23_07_TooManyPixels_AreRefused_InTheirOwnWords()
    {
        var owner = await RegisterAsync(host, "owner");
        var slot = await SentAsync(host, owner.Client, await CreateIdAsync(owner.Client), PhotoTestPictures.JpegClaiming(60_000, 60_000));

        using var refused = await UploadedAsync(owner.Client, slot);

        Assert.Equal(
            """{"error":"This photo has too many pixels. Make it smaller and add it again.","reason":"too-large"}""",
            (await AnswerAsync(HttpStatusCode.BadRequest, refused)).GetRawText());
        Assert.Empty(FilesOf(host, slot.Photo));
    }

    [Fact]
    public async Task T23_08_BeforeUploaded_AndAfterARefusal_NobodyGetsAnAddress()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));
        var slot = await SentAsync(host, owner.Client, listing, FileOf("pdf"));
        await NothingAsync();

        using (var refused = await UploadedAsync(owner.Client, slot))
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await NothingAsync();

        async Task NothingAsync()
        {
            Assert.Empty(await ListAsync(owner.Client, listing));
            Assert.Empty(await ListAsync(other.Client, listing));
            Assert.Empty((await OwnAsync(owner.Client, listing)).EnumerateArray());
            var found = await FoundAsync(other.Client, word, listing);
            Assert.Equal((JsonValueKind.Null, 0), (found.GetProperty("cover").ValueKind, found.GetProperty("photoCount").GetInt32()));
        }
    }

    [Fact]
    public async Task T23_09_ADeletedPhoto_IsGoneFromEveryAnswerAtOnce_AndAgainIs204()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));
        var (first, second) = (await AddAsync(host, owner.Client, listing), await AddAsync(host, owner.Client, listing));
        Assert.Equal([first, second], await ListedAsync(other.Client, listing));

        for (var i = 0; i < 2; i++)
        {
            using var deleted = await DeleteAsync(owner.Client, listing, first);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        // The next one is the cover now.
        var left = Assert.Single(await ListAsync(other.Client, listing));
        Assert.Equal((second, true), (left.GetProperty("photoId").GetGuid(), left.GetProperty("cover").GetBoolean()));
        Assert.Equal([second], await ListedAsync(owner.Client, listing));
        Assert.Equal(second, Assert.Single((await OwnAsync(owner.Client, listing)).EnumerateArray()).GetProperty("photoId").GetGuid());
        Assert.Equal(1, (await FoundAsync(other.Client, word, listing)).GetProperty("photoCount").GetInt32());
        await NotFoundAsync(await UploadedAsync(owner.Client, new PhotoSlot(listing, first, new Dictionary<string, string>(), default)));
        await NotFoundAsync(await DeleteAsync(owner.Client, listing, Guid.NewGuid()));

        // A removed listing's photos go with it.
        await SetRemovedAsync(host, listing);
        await NotFoundAsync(await owner.Client.GetAsync(PhotosOf(listing)));
        await NotFoundAsync(await other.Client.GetAsync(PhotosOf(listing)));
        await NotFoundAsync(await DeleteAsync(owner.Client, listing, second));
    }

    [Fact]
    public async Task T23_10_AnotherPersons_AnUnknown_AndARemovedListing_AnswerTheSame404()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var listing = await CreateIdAsync(owner.Client);
        var photo = await AddAsync(host, owner.Client, listing);
        var waiting = await SentAsync(host, owner.Client, listing);
        var removed = await CreateIdAsync(other.Client);
        await SetRemovedAsync(host, removed);

        foreach (var id in new[] { listing, Guid.NewGuid(), removed })
        {
            await NotFoundAsync(await AskAsync(other.Client, id));
            foreach (var one in new[] { photo, waiting.Photo, Guid.NewGuid() })
            {
                await NotFoundAsync(await UploadedAsync(other.Client, waiting with { Listing = id, Photo = one }));
                await NotFoundAsync(await DeleteAsync(other.Client, id, one));
            }
        }

        // The list is for whom a search would show the listing to, and else the same 404.
        Assert.Equal([photo], await ListedAsync(other.Client, listing));
        foreach (var status in new[] { ListingStatus.Paused, ListingStatus.Held, ListingStatus.Reserved, ListingStatus.Completed })
        {
            await SetStatusAsync(host, listing, status);
            await NotFoundAsync(await other.Client.GetAsync(PhotosOf(listing)));
            Assert.Equal([photo], await ListedAsync(owner.Client, listing));
        }

        await NotFoundAsync(await other.Client.GetAsync(PhotosOf(Guid.NewGuid())));
        await NotFoundAsync(await other.Client.GetAsync(PhotosOf(removed)));

        // Before any 409: a Completed listing's status is told to nobody else.
        await NotFoundAsync(await AskAsync(other.Client, listing));

        using var nobody = host.CreateClient();
        foreach (var call in new[]
                 {
                     AskAsync(nobody, listing), UploadedAsync(nobody, waiting), nobody.GetAsync(PhotosOf(listing)), DeleteAsync(nobody, listing, photo)
                 })
        {
            using var response = await call;
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task T23_10_AnothersPhoto_UnderTheCallersOwnListing_Is404_AndStaysAsItWas()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var listing = await CreateIdAsync(owner.Client);
        var photo = await AddAsync(host, owner.Client, listing);
        var waiting = await SentAsync(host, owner.Client, listing);
        var own = await CreateIdAsync(other.Client);
        var before = await StateAsync();

        foreach (var one in new[] { photo, waiting.Photo })
        {
            await NotFoundAsync(await UploadedAsync(other.Client, waiting with { Listing = own, Photo = one }));
            await NotFoundAsync(await DeleteAsync(other.Client, own, one));
        }

        Assert.Equal(before, await StateAsync());
        Assert.Equal([photo], await ListedAsync(owner.Client, listing));
        Assert.Empty(await ListAsync(other.Client, own));

        async Task<string[]> StateAsync()
        {
            var state = new List<string>();
            foreach (var one in new[] { photo, waiting.Photo })
            {
                var row = await RowAsync(host, one);
                state.Add($"{row.ArtifactId} {row.Version} {row.UpdatedAt:O} {row.ShownAt:O} {row.DeletedAt:O} {string.Join(' ', FilesOf(host, one))}");
            }

            return [.. state];
        }
    }

    [Fact]
    public async Task T23_10_ASuspendedOwnersPhotos_Are404ForOthers_AndBackWithTheOwner()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var listing = await CreateIdAsync(owner.Client);
        var photo = await AddAsync(host, owner.Client, listing);
        Assert.Equal([photo], await ListedAsync(other.Client, listing));

        await DeliveryTestSupport.SuspendParticipantAsync(host, owner.Sub);
        await NotFoundAsync(await other.Client.GetAsync(PhotosOf(listing)));

        await host.ReadAsync(db => db.Participants.Where(p => p.Sub == owner.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, true)));
        Assert.Equal([photo], await ListedAsync(other.Client, listing));
    }

    [Fact]
    public async Task T23_01_TheFirstSlotIsTheCover_WhicheverFileCameFirst()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));
        var first = await SentAsync(host, owner.Client, listing, Picture(400, 200));
        var second = await SentAsync(host, owner.Client, listing, Picture(200, 400));

        await ShownAsync(second);
        await CoverIsAsync(second, second);
        await ShownAsync(first);
        await CoverIsAsync(first, first, second);

        async Task ShownAsync(PhotoSlot slot)
        {
            using var response = await UploadedAsync(owner.Client, slot);
            await AnswerAsync(HttpStatusCode.OK, response);
        }

        async Task CoverIsAsync(PhotoSlot cover, params PhotoSlot[] all)
        {
            var list = await ListAsync(other.Client, listing);
            Assert.Equal(
                all.Select(s => (s.Photo, s.Photo == cover.Photo)),
                list.Select(p => (p.GetProperty("photoId").GetGuid(), p.GetProperty("cover").GetBoolean())));
            var found = await FoundAsync(other.Client, word, listing);
            Assert.Equal(all.Length, found.GetProperty("photoCount").GetInt32());
            await AssertCoverAsync(cover.Photo, found);
        }
    }

    /// <summary>The result's cover is the photo's small picture.</summary>
    private async Task AssertCoverAsync(Guid photo, JsonElement found)
        => Assert.Equal(await host.Store.Files.GetAsync(PhotoFiles.Small(photo)), host.Store.Files.Open(found.GetProperty("cover").GetString()!));

    [Fact]
    public async Task ASearchPage_ReadsItsPhotosByOneQuery_AndEachListingHasItsOwnCover()
    {
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var word = "photo" + TestIds.Letters(12);
        var wide = await CreateIdAsync(owner.Client, Body(word));
        var tall = await CreateIdAsync(owner.Client, Body(word));
        var covers = new Dictionary<Guid, Guid>
        {
            [wide] = await AddAsync(host, owner.Client, wide, Picture(400, 200)),
            [tall] = await AddAsync(host, owner.Client, tall, Picture(200, 400))
        };
        await AddAsync(host, owner.Client, tall, Picture(300, 300));

        host.Commands.Start();
        using var response = await other.Client.GetAsync($"/search/artifacts?q={word}");
        var sent = host.Commands.Stop();

        var results = (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal([(tall, 2), (wide, 1)], results.Select(r => (r.GetProperty("id").GetGuid(), r.GetProperty("photoCount").GetInt32())));
        foreach (var result in results)
            await AssertCoverAsync(covers[result.GetProperty("id").GetGuid()], result);
        Assert.Single(sent, text => text.Contains("\"ListingPhotos\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T23_10_AListingMovedToAnother_TakesItsPhotosWithIt()
    {
        var before = await RegisterAsync(host, "before");
        var after = await RegisterAsync(host, "after");
        var listing = await CreateIdAsync(before.Client);
        var (kept, gone) = (await AddAsync(host, before.Client, listing), await AddAsync(host, before.Client, listing));
        var waiting = await SentAsync(host, before.Client, listing);
        // As the operator's edit of the owner does; Paused, so that no search shows it either.
        await SetStatusAsync(host, listing, ListingStatus.Paused);
        await host.ReadAsync(db => db.Artifacts.Where(a => a.Id == listing).ExecuteUpdateAsync(s => s.SetProperty(a => a.OwnerParticipantId, after.Sub)));

        await NotFoundAsync(await before.Client.GetAsync(PhotosOf(listing)));
        await NotFoundAsync(await AskAsync(before.Client, listing));
        await NotFoundAsync(await UploadedAsync(before.Client, waiting));
        await NotFoundAsync(await DeleteAsync(before.Client, listing, gone));

        Assert.Equal([kept, gone], await ListedAsync(after.Client, listing));
        using (var deleted = await DeleteAsync(after.Client, listing, gone))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal([kept], await ListedAsync(after.Client, listing));
    }

    [Fact]
    public async Task T23_10_AnAssistantKey_Is403_AndTheDoorway_ShowsNoPhoto()
    {
        await using var platform = new PlatformTestHost(more: new Dictionary<string, string?> { [PhotoOptions.BucketSetting] = PhotoOptions.Memory });
        var owner = await DoorwayTestSupport.PartyAsync(platform, "owner");
        var other = await DoorwayTestSupport.PartyAsync(platform, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));
        (HttpClient Caller, string Tool, object Parameters)[] reads =
        [
            (owner.Assistant, "get_listing", new { artifactId = listing }),
            (other.Assistant, "get_listing", new { artifactId = listing }),
            (other.Assistant, "list_artifacts", new { q = word }),
        ];
        var without = await AnswersAsync();

        var photo = ListingPhoto.Slot(listing, owner.Sub, DateTimeOffset.UtcNow);
        Assert.True(photo.Show(600, 300, DateTimeOffset.UtcNow));
        await platform.ReadAsync(db =>
        {
            db.ListingPhotos.Add(photo);
            return db.SaveChangesAsync();
        });
        Assert.Equal([photo.Id], await ListedAsync(other.Client, listing));

        // Byte for byte what they were.
        Assert.Equal(without, await AnswersAsync());

        foreach (var assistant in new[] { owner.Assistant, other.Assistant })
        {
            foreach (var call in new[]
                     {
                         AskAsync(assistant, listing), assistant.PostAsync($"{PhotosOf(listing)}/{photo.Id}/uploaded", null),
                         assistant.GetAsync(PhotosOf(listing)), DeleteAsync(assistant, listing, photo.Id)
                     })
            {
                await RefusedAsync(HttpStatusCode.Forbidden, CallerScopeGate.AssistantOnlyAtDoorway, await call);
            }
        }

        async Task<string[]> AnswersAsync()
        {
            var answers = new List<string>();
            foreach (var (caller, tool, parameters) in reads)
            {
                using var response = await DoorwayTestSupport.InvokeAsync(caller, tool, parameters);
                answers.Add($"{tool} {(int)response.StatusCode} {(await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("toolResult").GetRawText()}");
            }

            return [.. answers];
        }
    }

    [Theory]
    [InlineData(ListingStatus.Reserved)]
    [InlineData(ListingStatus.Completed)]
    public async Task T23_11_OnReservedAndCompleted_NoSlotAndNoUploaded_ButADelete(ListingStatus status)
    {
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var photo = await AddAsync(host, owner.Client, listing);
        var slot = await SentAsync(host, owner.Client, listing);
        await SetStatusAsync(host, listing, status);

        await RefusedAsync(HttpStatusCode.Conflict, ArtifactEndpoints.NotEditable(status), await AskAsync(owner.Client, listing));
        await RefusedAsync(HttpStatusCode.Conflict, ArtifactEndpoints.NotEditable(status), await UploadedAsync(owner.Client, slot));
        Assert.Null((await RowAsync(host, slot.Photo)).ShownAt);
        Assert.Equal([photo], await ListedAsync(owner.Client, listing));
        using (var deleted = await DeleteAsync(owner.Client, listing, photo))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // Open to edits again, the slot still takes its photo.
        await SetStatusAsync(host, listing, ListingStatus.Held);
        using var shown = await UploadedAsync(owner.Client, slot);
        await AnswerAsync(HttpStatusCode.OK, shown);
    }

    [Fact]
    public async Task T23_11_APhotoChange_CancelsNoOffer_AndMovesNoVersion()
    {
        var owner = await RegisterAsync(host, "owner");
        var buyer = await RegisterAsync(host, "buyer");
        var listing = await CreateIdAsync(owner.Client);
        var offer = await CreatedIdAsync(PlaceAsync(buyer.Client, await StartIdAsync(buyer.Client, listing), 10m));
        var before = await ListingAsync(host, listing);
        var events = await host.ReadAsync(db => db.EngineEvents.CountAsync(e => e.ArtifactId == listing));

        var photo = await AddAsync(host, owner.Client, listing);
        using (var deleted = await DeleteAsync(owner.Client, listing, photo))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var after = await ListingAsync(host, listing);
        Assert.Equal((before.Version, before.ContentVersion, before.UpdatedAt, before.Status), (after.Version, after.ContentVersion, after.UpdatedAt, after.Status));
        Assert.Equal(OfferStatus.Open, await host.ReadAsync(db => db.Offers.Where(o => o.Id == offer).Select(o => o.Status).SingleAsync()));
        Assert.Equal(events, await host.ReadAsync(db => db.EngineEvents.CountAsync(e => e.ArtifactId == listing)));
    }

    [Fact]
    public async Task T23_16_WithoutAStore_PhotoRoutesAre503_AndTheRestWorks()
    {
        await using var engine = new SpeedWebApplicationFactory();
        var owner = await RegisterAsync(engine, "owner");
        var other = await RegisterAsync(engine, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));

        foreach (var call in new[]
                 {
                     AskAsync(owner.Client, listing), owner.Client.PostAsync($"{PhotosOf(listing)}/{Guid.NewGuid()}/uploaded", null),
                     owner.Client.GetAsync(PhotosOf(listing)), DeleteAsync(owner.Client, listing, Guid.NewGuid())
                 })
        {
            await RefusedAsync(HttpStatusCode.ServiceUnavailable, "Photos are not available on this engine.", await call);
        }

        Assert.Empty((await OwnAsync(owner.Client, listing)).EnumerateArray());
        var found = await FoundAsync(other.Client, word, listing);
        Assert.Equal((JsonValueKind.Null, 0), (found.GetProperty("cover").ValueKind, found.GetProperty("photoCount").GetInt32()));
    }

    [Fact]
    public async Task WhenNoAddressCanBeSigned_TheListsAre503_AndTheOtherAnswersComeWithoutPhotos()
    {
        await using var engine = new PhotoHost();
        var owner = await RegisterAsync(engine, "owner");
        var other = await RegisterAsync(engine, "other");
        var word = "photo" + TestIds.Letters(12);
        var listing = await CreateIdAsync(owner.Client, Body(word));
        await AddAsync(engine, owner.Client, listing);
        engine.Store.Before = (call, _, _) => call == HookedPhotoStore.Sign ? Task.FromException(Down()) : Task.CompletedTask;

        foreach (var call in new[] { AskAsync(owner.Client, listing), owner.Client.GetAsync(PhotosOf(listing)), other.Client.GetAsync(PhotosOf(listing)) })
            await RefusedAsync(HttpStatusCode.ServiceUnavailable, "Try again shortly.", await call);

        // No slot was used up, and nothing else depends on the store.
        Assert.Equal(1, await engine.ReadAsync(db => db.ListingPhotos.CountAsync(p => p.ArtifactId == listing)));
        Assert.Equal(JsonValueKind.Null, (await OwnAsync(owner.Client, listing)).ValueKind);
        var found = await FoundAsync(other.Client, word, listing);
        Assert.Equal((JsonValueKind.Null, 1), (found.GetProperty("cover").ValueKind, found.GetProperty("photoCount").GetInt32()));
    }

    [Fact]
    public async Task T23_34_NoLogLine_HoldsAnAddress_AnUploadField_AFileName_OrACredential()
    {
        await using var engine = new PhotoHost(null, new(TimeSpan.FromSeconds(45), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100)));
        var owner = await RegisterAsync(engine, "owner");
        var listing = await CreateIdAsync(owner.Client);
        engine.LogCollector.Clear();
        var never = new List<string> { owner.ApiKey, "photos.example.invalid", PhotoFiles.UploadFolder, "large.jpg", "small.jpg", "X-Amz", "x-amz" };

        var shown = await SentAsync(engine, owner.Client, listing);
        using (var ok = await UploadedAsync(owner.Client, shown))
        {
            var answer = await AnswerAsync(HttpStatusCode.OK, ok);
            never.Add(answer.GetProperty("large").GetProperty("url").GetString()!.Split('=')[^1]);
        }

        var refused = await SentAsync(engine, owner.Client, listing, FileOf("html"));
        using (var no = await UploadedAsync(owner.Client, refused))
            Assert.Equal(HttpStatusCode.BadRequest, no.StatusCode);
        var absent = await SlotAsync(owner.Client, listing);
        using (var no = await UploadedAsync(owner.Client, absent))
            Assert.Equal(HttpStatusCode.Conflict, no.StatusCode);
        var down = await SentAsync(engine, owner.Client, listing);
        engine.Store.Files.Fail = _ => Down();
        using (var no = await UploadedAsync(owner.Client, down))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, no.StatusCode);
        never.AddRange(new[] { shown, refused, absent, down }.Select(s => s.Fields["x-amz-signature"]));

        var lines = engine.LogCollector.Lines;
        foreach (var (slot, level, outcome) in new[]
                 {
                     (shown, "Information", "shown"), (refused, "Information", "not-an-image"), (absent, "Information", "not-arrived"),
                     (down, "Warning", "unavailable (test-down)")
                 })
        {
            // One line for each photo.
            var line = Assert.Single(lines, l => l.Contains(slot.Photo.ToString("D"), StringComparison.Ordinal) && l.Contains("[Photos]", StringComparison.Ordinal));
            Assert.Contains($"|{level}|", line, StringComparison.Ordinal);
            Assert.Matches($@"\[Photos\] {slot.Photo:D}: {System.Text.RegularExpressions.Regex.Escape(outcome)}, \d+ ms", line);
        }

        foreach (var word in never)
            Assert.DoesNotContain(lines, l => l.Contains(word, StringComparison.Ordinal));
    }
}

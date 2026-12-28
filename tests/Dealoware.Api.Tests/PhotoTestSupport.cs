using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Photos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Photos;
using Dealoware.Domain.Speed;
using Dealoware.Infrastructure.Photos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23d: an engine with the photo store in memory, a clock the test can move, and hooks before each
/// call to the store and before the pictures are written. The pictures are made in this process, by the
/// same code; <see cref="WithTheRealDecoder"/> uses the engine's own separate process. Another host of
/// the same store is the engine's second copy: one database and one photo store, and a turn of its own.
/// </summary>
public class PhotoHost : SpeedWebApplicationFactory
{
    private readonly PhotoUploadTimes _times;

    public PhotoHost()
        : this(settings: null)
    {
    }

    internal PhotoHost(IReadOnlyDictionary<string, string?>? settings, PhotoUploadTimes? times = null)
        : base(WithStore(settings))
    {
        _times = times ?? PhotoUploadTimes.Default;
        Store = new HookedPhotoStore(new MemoryPhotoStore(Clock));
    }

    /// <summary>The engine's other copy.</summary>
    internal PhotoHost(PhotoHost sameStore)
        : base(sameStore)
    {
        _times = sameStore._times;
        Store = new HookedPhotoStore(sameStore.Store.Files);
    }

    internal bool WithTheRealDecoder { get; init; }

    internal HookedPhotoStore Store { get; }

    /// <summary>The statements the engine sends to its database.</summary>
    internal CommandLog Commands { get; } = new();

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Commands];

    /// <summary>Awaited with the work's token before the pictures are written.</summary>
    internal Func<CancellationToken, Task>? BeforePictures { get; set; }

    /// <summary>The decoder's answer in place of the pictures.</summary>
    internal ReencodedPhoto? InsteadOfPictures { get; set; }

    /// <summary>How many files were given to the decoder.</summary>
    internal int Decoded;

    private static Dictionary<string, string?> WithStore(IReadOnlyDictionary<string, string?>? settings)
        => new(settings ?? new Dictionary<string, string?>()) { [PhotoOptions.BucketSetting] = PhotoOptions.Memory };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IPhotoStore>(Store);
            services.AddSingleton(_times);
            if (!WithTheRealDecoder)
                services.AddSingleton<IPhotoReencoder>(new InThisProcess(this));
        });
    }

    private sealed class InThisProcess(PhotoHost host) : IPhotoReencoder
    {
        public async Task<ReencodedPhoto> ReencodeAsync(ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref host.Decoded);
            if (host.BeforePictures is { } before)
                await before(cancellationToken);
            return host.InsteadOfPictures ?? PhotoPictures.Make(original.ToArray());
        }
    }
}

/// <summary>The store in memory with a hook before each call that asks it: the call and the file's name in, a wait or a fault out.</summary>
internal sealed class HookedPhotoStore(MemoryPhotoStore files) : IPhotoStore
{
    public const string Get = "get", Put = "put", Delete = "delete", Sign = "sign";

    public MemoryPhotoStore Files { get; } = files;

    public Func<string, string, CancellationToken, Task>? Before { get; set; }

    public async Task<PhotoUpload> MakeUploadAsync(string name, string contentType, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(Sign, name, cancellationToken);
        return await Files.MakeUploadAsync(name, contentType, cancellationToken);
    }

    public async Task<PhotoAddress> MakeReadAddressAsync(string name, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(Sign, name, cancellationToken);
        return await Files.MakeReadAddressAsync(name, cancellationToken);
    }

    public async Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(Get, name, cancellationToken);
        return await Files.GetAsync(name, cancellationToken);
    }

    public async Task PutAsync(string name, ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(Put, name, cancellationToken);
        await Files.PutAsync(name, jpeg, cancellationToken);
    }

    public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        await BeforeAsync(Delete, name, cancellationToken);
        await Files.DeleteAsync(name, cancellationToken);
    }

    private Task BeforeAsync(string call, string name, CancellationToken cancellationToken)
        => Before?.Invoke(call, name, cancellationToken) ?? Task.CompletedTask;
}

/// <summary>A slot as the engine gave it.</summary>
internal sealed record PhotoSlot(Guid Listing, Guid Photo, IReadOnlyDictionary<string, string> Fields, JsonElement Answer);

/// <summary>A stop the test holds: who comes to it waits, and the test sees them come.</summary>
internal sealed class Stop
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Somebody waits here.</summary>
    public Task Reached => _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

    public Task WaitAsync(CancellationToken cancellationToken = default)
    {
        _reached.TrySetResult();
        return _open.Task.WaitAsync(cancellationToken);
    }

    public void Open() => _open.TrySetResult();
}

internal static class PhotoTestSupport
{
    public const string Type = PhotoHeader.Jpeg;

    /// <summary>A small picture; each call's is the same.</summary>
    public static byte[] Picture(int width = 600, int height = 300) => PhotoTestPictures.Jpeg(width, height);

    public static PhotoStoreException Down() => new(PhotoStoreFault.Unavailable, "test-down");

    public static string PhotosOf(Guid listing) => $"/artifacts/{listing}/photos";

    public static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid listing, string? type = Type)
        => client.PostAsJsonAsync(PhotosOf(listing), new { contentType = type });

    public static async Task<PhotoSlot> SlotAsync(HttpClient client, Guid listing, string type = Type)
    {
        using var response = await AskAsync(client, listing, type);
        var answer = await AnswerAsync(HttpStatusCode.Created, response);
        var fields = answer.GetProperty("upload").GetProperty("fields").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        return new PhotoSlot(listing, answer.GetProperty("photoId").GetGuid(), fields, answer);
    }

    /// <summary>A slot whose file is in the store.</summary>
    public static async Task<PhotoSlot> SentAsync(PhotoHost host, HttpClient client, Guid listing, byte[]? file = null)
    {
        var slot = await SlotAsync(client, listing);
        Assert.True(host.Store.Files.Upload(slot.Fields, file ?? Picture()));
        return slot;
    }

    public static Task<HttpResponseMessage> UploadedAsync(HttpClient client, PhotoSlot slot, CancellationToken cancellationToken = default)
        => client.PostAsync($"{PhotosOf(slot.Listing)}/{slot.Photo}/uploaded", null, cancellationToken);

    /// <summary>A photo added in full; its ID.</summary>
    public static async Task<Guid> AddAsync(PhotoHost host, HttpClient client, Guid listing, byte[]? file = null)
    {
        var slot = await SentAsync(host, client, listing, file);
        using var response = await UploadedAsync(client, slot);
        Assert.Equal(slot.Photo, (await AnswerAsync(HttpStatusCode.OK, response)).GetProperty("photoId").GetGuid());
        return slot.Photo;
    }

    public static async Task<JsonElement[]> ListAsync(HttpClient client, Guid listing)
    {
        using var response = await client.GetAsync(PhotosOf(listing));
        return (await AnswerAsync(HttpStatusCode.OK, response)).EnumerateArray().ToArray();
    }

    public static async Task<Guid[]> ListedAsync(HttpClient client, Guid listing)
        => (await ListAsync(client, listing)).Select(p => p.GetProperty("photoId").GetGuid()).ToArray();

    public static Task<HttpResponseMessage> DeleteAsync(HttpClient client, Guid listing, Guid photo)
        => client.DeleteAsync($"{PhotosOf(listing)}/{photo}");

    public static Task<ListingPhoto> RowAsync(PhotoHost host, Guid photo)
        => host.ReadAsync(db => db.ListingPhotos.AsNoTracking().SingleAsync(p => p.Id == photo));

    /// <summary>The names of a photo's files in the store, in order.</summary>
    public static string[] FilesOf(PhotoHost host, Guid photo)
        => host.Store.Files.Names.Where(n => n.Contains(photo.ToString("D"), StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

    public static string[] Pictures(Guid photo) => [PhotoFiles.Large(photo), PhotoFiles.Small(photo)];

    /// <summary>One pass of the clean-up, as the engine's service makes it.</summary>
    public static Task<int> CleanUpAsync(PhotoHost host)
        => host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PhotoCleanupService>().Single().RunOnceAsync(CancellationToken.None);

    public static async Task<JsonElement> AnswerAsync(HttpStatusCode expected, HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}, not {(int)expected}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A refusal that says exactly <paramref name="error"/>.</summary>
    public static async Task RefusedAsync(HttpStatusCode expected, string error, HttpResponseMessage response)
    {
        using (response)
            Assert.Equal(error, (await AnswerAsync(expected, response)).GetProperty("error").GetString());
    }

    /// <summary>A 404 that says nothing.</summary>
    public static async Task NotFoundAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(string.Empty, await response.Content.ReadAsStringAsync());
        }
    }

    public static Dictionary<string, string?> SlotsPerDay(int limit)
        => new() { [$"{SpeedLimit.DefaultsSection}:{SpeedLimit.PhotoSlotsPerDayKey}"] = SpeedLimit.Text(limit) };

    /// <summary>Slots of the past, as rows: <paramref name="count"/> of them given at <paramref name="at"/>, shown or not, deleted or not.</summary>
    public static Task PastSlotsAsync(PhotoHost host, Guid listing, string sub, int count, DateTimeOffset at, bool shown = false, bool deleted = false)
        => host.ReadAsync(async db =>
        {
            for (var i = 0; i < count; i++)
            {
                var photo = ListingPhoto.Slot(listing, sub, at);
                if (shown)
                    photo.Show(600, 300, at);
                if (deleted)
                    photo.Delete(at);
                db.ListingPhotos.Add(photo);
            }

            return await db.SaveChangesAsync();
        });

    /// <summary>Waits up to 30 seconds for something another task does.</summary>
    public static async Task UntilAsync(Func<Task<bool>> happened, string what)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await happened())
                return;
            await Task.Delay(100);
        }

        Assert.Fail(what);
    }
}

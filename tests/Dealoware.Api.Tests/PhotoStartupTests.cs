using Dealoware.Domain.Photos;
using Dealoware.Infrastructure;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Mail;
using Dealoware.Infrastructure.Photos;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.EventStartupTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-16, the start (task document 3.6, 3.12, 3.13): without a store photos are off and the rest
/// works; a store without a working check, and either test service outside Development, stop the start
/// with one plain sentence that holds no value. The routes' 503 comes with the routes.
/// </summary>
[Collection("AdminHostProcessTests")]
public class PhotoStartupTests
{
    private const string Bucket = "test-photo-store";
    private const string Region = "test-region";
    private const string Role = "/v2/credentials/role-test-path-id";

    private static PhotoOptions Read(string? bucket, string? region, string? check, bool development, string? role = Role)
        => PhotoOptions.Read(
            name => name switch
            {
                PhotoOptions.BucketSetting => bucket,
                PhotoOptions.RegionSetting => region,
                PhotoOptions.ImageCheckSetting => check,
                ContainerCredentialsEndpoint.RelativeUriEnvironmentVariable => role,
                _ => null
            },
            development);

    private static ServiceProvider Services(PhotoOptions options, string? engineProgram = null)
        => new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddPhotos(options, engineProgram ?? typeof(Program).Assembly.Location)
            .BuildServiceProvider();

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", " ", "")]
    // The store's setting turned off stops photos alone.
    [InlineData(null, null, "rekognition")]
    public async Task T23_16_NoStore_PhotosAreOff_AndNothingCanBeStoredOrPass(string? bucket, string? region, string? check)
    {
        foreach (var development in new[] { false, true })
        {
            var options = Read(bucket, region, check, development, role: null);

            Assert.False(options.On);
            Assert.Null(options.Problem);
            Assert.Equal("[Photos] Off", options.StartLine());

            // Not even where the engine's own program is has to be known.
            await using var services = Services(options, engineProgram: "");
            var store = services.GetRequiredService<IPhotoStore>();
            await Assert.ThrowsAsync<PhotoStoreException>(() => store.MakeUploadAsync(PhotoFiles.Original(Guid.NewGuid()), "image/jpeg"));
            await Assert.ThrowsAsync<PhotoStoreException>(() => store.PutAsync("photos/a", new byte[] { 1 }));
            await Assert.ThrowsAsync<ImageCheckException>(() => services.GetRequiredService<IImageCheck>().CheckAsync(new byte[] { 1 }));
            await Assert.ThrowsAsync<PhotoReencoderException>(() => services.GetRequiredService<IPhotoReencoder>().ReencodeAsync(new byte[] { 1 }));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T23_16_AStoreAndACheck_PhotosAreOn(bool development)
    {
        var options = Read($" {Bucket} ", Region, "rekognition", development);

        Assert.True(options.On);
        Assert.Equal("[Photos] On, store: s3, image check: rekognition", options.StartLine());
        Assert.DoesNotContain(Bucket, options.ToString(), StringComparison.Ordinal);
        // Made at their first use: neither calls anything at start.
        await using var services = Services(options);
        Assert.IsType<S3PhotoStore>(services.GetRequiredService<IPhotoStore>());
        Assert.IsType<RekognitionImageCheck>(services.GetRequiredService<IImageCheck>());
    }

    [Fact]
    public async Task T23_16_TheTestServices_AreForDevelopment()
    {
        var options = Read("memory", null, "set-answers", development: true, role: null);

        Assert.True(options.On);
        Assert.Equal("[Photos] On, store: memory, image check: set-answers", options.StartLine());
        await using var services = Services(options);
        Assert.IsType<MemoryPhotoStore>(services.GetRequiredService<IPhotoStore>());
        Assert.IsType<SetAnswersImageCheck>(services.GetRequiredService<IImageCheck>());
    }

    public static TheoryData<string?, string?, string?, string?, string> Refused => new()
    {
        // store, region, check, role credentials, the start of the sentence
        { Bucket, Region, null, Role, "Photos:Bucket names a photo store, but Photos:ImageCheck names no image check" },
        { Bucket, Region, " ", Role, "Photos:Bucket names a photo store, but Photos:ImageCheck names no image check" },
        { Bucket, Region, "rekognition", null, "Photos:Bucket names a photo store, but this service has no role credentials" },
        { "memory", null, "rekognition", Role, "Photos:Bucket names the store in memory, which is only for tests and local work in Development." },
        { "memory", null, "set-answers", Role, "Photos:Bucket names the store in memory" },
        { Bucket, Region, "set-answers", Role, "Photos:ImageCheck names the image check with set answers, which is only for tests and local work in Development." },
        { null, null, "set-answers", null, "Photos:ImageCheck names the image check with set answers" },
        { Bucket, Region, "none", Role, "Photos:ImageCheck must be rekognition." },
        { null, null, "other-service", null, "Photos:ImageCheck must be rekognition." },
        { Bucket, null, "rekognition", Role, "Photos:Region must be set when Photos:Bucket is." },
        { null, Region, "rekognition", Role, "Photos:Bucket must be set when Photos:Region is." },
        { "Test-Photo-Store", Region, "rekognition", Role, "Photos:Bucket must be 3 to 63 lower-case letters, digits and hyphens." },
        { "test.photo.store", Region, "rekognition", Role, "Photos:Bucket must be " },
        { "test-photo-store/x", Region, "rekognition", Role, "Photos:Bucket must be " },
        { "ab", Region, "rekognition", Role, "Photos:Bucket must be " },
        { Bucket, "test-region.example.com", "rekognition", Role, "Photos:Region must be lower-case letters, digits and hyphens." }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void T23_16_OutsideDevelopment_AWrongSetting_StopsTheStart_WithItsSentence(
        string? bucket, string? region, string? check, string? role, string sentence)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Read(bucket, region, check, development: false, role));

        Assert.StartsWith(sentence, refused.Message, StringComparison.Ordinal);
        foreach (var value in new[] { bucket, region, role })
        {
            if (value is { Length: > 2 } and not "memory")
                Assert.DoesNotContain(value, refused.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(null, Role)]
    [InlineData("rekognition", null)]
    public void T23_16_InDevelopment_AStoreWithoutAWorkingCheck_LeavesPhotosOff_AndSaysWhy(string? check, string? role)
    {
        var options = Read(Bucket, Region, check, development: true, role);

        Assert.False(options.On);
        Assert.StartsWith("Photos:Bucket names a photo store, but ", options.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Bucket, Region, "", "Photos:ImageCheck names no image check")]
    [InlineData("memory", "", "rekognition", "Photos:Bucket names the store in memory")]
    [InlineData("", "", "set-answers", "Photos:ImageCheck names the image check with set answers")]
    public void T23_16_Process_Production_ExitsWithCode1_AndOneLine(string bucket, string region, string check, string sentence)
    {
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            ["Photos__Bucket"] = bucket,
            ["Photos__Region"] = region,
            ["Photos__ImageCheck"] = check
        });

        Assert.Equal(1, exitCode);
        Assert.Contains(sentence, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Bucket, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, null, "[Photos] Off")]
    [InlineData("memory", "set-answers", "[Photos] On, store: memory, image check: set-answers")]
    public async Task T23_16_TheStart_SaysWhetherPhotosAreOn_InOneLine(string? bucket, string? check, string line)
    {
        await using var factory = new IsolatedWebApplicationFactory();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(PhotoOptions.BucketSetting, bucket);
            builder.UseSetting(PhotoOptions.ImageCheckSetting, check);
        });

        using var client = host.CreateClient();
        Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);

        Assert.Contains(
            $"|{line}|",
            Assert.Single(factory.LogCollector.Lines, l => l.Contains("[Photos]", StringComparison.Ordinal)),
            StringComparison.Ordinal);
    }
}

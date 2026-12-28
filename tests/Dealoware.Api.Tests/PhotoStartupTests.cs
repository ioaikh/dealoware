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
/// works; a wrong setting, and the store in memory outside Development, stop the start with one plain
/// sentence that holds no value. The routes' 503 comes with the routes.
/// </summary>
[Collection("AdminHostProcessTests")]
public class PhotoStartupTests
{
    private const string Bucket = "test-photo-store";
    private const string Region = "test-region";
    private const string Role = "/v2/credentials/role-test-path-id";

    private static PhotoOptions Read(string? bucket, string? region, bool development, string? role = Role)
        => PhotoOptions.Read(
            name => name switch
            {
                PhotoOptions.BucketSetting => bucket,
                PhotoOptions.RegionSetting => region,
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
    [InlineData(null, null)]
    [InlineData("", " ")]
    public async Task T23_16_NoStore_PhotosAreOff_AndNothingCanBeStored(string? bucket, string? region)
    {
        foreach (var development in new[] { false, true })
        {
            var options = Read(bucket, region, development, role: null);

            Assert.False(options.On);
            Assert.Null(options.Problem);
            Assert.Equal("[Photos] Off", options.StartLine());

            // Not even where the engine's own program is has to be known.
            await using var services = Services(options, engineProgram: "");
            var store = services.GetRequiredService<IPhotoStore>();
            await Assert.ThrowsAsync<PhotoStoreException>(() => store.MakeUploadAsync(PhotoFiles.Original(Guid.NewGuid()), "image/jpeg"));
            await Assert.ThrowsAsync<PhotoStoreException>(() => store.PutAsync("photos/a", new byte[] { 1 }));
            await Assert.ThrowsAsync<PhotoReencoderException>(() => services.GetRequiredService<IPhotoReencoder>().ReencodeAsync(new byte[] { 1 }));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T23_16_AStore_PhotosAreOn(bool development)
    {
        var options = Read($" {Bucket} ", Region, development);

        Assert.True(options.On);
        Assert.Equal("[Photos] On, store: s3", options.StartLine());
        Assert.DoesNotContain(Bucket, options.ToString(), StringComparison.Ordinal);
        // Made at its first use: it calls nothing at start.
        await using var services = Services(options);
        Assert.IsType<S3PhotoStore>(services.GetRequiredService<IPhotoStore>());
    }

    [Fact]
    public async Task T23_16_TheStoreInMemory_IsForDevelopment()
    {
        var options = Read("memory", null, development: true, role: null);

        Assert.True(options.On);
        Assert.Equal("[Photos] On, store: memory", options.StartLine());
        await using var services = Services(options);
        Assert.IsType<MemoryPhotoStore>(services.GetRequiredService<IPhotoStore>());
    }

    public static TheoryData<string?, string?, string?, string> Refused => new()
    {
        // store, region, role credentials, the start of the sentence
        { Bucket, Region, null, "Photos:Bucket names a photo store, but this service has no role credentials" },
        { "memory", null, Role, "Photos:Bucket names the store in memory, which is only for tests and local work in Development." },
        { "memory", Region, null, "Photos:Bucket names the store in memory" },
        { Bucket, null, Role, "Photos:Region must be set when Photos:Bucket is." },
        { null, Region, Role, "Photos:Bucket must be set when Photos:Region is." },
        { "Test-Photo-Store", Region, Role, "Photos:Bucket must be 3 to 63 lower-case letters, digits and hyphens." },
        { "test.photo.store", Region, Role, "Photos:Bucket must be " },
        { "test-photo-store/x", Region, Role, "Photos:Bucket must be " },
        { "ab", Region, Role, "Photos:Bucket must be " },
        { Bucket, "test-region.example.com", Role, "Photos:Region must be lower-case letters, digits and hyphens." }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void T23_16_OutsideDevelopment_AWrongSetting_StopsTheStart_WithItsSentence(
        string? bucket, string? region, string? role, string sentence)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Read(bucket, region, development: false, role));

        Assert.StartsWith(sentence, refused.Message, StringComparison.Ordinal);
        foreach (var value in new[] { bucket, region, role })
        {
            if (value is { Length: > 2 } and not "memory")
                Assert.DoesNotContain(value, refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void T23_16_InDevelopment_AStoreWithoutCredentials_LeavesPhotosOff_AndSaysWhy()
    {
        var options = Read(Bucket, Region, development: true, role: null);

        Assert.False(options.On);
        Assert.StartsWith("Photos:Bucket names a photo store, but ", options.Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Bucket, "", "Photos:Region must be set when Photos:Bucket is.")]
    [InlineData("memory", "", "Photos:Bucket names the store in memory")]
    public void T23_16_Process_Production_ExitsWithCode1_AndOneLine(string bucket, string region, string sentence)
    {
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            ["Photos__Bucket"] = bucket,
            ["Photos__Region"] = region
        });

        Assert.Equal(1, exitCode);
        Assert.Contains(sentence, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(Bucket, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, "[Photos] Off")]
    [InlineData("memory", "[Photos] On, store: memory")]
    public async Task T23_16_TheStart_SaysWhetherPhotosAreOn_InOneLine(string? bucket, string line)
    {
        await using var factory = new IsolatedWebApplicationFactory();
        await using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(PhotoOptions.BucketSetting, bucket));

        using var client = host.CreateClient();
        Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);

        Assert.Contains(
            $"|{line}|",
            Assert.Single(factory.LogCollector.Lines, l => l.Contains("[Photos]", StringComparison.Ordinal)),
            StringComparison.Ordinal);
    }
}

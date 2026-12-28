using Dealoware.Infrastructure.Mail;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.12): the photo store of this deployment, read and checked once at start. With
/// no store the photos are off and the rest of the engine works. No message holds a value, and the
/// start does not call the store.
/// </summary>
public sealed class PhotoOptions
{
    /// <summary>The store's name; <see cref="Memory"/> for the one in memory, in Development only.</summary>
    public const string BucketSetting = "Photos:Bucket";

    /// <summary>The region of the store.</summary>
    public const string RegionSetting = "Photos:Region";

    /// <summary>The store in memory, for tests and local work.</summary>
    public const string Memory = "memory";

    private PhotoOptions(string? bucket, string? region, ContainerCredentialsEndpoint? credentials, string? problem)
    {
        Bucket = bucket;
        Region = region;
        Credentials = credentials;
        Problem = problem;
    }

    /// <summary>No photos on this engine.</summary>
    public static readonly PhotoOptions NoPhotos = new(null, null, null, null);

    /// <summary>Whether photos are on: there is a store.</summary>
    public bool On => Bucket is not null;

    /// <summary>In Development only: why the photos are off although a store is named.</summary>
    public string? Problem { get; }

    internal string? Bucket { get; }

    internal string? Region { get; }

    /// <summary>Where the role credentials come from; null for the store in memory.</summary>
    internal ContainerCredentialsEndpoint? Credentials { get; }

    /// <summary>The line the engine writes at start: whether photos are on, and in which kind of store. Never its name.</summary>
    public string StartLine() => On
        ? $"[Photos] On, store: {(Bucket == Memory ? Memory : "s3")}"
        : "[Photos] Off";

    public override string ToString() => nameof(PhotoOptions);

    /// <summary>
    /// Reads and checks the settings. <paramref name="setting"/> also gives the two addresses the
    /// container runtime sets for the role credentials.
    /// </summary>
    /// <exception cref="InvalidOperationException">A setting is missing or wrong; the message is one plain sentence or two.</exception>
    public static PhotoOptions Read(Func<string, string?> setting, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var bucket = Value(setting, BucketSetting);
        var region = Value(setting, RegionSetting);

        if (!isDevelopment && bucket == Memory)
            throw new InvalidOperationException($"{BucketSetting} names the store in memory, which is only for tests and local work in Development.");

        if (bucket is null && region is null)
            return NoPhotos;
        if (bucket is null)
            throw new InvalidOperationException($"{BucketSetting} must be set when {RegionSetting} is.");
        if (bucket == Memory)
            return new PhotoOptions(bucket, null, null, null);
        if (!IsBucketName(bucket))
            throw new InvalidOperationException($"{BucketSetting} must be 3 to 63 lower-case letters, digits and hyphens.");
        if (region is null)
            throw new InvalidOperationException($"{RegionSetting} must be set when {BucketSetting} is.");
        if (!IsToken(region))
            throw new InvalidOperationException($"{RegionSetting} must be lower-case letters, digits and hyphens.");
        if (ContainerCredentialsEndpoint.TryCreate(setting) is not { } credentials)
        {
            return Without(
                $"{BucketSetting} names a photo store, but this service has no role credentials to use it with: neither "
                + $"{ContainerCredentialsEndpoint.RelativeUriEnvironmentVariable} nor {ContainerCredentialsEndpoint.FullUriEnvironmentVariable} gives a usable address.",
                isDevelopment);
        }

        return new PhotoOptions(bucket, region, credentials, null);
    }

    private static PhotoOptions Without(string problem, bool isDevelopment)
        => isDevelopment
            ? new PhotoOptions(null, null, null, problem)
            : throw new InvalidOperationException(problem);

    private static string? Value(Func<string, string?> setting, string name)
        => setting(name)?.Trim() is { Length: > 0 } value ? value : null;

    /// <summary>A name that is also one label of a host name; one with dots would not match the store's certificate.</summary>
    private static bool IsBucketName(string value)
        => value.Length is >= 3 and <= 63 && IsToken(value);

    private static bool IsToken(string value)
        => value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') && value[0] != '-' && value[^1] != '-';
}

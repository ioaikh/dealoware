using Dealoware.Infrastructure.Mail;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.12): the photo store and the image check of this deployment, read and checked
/// once at start. With no store the photos are off and the rest of the engine works. A store with no
/// working check stops the start, so no photo is ever stored that nobody would check. No message holds
/// a value, and the start calls neither service.
/// </summary>
public sealed class PhotoOptions
{
    /// <summary>The store's name; <see cref="Memory"/> for the one in memory, in Development only.</summary>
    public const string BucketSetting = "Photos:Bucket";

    /// <summary>The region of the store and of the image check.</summary>
    public const string RegionSetting = "Photos:Region";

    /// <summary><see cref="Rekognition"/>; in Development also <see cref="SetAnswers"/>.</summary>
    public const string ImageCheckSetting = "Photos:ImageCheck";

    public const string Rekognition = "rekognition";

    /// <summary>The store in memory, for tests and local work.</summary>
    public const string Memory = "memory";

    /// <summary>The image check with set answers, for tests and local work.</summary>
    public const string SetAnswers = "set-answers";

    private PhotoOptions(string? bucket, string? region, string? imageCheck, ContainerCredentialsEndpoint? credentials, string? problem)
    {
        Bucket = bucket;
        Region = region;
        ImageCheck = imageCheck;
        Credentials = credentials;
        Problem = problem;
    }

    /// <summary>No photos on this engine.</summary>
    public static readonly PhotoOptions NoPhotos = new(null, null, null, null, null);

    /// <summary>Whether photos are on: there is a store, and a check for what it holds.</summary>
    public bool On => Bucket is not null;

    /// <summary>In Development only: why the photos are off although a store is named.</summary>
    public string? Problem { get; }

    internal string? Bucket { get; }

    internal string? Region { get; }

    internal string? ImageCheck { get; }

    /// <summary>Where the role credentials come from; null when neither service is AWS's.</summary>
    internal ContainerCredentialsEndpoint? Credentials { get; }

    /// <summary>The line the engine writes at start: whether photos are on, and with which check. Never the store's name.</summary>
    public string StartLine() => On
        ? $"[Photos] On, store: {(Bucket == Memory ? Memory : "s3")}, image check: {ImageCheck}"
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
        var check = Value(setting, ImageCheckSetting);

        if (!isDevelopment && bucket == Memory)
            throw new InvalidOperationException($"{BucketSetting} names the store in memory, which is only for tests and local work in Development.");
        if (!isDevelopment && check == SetAnswers)
            throw new InvalidOperationException($"{ImageCheckSetting} names the image check with set answers, which is only for tests and local work in Development.");
        if (check is not (null or Rekognition or SetAnswers))
            throw new InvalidOperationException($"{ImageCheckSetting} must be {Rekognition}.");

        if (bucket is null && region is null)
            return NoPhotos;
        if (bucket is null)
            throw new InvalidOperationException($"{BucketSetting} must be set when {RegionSetting} is.");
        if (bucket != Memory && !IsBucketName(bucket))
            throw new InvalidOperationException($"{BucketSetting} must be 3 to 63 lower-case letters, digits and hyphens.");
        if (check is null)
        {
            return Without(
                $"{BucketSetting} names a photo store, but {ImageCheckSetting} names no image check, and no photo may be shown unchecked. "
                + $"Set {ImageCheckSetting} to {Rekognition}, or leave {BucketSetting} and {RegionSetting} empty.",
                isDevelopment);
        }

        if (bucket == Memory && check == SetAnswers)
            return new PhotoOptions(bucket, null, check, null, null);

        if (region is null)
            throw new InvalidOperationException($"{RegionSetting} must be set when {BucketSetting} is.");
        if (!IsToken(region))
            throw new InvalidOperationException($"{RegionSetting} must be lower-case letters, digits and hyphens.");
        if (ContainerCredentialsEndpoint.TryCreate(setting) is not { } credentials)
        {
            return Without(
                $"{BucketSetting} names a photo store, but this service has no role credentials to use it and the image check with: neither "
                + $"{ContainerCredentialsEndpoint.RelativeUriEnvironmentVariable} nor {ContainerCredentialsEndpoint.FullUriEnvironmentVariable} gives a usable address.",
                isDevelopment);
        }

        return new PhotoOptions(bucket, region, check, credentials, null);
    }

    private static PhotoOptions Without(string problem, bool isDevelopment)
        => isDevelopment
            ? new PhotoOptions(null, null, null, null, problem)
            : throw new InvalidOperationException(problem);

    private static string? Value(Func<string, string?> setting, string name)
        => setting(name)?.Trim() is { Length: > 0 } value ? value : null;

    /// <summary>A name that is also one label of a host name; one with dots would not match the store's certificate.</summary>
    private static bool IsBucketName(string value)
        => value.Length is >= 3 and <= 63 && IsToken(value);

    private static bool IsToken(string value)
        => value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') && value[0] != '-' && value[^1] != '-';
}

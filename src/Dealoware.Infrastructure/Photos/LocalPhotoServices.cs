using System.Collections.Concurrent;
using System.Globalization;
using Dealoware.Domain.Photos;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.6): the photo store in memory, for tests and local work. It never starts
/// outside Development (<see cref="PhotoOptions.Read"/>). It holds an upload to the same conditions as
/// the real store: the name, the type, the size and the end of the form it gave. Its addresses lead
/// nowhere: <see cref="Upload"/> and <see cref="Open"/> stand in for a client's own two calls.
/// </summary>
public sealed class MemoryPhotoStore(TimeProvider clock) : IPhotoStore
{
    private const string Address = "https://photos.example.invalid/";

    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Name, string? ContentType, DateTimeOffset ExpiresAt)> _signed = new(StringComparer.Ordinal);

    /// <summary>When set, every call that asks the store throws what this gives, if anything: the file's name in, an exception out.</summary>
    public Func<string, Exception?>? Fail { get; set; }

    /// <summary>The names of the files there now.</summary>
    public IReadOnlyCollection<string> Names => [.. _files.Keys];

    public Task<PhotoUpload> MakeUploadAsync(string name, string contentType, CancellationToken cancellationToken = default)
    {
        if (!PhotoHeader.Types.Contains(contentType))
            throw new ArgumentException("Not a type a photo is uploaded as.", nameof(contentType));

        var (signature, expiresAt) = Sign(name, contentType);
        return Task.FromResult(new PhotoUpload(
            Address,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["key"] = name,
                ["Content-Type"] = contentType,
                ["x-amz-signature"] = signature
            },
            expiresAt));
    }

    public Task<PhotoAddress> MakeReadAddressAsync(string name, CancellationToken cancellationToken = default)
    {
        var (signature, expiresAt) = Sign(name, contentType: null);
        return Task.FromResult(new PhotoAddress(Address + name + "?X-Amz-Signature=" + signature, expiresAt));
    }

    public Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default)
        => Asked(name, cancellationToken) is { } fault
            ? Task.FromException<byte[]>(fault)
            : _files.TryGetValue(name, out var file)
                ? Task.FromResult(file.ToArray())
                : Task.FromException<byte[]>(new PhotoStoreException(PhotoStoreFault.NotThere, "http-403"));

    public Task PutAsync(string name, ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
    {
        if (Asked(name, cancellationToken) is { } fault)
            return Task.FromException(fault);
        _files[name] = jpeg.ToArray();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        if (Asked(name, cancellationToken) is { } fault)
            return Task.FromException(fault);
        _files.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    /// <summary>A client's upload with the fields it was given; false when the store would refuse it.</summary>
    public bool Upload(IReadOnlyDictionary<string, string> fields, byte[] file)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(file);
        if (!fields.TryGetValue("x-amz-signature", out var signature)
            || !_signed.TryGetValue(signature, out var signed)
            || signed.ContentType is null
            || fields.GetValueOrDefault("key") != signed.Name
            || fields.GetValueOrDefault("Content-Type") != signed.ContentType
            || clock.GetUtcNow() >= signed.ExpiresAt
            || file.Length is 0 or > PhotoLimits.MaxUploadBytes)
        {
            return false;
        }

        _files[signed.Name] = file.ToArray();
        return true;
    }

    /// <summary>What anyone with a read address gets: the file, or null when the address has ended or the file is gone.</summary>
    public byte[]? Open(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        const string mark = "?X-Amz-Signature=";
        var at = url.IndexOf(mark, StringComparison.Ordinal);
        return at >= 0
               && _signed.TryGetValue(url[(at + mark.Length)..], out var signed)
               && signed.ContentType is null
               && url[..at] == Address + signed.Name
               && clock.GetUtcNow() < signed.ExpiresAt
               && _files.TryGetValue(signed.Name, out var file)
            ? file.ToArray()
            : null;
    }

    private (string Signature, DateTimeOffset ExpiresAt) Sign(string name, string? contentType)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var signature = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var expiresAt = clock.GetUtcNow() + PhotoLimits.AddressLifetime;
        _signed[signature] = (name, contentType, expiresAt);
        return (signature, expiresAt);
    }

    private Exception? Asked(string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        cancellationToken.ThrowIfCancellationRequested();
        return Fail?.Invoke(name);
    }
}

/// <summary>
/// T23 (task document 3.6): the image check with set answers, for tests and local work. It never
/// starts outside Development (<see cref="PhotoOptions.Read"/>). Until told otherwise it finds nothing.
/// </summary>
public sealed class SetAnswersImageCheck : IImageCheck
{
    public static readonly ImageCheckResult Nothing = new([], []);

    /// <summary>What it answers for a picture; an exception it throws is the check's failure.</summary>
    public Func<ReadOnlyMemory<byte>, ImageCheckResult> Answer { get; set; } = _ => Nothing;

    public Task<ImageCheckResult> CheckAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(Answer(jpeg));
        }
        catch (Exception ex)
        {
            return Task.FromException<ImageCheckResult>(ex);
        }
    }
}

/// <summary>
/// The store, the image check and the re-encoding of an engine without photos: every call fails, so
/// nothing can be stored or pass by mistake. Whether photos are on is asked of <see cref="PhotoOptions.On"/>.
/// </summary>
internal sealed class NoPhotoServices : IPhotoStore, IImageCheck, IPhotoReencoder
{
    private const string Off = "photos-off";

    public Task<PhotoUpload> MakeUploadAsync(string name, string contentType, CancellationToken cancellationToken = default)
        => Task.FromException<PhotoUpload>(NoStore());

    public Task<PhotoAddress> MakeReadAddressAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromException<PhotoAddress>(NoStore());

    public Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromException<byte[]>(NoStore());

    public Task PutAsync(string name, ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
        => Task.FromException(NoStore());

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromException(NoStore());

    public Task<ImageCheckResult> CheckAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
        => Task.FromException<ImageCheckResult>(new ImageCheckException(ImageCheckFault.Unavailable, Off));

    public Task<ReencodedPhoto> ReencodeAsync(ReadOnlyMemory<byte> original, CancellationToken cancellationToken = default)
        => Task.FromException<ReencodedPhoto>(new PhotoReencoderException(Off));

    private static PhotoStoreException NoStore() => new(PhotoStoreFault.Unavailable, Off);
}

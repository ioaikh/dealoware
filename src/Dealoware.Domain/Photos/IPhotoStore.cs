namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (E1.5, task document 3.6): the private file store of the photos. The names are those of
/// <see cref="PhotoFiles"/>. Every call that asks the store ends on its own within a few seconds and
/// fails only with <see cref="PhotoStoreException"/>; making an address asks the store nothing.
/// </summary>
public interface IPhotoStore
{
    /// <summary>
    /// The form a client sends its file with, straight to the store. It takes one file, under this
    /// name, of this type and of 1 to <see cref="PhotoLimits.MaxUploadBytes"/> bytes, until its end.
    /// </summary>
    Task<PhotoUpload> MakeUploadAsync(string name, string contentType, CancellationToken cancellationToken = default);

    /// <summary>An address that gives anyone who has it this one file, until its end.</summary>
    Task<PhotoAddress> MakeReadAddressAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>The file's bytes, at most <see cref="PhotoLimits.MaxUploadBytes"/>.</summary>
    Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Stores a picture the engine wrote, as <c>image/jpeg</c>.</summary>
    Task PutAsync(string name, ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default);

    /// <summary>Deletes the file. A file that is not there is no failure.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where and with what a client uploads: a <c>multipart/form-data</c> POST to <see cref="Url"/> with
/// every one of <see cref="Fields"/>, and then the file, last, as <c>file</c>.
/// </summary>
public sealed class PhotoUpload(string url, IReadOnlyDictionary<string, string> fields, DateTimeOffset expiresAt)
{
    public string Url { get; } = url;

    public IReadOnlyDictionary<string, string> Fields { get; } = fields;

    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    /// <summary>Never the fields: they are signed, and no log may hold them.</summary>
    public override string ToString() => nameof(PhotoUpload);
}

/// <summary>A signed address of one file.</summary>
public sealed class PhotoAddress(string url, DateTimeOffset expiresAt)
{
    public string Url { get; } = url;

    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    /// <summary>Never the address: it is signed, and no log may hold it.</summary>
    public override string ToString() => nameof(PhotoAddress);
}

/// <summary>What a failed call to the photo store means for the photo.</summary>
public enum PhotoStoreFault
{
    /// <summary>
    /// The store answers "forbidden", or that there is no such file. The engine may not list files,
    /// so to it a file that is not there is a forbidden one. Only a read fails like this.
    /// </summary>
    NotThere,

    /// <summary>The file has more than <see cref="PhotoLimits.MaxUploadBytes"/> bytes.</summary>
    TooLarge,

    /// <summary>Down, slow, over its rate, or the engine has no working credentials: worth another try later.</summary>
    Unavailable
}

/// <summary>
/// A call to the photo store that failed. <see cref="Reason"/> is a short code, safe to log. Neither
/// it nor the message holds an address, a file name, the store's answer or a credential.
/// </summary>
public sealed class PhotoStoreException(PhotoStoreFault fault, string reason)
    : Exception("The photo store call failed (" + reason + ").")
{
    public PhotoStoreFault Fault { get; } = fault;

    public string Reason { get; } = reason;
}

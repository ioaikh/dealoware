using System.Net;
using Dealoware.Infrastructure.Mail;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (task document 3.5, 3.13): what the photo store and the image check share when they call AWS.
/// Each call has one deadline, from the credentials to the answer's last byte, and every way it can
/// fail becomes a short code. No address, name, answer or credential is in a code, and the client
/// writes no request log and no trace.
/// </summary>
internal static class AwsCall
{
    /// <summary>
    /// The most one call may take. An attempt reads the original, re-encodes it (60 seconds at most),
    /// has both checks made at once and stores two files, and must end before its two-minute lease.
    /// </summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    /// <summary>The most bytes read of an answer that says what went wrong.</summary>
    private const int MaxFaultBytes = 16 * 1024;

    public static HttpClient NewClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        // No span, no diagnostic event and no trace header: each would carry the address.
        ActivityHeadersPropagator = null
    })
    {
        // One limit for the whole call, set per call: the client's own stops at the headers.
        Timeout = Timeout.InfiniteTimeSpan
    };

    /// <summary>
    /// Runs one call under its deadline. A call that gives no answer throws what
    /// <paramref name="unavailable"/> makes of the code; the caller's own cancellation goes through.
    /// </summary>
    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> call,
        TimeSpan deadline,
        Func<string, Exception> unavailable,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(deadline);
        try
        {
            return await call(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw unavailable("timeout");
        }
        catch (AwsContainerCredentialsException ex)
        {
            throw unavailable("credentials-" + ex.Reason);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw unavailable("unreachable");
        }
    }

    /// <summary>The content's bytes, or null when it has more than <paramref name="max"/>.</summary>
    public static async Task<byte[]?> ReadAsync(HttpContent content, int max, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > max)
            return null;

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await ReadAsync(stream, max, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The stream to its end, or null when it has more than <paramref name="max"/> bytes.</summary>
    public static async Task<byte[]?> ReadAsync(Stream stream, int max, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81_920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max)
                return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>The start of an answer that says what went wrong.</summary>
    public static async Task<byte[]> ReadFaultAsync(HttpContent content, CancellationToken cancellationToken)
        => await ReadAsync(content, MaxFaultBytes, cancellationToken).ConfigureAwait(false) ?? [];
}

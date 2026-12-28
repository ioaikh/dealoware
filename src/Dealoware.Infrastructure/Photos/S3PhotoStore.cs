using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Mail;

namespace Dealoware.Infrastructure.Photos;

/// <summary>
/// T23 (E1.5, task document 3.1, 3.4, 3.6): the photo store on Amazon S3, over plain HTTP and the
/// engine's own signer, with no client library. The engine may put, get and delete files, and not
/// list them. An upload is S3's signed form, whose policy holds the name, the type, the size and the
/// end; a read is an address signed in its query. Neither works longer than the credentials it was
/// signed with.
/// </summary>
public sealed class S3PhotoStore : IPhotoStore
{
    private const string Service = "s3";

    private static readonly JsonWriterOptions PolicyJson = new()
    {
        // Written as it stands: the policy only goes into base64, never into a page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _bucket;
    private readonly string _region;
    private readonly string _host;
    private readonly HttpClient _httpClient;
    private readonly IAwsCredentialSource _credentials;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _deadline;

    public S3PhotoStore(
        string bucket,
        string region,
        HttpClient httpClient,
        IAwsCredentialSource credentials,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? deadline = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        _bucket = bucket;
        _region = region;
        _host = bucket + ".s3." + region + ".amazonaws.com";
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _deadline = deadline ?? AwsCall.Deadline;
    }

    public Task<PhotoUpload> MakeUploadAsync(string name, string contentType, CancellationToken cancellationToken = default)
    {
        CheckName(name);
        if (!PhotoHeader.Types.Contains(contentType))
            throw new ArgumentException("Not a type a photo is uploaded as.", nameof(contentType));

        return RunAsync(
            async limit =>
            {
                var credentials = await _credentials.GetCredentialsAsync(limit).ConfigureAwait(false);
                var now = _clock();
                var expiresAt = EndOf(credentials, now);

                List<KeyValuePair<string, string>> fields = [new("key", name), new("Content-Type", contentType)];
                fields.AddRange(AwsSigV4Signer.PolicyFields(credentials, _region, Service, now));
                var policy = Convert.ToBase64String(Policy(fields, expiresAt));
                fields.Add(new("policy", policy));
                fields.Add(new("x-amz-signature", AwsSigV4Signer.SignPolicy(policy, credentials, _region, Service, now)));

                return new PhotoUpload("https://" + _host + "/", fields.ToDictionary(StringComparer.Ordinal), expiresAt);
            },
            cancellationToken);
    }

    public Task<PhotoAddress> MakeReadAddressAsync(string name, CancellationToken cancellationToken = default)
    {
        CheckName(name);
        return RunAsync(
            async limit =>
            {
                var credentials = await _credentials.GetCredentialsAsync(limit).ConfigureAwait(false);
                var now = _clock();
                var expiresAt = EndOf(credentials, now);
                var url = AwsSigV4Signer.PresignGet(_host, "/" + name, expiresAt - now, credentials, _region, Service, now);
                return new PhotoAddress(url, expiresAt);
            },
            cancellationToken);
    }

    public Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default)
        => RunAsync(
            async limit =>
            {
                using var request = await RequestAsync(HttpMethod.Get, name, default, limit).ConfigureAwait(false);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw await MissingOrFaultAsync(response, limit).ConfigureAwait(false);
                return await AwsCall.ReadAsync(response.Content, PhotoLimits.MaxUploadBytes, limit).ConfigureAwait(false)
                       ?? throw new PhotoStoreException(PhotoStoreFault.TooLarge, "too-large");
            },
            cancellationToken);

    public Task PutAsync(string name, ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default)
        => RunAsync(
            async limit =>
            {
                using var request = await RequestAsync(HttpMethod.Put, name, jpeg, limit).ConfigureAwait(false);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
                return response.StatusCode == HttpStatusCode.OK
                    ? true
                    : throw Fault(response);
            },
            cancellationToken);

    public Task DeleteAsync(string name, CancellationToken cancellationToken = default)
        => RunAsync(
            async limit =>
            {
                using var request = await RequestAsync(HttpMethod.Delete, name, default, limit).ConfigureAwait(false);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
                // Of the answers "not found", only the one about the file itself means it is gone.
                return response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.OK
                       || (response.StatusCode == HttpStatusCode.NotFound && await SaysAsync(response, limit, "NoSuchKey").ConfigureAwait(false))
                    ? true
                    : throw Fault(response);
            },
            cancellationToken);

    /// <summary>
    /// The conditions the store itself holds an upload to. Every field of the form is one of them, so
    /// none can be changed or left out, and the store refuses a form with a field that is not named.
    /// </summary>
    private byte[] Policy(IReadOnlyList<KeyValuePair<string, string>> fields, DateTimeOffset expiresAt)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, PolicyJson))
        {
            json.WriteStartObject();
            json.WriteString("expiration", expiresAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            json.WriteStartArray("conditions");
            WriteExact("bucket", _bucket);
            foreach (var (name, value) in fields)
                WriteExact(name, value);
            json.WriteStartArray();
            json.WriteStringValue("content-length-range");
            json.WriteNumberValue(1);
            json.WriteNumberValue(PhotoLimits.MaxUploadBytes);
            json.WriteEndArray();
            json.WriteEndArray();
            json.WriteEndObject();

            void WriteExact(string name, string value)
            {
                json.WriteStartObject();
                json.WriteString(name, value);
                json.WriteEndObject();
            }
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Ten minutes from now in whole seconds, or the end of the credentials when that comes first.</summary>
    private static DateTimeOffset EndOf(AwsCredentials credentials, DateTimeOffset now)
    {
        var lifetime = PhotoLimits.AddressLifetime;
        if (credentials.Expiration is { } end && end - now < lifetime)
            lifetime = TimeSpan.FromSeconds(Math.Floor((end - now).TotalSeconds));
        return lifetime >= TimeSpan.FromSeconds(1)
            ? now + lifetime
            : throw new PhotoStoreException(PhotoStoreFault.Unavailable, "credentials-expired");
    }

    private async Task<HttpRequestMessage> RequestAsync(
        HttpMethod method, string name, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        CheckName(name);
        var credentials = await _credentials.GetCredentialsAsync(cancellationToken).ConfigureAwait(false);
        var request = new HttpRequestMessage(method, "https://" + _host + "/" + name);
        string? contentType = null;
        if (method == HttpMethod.Put)
        {
            contentType = PhotoHeader.Jpeg;
            request.Content = new ReadOnlyMemoryContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }

        AwsSigV4Signer.Sign(request, body.Span, contentType, credentials, _region, Service, _clock());
        return request;
    }

    /// <summary>
    /// A read that failed. "Forbidden" means a missing file only when the store says the access was
    /// denied: a wrong signature, a clock that is off or a bad key is the engine's own trouble.
    /// </summary>
    private static async Task<PhotoStoreException> MissingOrFaultAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var fault = Fault(response);
        return response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
               && await SaysAsync(response, cancellationToken, "AccessDenied", "NoSuchKey").ConfigureAwait(false)
            ? new PhotoStoreException(PhotoStoreFault.NotThere, fault.Reason)
            : fault;
    }

    /// <summary>Whether the store's answer has one of these error codes.</summary>
    private static async Task<bool> SaysAsync(HttpResponseMessage response, CancellationToken cancellationToken, params string[] codes)
    {
        var answer = Encoding.UTF8.GetString(await AwsCall.ReadFaultAsync(response.Content, cancellationToken).ConfigureAwait(false));
        return codes.Any(code => answer.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal));
    }

    private static PhotoStoreException Fault(HttpResponseMessage response)
        => new(PhotoStoreFault.Unavailable, "http-" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Only the characters of <see cref="PhotoFiles"/>, which stand in an address and in a signature
    /// as they are.
    /// </summary>
    private static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name[0] == '/' || name.Contains("..", StringComparison.Ordinal) || name.Contains("//", StringComparison.Ordinal)
            || !name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.' or '/'))
        {
            throw new ArgumentException("Not the name of a photo's file.", nameof(name));
        }
    }

    private Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
        => AwsCall.RunAsync(call, _deadline, reason => new PhotoStoreException(PhotoStoreFault.Unavailable, reason), cancellationToken);
}

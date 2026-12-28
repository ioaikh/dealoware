using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Infrastructure.Mail;

/// <summary>
/// AWS Signature Version 4 for the adapters that talk to AWS over plain HTTP: the mail sender, and
/// from T23 the photo store and the image check. Protocol only — no account or region defaults.
/// Temporary (role) credentials add their session token as <c>x-amz-security-token</c>, which is
/// sent and signed.
/// </summary>
internal static class AwsSigV4Signer
{
    public const string SessionTokenHeader = "x-amz-security-token";

    private const string Algorithm = "AWS4-HMAC-SHA256";
    private const string AmzHeaderPrefix = "x-amz-";

    public static void SignPost(
        HttpRequestMessage request,
        ReadOnlySpan<byte> payload,
        AwsCredentials credentials,
        string region,
        string service,
        DateTimeOffset nowUtc)
        => Sign(request, payload, "application/json", credentials, region, service, nowUtc);

    /// <summary>
    /// Signs a request with no query, in its headers: the host, the content type when it has one,
    /// and every <c>x-amz-</c> header, those already on the request included.
    /// </summary>
    public static void Sign(
        HttpRequestMessage request,
        ReadOnlySpan<byte> payload,
        string? contentType,
        AwsCredentials credentials,
        string region,
        string service,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentException.ThrowIfNullOrWhiteSpace(region);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);

        var host = request.RequestUri?.Host ?? throw new InvalidOperationException("Request URI is required.");
        if (request.RequestUri.Query.Length > 0)
            throw new InvalidOperationException("A request with a query is not signed here.");
        var path = string.IsNullOrEmpty(request.RequestUri.AbsolutePath) ? "/" : request.RequestUri.AbsolutePath;
        var payloadHash = HexLower(SHA256.HashData(payload));

        request.Headers.TryAddWithoutValidation("x-amz-date", AmzDate(nowUtc));
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        if (credentials.SessionToken is { } sessionToken)
            request.Headers.TryAddWithoutValidation(SessionTokenHeader, sessionToken);
        request.Headers.Host = host;

        var signedHeaders = new Dictionary<string, string>(StringComparer.Ordinal) { ["host"] = host };
        if (contentType is not null)
            signedHeaders["content-type"] = contentType;
        foreach (var header in request.Headers.NonValidated)
        {
            if (header.Key.StartsWith(AmzHeaderPrefix, StringComparison.OrdinalIgnoreCase))
                signedHeaders[header.Key.ToLowerInvariant()] = header.Value.ToString();
        }

        var authorization = BuildAuthorization(
            request.Method.Method,
            path,
            canonicalQuery: string.Empty,
            signedHeaders,
            payloadHash,
            credentials,
            region,
            service,
            nowUtc);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
    }

    /// <summary>
    /// T23 (task document 3.4): the address of a GET that needs no header, signed in its query, good
    /// for <paramref name="lifetime"/> from now.
    /// </summary>
    public static string PresignGet(
        string host,
        string path,
        TimeSpan lifetime,
        AwsCredentials credentials,
        string region,
        string service,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        var seconds = (long)lifetime.TotalSeconds;
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1, nameof(lifetime));

        // In the order of the names, as the canonical query needs them.
        List<(string Name, string Value)> query =
        [
            ("X-Amz-Algorithm", Algorithm),
            ("X-Amz-Credential", CredentialOf(credentials, region, service, nowUtc)),
            ("X-Amz-Date", AmzDate(nowUtc)),
            ("X-Amz-Expires", seconds.ToString(CultureInfo.InvariantCulture))
        ];
        if (credentials.SessionToken is { } sessionToken)
            query.Add(("X-Amz-Security-Token", sessionToken));
        query.Add(("X-Amz-SignedHeaders", "host"));

        var canonicalQuery = string.Join("&", query.Select(q => q.Name + "=" + Uri.EscapeDataString(q.Value)));
        var (_, signature) = SignRequest(
            "GET",
            path,
            canonicalQuery,
            new Dictionary<string, string> { ["host"] = host },
            "UNSIGNED-PAYLOAD",
            credentials,
            region,
            service,
            nowUtc);
        return "https://" + host + path + "?" + canonicalQuery + "&X-Amz-Signature=" + signature;
    }

    /// <summary>
    /// T23 (task document 3.1): the fields of an upload form that say who signs it and when. The
    /// policy must name each of them, and <see cref="SignPolicy"/> then signs the policy.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> PolicyFields(
        AwsCredentials credentials, string region, string service, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        List<KeyValuePair<string, string>> fields =
        [
            new("x-amz-algorithm", Algorithm),
            new("x-amz-credential", CredentialOf(credentials, region, service, nowUtc)),
            new("x-amz-date", AmzDate(nowUtc))
        ];
        if (credentials.SessionToken is { } sessionToken)
            fields.Add(new(SessionTokenHeader, sessionToken));
        return fields;
    }

    /// <summary>The signature of an upload form's policy, given in base64 as the form sends it.</summary>
    public static string SignPolicy(
        string base64Policy, AwsCredentials credentials, string region, string service, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(base64Policy);
        ArgumentNullException.ThrowIfNull(credentials);
        return HexLower(HmacSha256(GetSigningKey(credentials.SecretAccessKey, DateStamp(nowUtc), region, service), base64Policy));
    }

    /// <summary>
    /// The <c>Authorization</c> value for a request whose signed headers are given with lower-case
    /// names and trimmed values. Separate from <see cref="SignPost"/> so it can be checked against
    /// AWS's published test suite.
    /// </summary>
    internal static string BuildAuthorization(
        string method,
        string canonicalUri,
        string canonicalQuery,
        IReadOnlyDictionary<string, string> headers,
        string payloadHash,
        AwsCredentials credentials,
        string region,
        string service,
        DateTimeOffset nowUtc)
    {
        var (signedHeaders, signature) = SignRequest(
            method, canonicalUri, canonicalQuery, headers, payloadHash, credentials, region, service, nowUtc);
        return Algorithm + " Credential=" + CredentialOf(credentials, region, service, nowUtc)
            + ", SignedHeaders=" + signedHeaders
            + ", Signature=" + signature;
    }

    private static (string SignedHeaders, string Signature) SignRequest(
        string method,
        string canonicalUri,
        string canonicalQuery,
        IReadOnlyDictionary<string, string> headers,
        string payloadHash,
        AwsCredentials credentials,
        string region,
        string service,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(credentials);

        var ordered = headers.OrderBy(h => h.Key, StringComparer.Ordinal).ToList();
        var canonicalHeaders = string.Concat(ordered.Select(h => h.Key + ":" + h.Value + "\n"));
        var signedHeaders = string.Join(";", ordered.Select(h => h.Key));

        var canonicalRequest =
            method + "\n"
            + canonicalUri + "\n"
            + canonicalQuery + "\n"
            + canonicalHeaders + "\n"
            + signedHeaders + "\n"
            + payloadHash;

        var stringToSign =
            Algorithm + "\n"
            + AmzDate(nowUtc) + "\n"
            + ScopeOf(region, service, nowUtc) + "\n"
            + HexLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));

        var signingKey = GetSigningKey(credentials.SecretAccessKey, DateStamp(nowUtc), region, service);
        return (signedHeaders, HexLower(HmacSha256(signingKey, stringToSign)));
    }

    private static string CredentialOf(AwsCredentials credentials, string region, string service, DateTimeOffset nowUtc)
        => credentials.AccessKeyId + "/" + ScopeOf(region, service, nowUtc);

    private static string ScopeOf(string region, string service, DateTimeOffset nowUtc)
        => DateStamp(nowUtc) + "/" + region + "/" + service + "/aws4_request";

    private static string DateStamp(DateTimeOffset nowUtc)
        => nowUtc.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static string AmzDate(DateTimeOffset nowUtc)
        => nowUtc.UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);

    private static byte[] GetSigningKey(string secret, string dateStamp, string region, string service)
    {
        var kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secret), dateStamp);
        var kRegion = HmacSha256(kDate, region);
        var kService = HmacSha256(kRegion, service);
        return HmacSha256(kService, "aws4_request");
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }

    private static string HexLower(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}

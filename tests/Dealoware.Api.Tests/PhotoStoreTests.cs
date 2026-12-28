using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Mail;
using Dealoware.Infrastructure.Photos;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-03, and the store's half of T23-13 (task document 3.1, 3.4, 3.6): the signed upload form, the
/// signed read address, the store's own calls and what each of its failures means. The signatures are
/// checked against the two examples of the S3 developer guide. No test calls AWS.
/// </summary>
public class PhotoStoreTests
{
    // The example credentials of AWS's own documentation.
    private const string GuideKeyId = "AKIA" + "IOSFODNN7EXAMPLE";
    private const string GuideSigningKey = "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    private const string KeyId = "ROLETESTKEYID";
    private const string SigningKey = "made-up-role-signing-value";
    private const string SessionToken = "made-up/session+token==";
    private const string Bucket = "test-photo-store";
    private const string Region = "test-region";
    private const string Host = "test-photo-store.s3.test-region.amazonaws.com";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 15, 250, TimeSpan.Zero);
    private static readonly Guid PhotoId = Guid.Parse("0b7e4a52-6f0c-4f7e-9d55-1c1f0a9be001");

    private sealed class SetCredentials(AwsCredentials credentials) : IAwsCredentialSource
    {
        public ValueTask<AwsCredentials> GetCredentialsAsync(CancellationToken cancellationToken) => ValueTask.FromResult(credentials);
    }

    private static S3PhotoStore Store(StubHttpHandler? handler = null, DateTimeOffset? credentialsEnd = null, TimeSpan? deadline = null)
        => new(
            Bucket,
            Region,
            new HttpClient(handler ?? new StubHttpHandler(_ => throw new InvalidOperationException("No call was expected."))),
            new SetCredentials(new AwsCredentials(KeyId, SigningKey, SessionToken, credentialsEnd ?? Now.AddHours(6))),
            () => Now,
            deadline);

    private static HttpResponseMessage Refusal(HttpStatusCode status, string code)
        => new(status) { Content = new StringContent($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Error><Code>{code}</Code><Message>sentinel-answer</Message></Error>") };

    // ---- The signatures ----------------------------------------------------------------------

    [Fact]
    public void T23_03_TheUploadSignature_MatchesTheGuidesExample()
    {
        // "Example: Browser-Based Upload using HTTP POST": the policy with its CRLF line ends.
        var policy = string.Join("\r\n",
            """{ "expiration": "2015-12-30T12:00:00.000Z",""",
            """  "conditions": [""",
            """    {"bucket": "sigv4examplebucket"},""",
            """    ["starts-with", "$key", "user/user1/"],""",
            """    {"acl": "public-read"},""",
            """    {"success_action_redirect": "http://sigv4examplebucket.s3.amazonaws.com/successful_upload.html"},""",
            """    ["starts-with", "$Content-Type", "image/"],""",
            """    {"x-amz-meta-uuid": "14365123651274"},""",
            """    {"x-amz-server-side-encryption": "AES256"},""",
            """    ["starts-with", "$x-amz-meta-tag", ""],""",
            "",
            "    {\"x-amz-credential\": \"" + GuideKeyId + "/20151229/us-east-1/s3/aws4_request\"},",
            """    {"x-amz-algorithm": "AWS4-HMAC-SHA256"},""",
            """    {"x-amz-date": "20151229T000000Z" }""",
            "  ]",
            "}");

        var signature = AwsSigV4Signer.SignPolicy(
            Convert.ToBase64String(Encoding.UTF8.GetBytes(policy)),
            new AwsCredentials(GuideKeyId, GuideSigningKey),
            "us-east-1",
            "s3",
            new DateTimeOffset(2015, 12, 29, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal("8afdbf4008c03f22c2cd3cdb72e4afbb1f6a588f3255ac628749a66d7f09699e", signature);
    }

    [Fact]
    public void T23_03_TheReadSignature_MatchesTheGuidesExample()
    {
        // "Authenticating Requests: Using Query Parameters": GET test.txt for 24 hours.
        var url = AwsSigV4Signer.PresignGet(
            "examplebucket.s3.amazonaws.com",
            "/test.txt",
            TimeSpan.FromSeconds(86_400),
            new AwsCredentials(GuideKeyId, GuideSigningKey),
            "us-east-1",
            "s3",
            new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(
            "https://examplebucket.s3.amazonaws.com/test.txt?X-Amz-Algorithm=AWS4-HMAC-SHA256"
            + "&X-Amz-Credential=" + GuideKeyId + "%2F20130524%2Fus-east-1%2Fs3%2Faws4_request"
            + "&X-Amz-Date=20130524T000000Z&X-Amz-Expires=86400&X-Amz-SignedHeaders=host"
            + "&X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404",
            url);
    }

    // ---- The upload form ---------------------------------------------------------------------

    [Fact]
    public async Task T23_03_TheUploadForm_HoldsTheStoreToTheNameTheTypeTheSizeAndTheEnd()
    {
        var name = PhotoFiles.Original(PhotoId);
        var upload = await Store().MakeUploadAsync(name, "image/png");

        Assert.Equal($"https://{Host}/", upload.Url);
        Assert.Equal(Now.AddMinutes(10), upload.ExpiresAt);
        Assert.Equal(
            ["key", "Content-Type", "x-amz-algorithm", "x-amz-credential", "x-amz-date", "x-amz-security-token", "policy", "x-amz-signature"],
            upload.Fields.Keys);
        Assert.Equal("uploads/0b7e4a52-6f0c-4f7e-9d55-1c1f0a9be001", upload.Fields["key"]);
        Assert.Equal("image/png", upload.Fields["Content-Type"]);

        using var policy = JsonDocument.Parse(Convert.FromBase64String(upload.Fields["policy"]));
        Assert.Equal("2026-12-28T09:40:15.250Z", policy.RootElement.GetProperty("expiration").GetString());
        var exact = new Dictionary<string, string>();
        var others = new List<string>();
        foreach (var condition in policy.RootElement.GetProperty("conditions").EnumerateArray())
        {
            if (condition.ValueKind == JsonValueKind.Object)
            {
                var one = Assert.Single(condition.EnumerateObject());
                exact.Add(one.Name, one.Value.GetString()!);
            }
            else
            {
                others.Add(condition.GetRawText());
            }
        }

        // Every field is held to its value; only the policy and its signature cannot name themselves.
        var expected = upload.Fields.Where(f => f.Key is not ("policy" or "x-amz-signature")).ToDictionary();
        expected["bucket"] = Bucket;
        Assert.Equal(expected.OrderBy(f => f.Key), exact.OrderBy(f => f.Key));
        Assert.Equal(["[\"content-length-range\",1,10485760]"], others);

        // The signature again, step by step and apart from the signer.
        static byte[] Hmac(byte[] key, string text) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text));
        var key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + SigningKey), "20261228"), Region), "s3"), "aws4_request");
        Assert.Equal(Convert.ToHexStringLower(Hmac(key, upload.Fields["policy"])), upload.Fields["x-amz-signature"]);
        Assert.Equal($"{KeyId}/20261228/{Region}/s3/aws4_request", upload.Fields["x-amz-credential"]);
        Assert.Equal(SessionToken, upload.Fields["x-amz-security-token"]);
    }

    [Theory]
    [InlineData("image/heic")]
    [InlineData("image/gif")]
    [InlineData("image/svg+xml")]
    [InlineData("IMAGE/JPEG")]
    [InlineData("")]
    public async Task T23_03_AnotherType_GetsNoForm(string contentType)
        => await Assert.ThrowsAsync<ArgumentException>(() => Store().MakeUploadAsync(PhotoFiles.Original(PhotoId), contentType));

    [Theory]
    [InlineData("")]
    [InlineData("/uploads/a")]
    [InlineData("uploads/../photos/a")]
    [InlineData("uploads//a")]
    [InlineData("uploads/a b")]
    [InlineData("uploads/a?x-id=1")]
    [InlineData("uploads/Name.jpg")]
    public async Task T23_03_AnotherName_GetsNothing(string name)
    {
        var store = Store();
        await Assert.ThrowsAsync<ArgumentException>(() => store.MakeUploadAsync(name, "image/jpeg"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.MakeReadAddressAsync(name));
        await Assert.ThrowsAsync<ArgumentException>(() => store.GetAsync(name));
        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteAsync(name));
    }

    // ---- The read address, and the end of both -------------------------------------------------

    [Fact]
    public async Task T23_03_TheReadAddress_IsOfOneFile_ForTenMinutes()
    {
        var address = await Store().MakeReadAddressAsync(PhotoFiles.Large(PhotoId, 3));

        var uri = new Uri(address.Url);
        Assert.Equal($"https://{Host}/photos/0b7e4a52-6f0c-4f7e-9d55-1c1f0a9be001/3/large.jpg", uri.GetLeftPart(UriPartial.Path));
        var query = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("600", query["X-Amz-Expires"]);
        Assert.Equal("host", query["X-Amz-SignedHeaders"]);
        Assert.Equal(SessionToken, query["X-Amz-Security-Token"]);
        Assert.Matches("^[0-9a-f]{64}$", query["X-Amz-Signature"]!);
        Assert.Equal(Now.AddMinutes(10), address.ExpiresAt);
    }

    [Fact]
    public async Task T23_03_NeitherAddress_OutlivesTheCredentials()
    {
        var end = Now.AddSeconds(200.75);
        var store = Store(credentialsEnd: end);

        var upload = await store.MakeUploadAsync(PhotoFiles.Original(PhotoId), "image/jpeg");
        var address = await store.MakeReadAddressAsync(PhotoFiles.Small(PhotoId, 1));

        Assert.Equal(Now.AddSeconds(200), upload.ExpiresAt);
        using var policy = JsonDocument.Parse(Convert.FromBase64String(upload.Fields["policy"]));
        Assert.Equal(upload.ExpiresAt, policy.RootElement.GetProperty("expiration").GetDateTimeOffset());
        Assert.Equal(Now.AddSeconds(200), address.ExpiresAt);
        Assert.Contains("&X-Amz-Expires=200&", address.Url, StringComparison.Ordinal);
        Assert.True(upload.ExpiresAt <= end && address.ExpiresAt <= end);

        var over = await Assert.ThrowsAsync<PhotoStoreException>(
            () => Store(credentialsEnd: Now.AddMilliseconds(500)).MakeReadAddressAsync(PhotoFiles.Small(PhotoId, 1)));
        Assert.Equal(PhotoStoreFault.Unavailable, over.Fault);
    }

    [Fact]
    public async Task T23_03_TheNames_HoldThePhotosIdAndTheAttemptOnly_AndNoAddressIsWrittenOut()
    {
        Assert.Equal($"uploads/{PhotoId}", PhotoFiles.Original(PhotoId));
        Assert.Equal($"photos/{PhotoId}/2/large.jpg", PhotoFiles.Large(PhotoId, 2));
        Assert.Equal($"photos/{PhotoId}/2/small.jpg", PhotoFiles.Small(PhotoId, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PhotoFiles.Large(PhotoId, 0));

        var upload = await Store().MakeUploadAsync(PhotoFiles.Original(PhotoId), "image/jpeg");
        var address = await Store().MakeReadAddressAsync(PhotoFiles.Large(PhotoId, 1));
        Assert.Equal(nameof(PhotoUpload), upload.ToString());
        Assert.Equal(nameof(PhotoAddress), address.ToString());
    }

    // ---- The engine's own calls ----------------------------------------------------------------

    [Fact]
    public async Task Put_Get_Delete_AreSignedRequestsOfOneFile()
    {
        var picture = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        var handler = new StubHttpHandler(request => request.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(picture) }
            : new HttpResponseMessage(request.Method == HttpMethod.Put ? HttpStatusCode.OK : HttpStatusCode.NoContent));
        var store = Store(handler);
        var name = PhotoFiles.Large(PhotoId, 1);

        await store.PutAsync(name, picture);
        Assert.Equal(picture, await store.GetAsync(name));
        await store.DeleteAsync(name);

        Assert.Equal([HttpMethod.Put, HttpMethod.Get, HttpMethod.Delete], handler.Requests.Select(r => r.Method));
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal($"https://{Host}/{name}", request.Uri.AbsoluteUri);
            Assert.Equal(SessionToken, request.Headers["x-amz-security-token"]);
            Assert.Equal("20261228T093015Z", request.Headers["x-amz-date"]);
            Assert.EndsWith(
                ", Signature=" + RecomputedSignature.Of(request, SigningKey, Region, "s3"),
                request.Headers["Authorization"], StringComparison.Ordinal);
        });
        // A request without a body is signed with the hash of nothing.
        Assert.All(handler.Requests.Skip(1), request => Assert.Equal(Convert.ToHexStringLower(SHA256.HashData([])), request.Headers["x-amz-content-sha256"]));
        var put = handler.Requests[0];
        Assert.Equal("image/jpeg", put.Headers["Content-Type"]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(picture)), put.Headers["x-amz-content-sha256"]);
        Assert.StartsWith(
            $"AWS4-HMAC-SHA256 Credential={KeyId}/20261228/{Region}/s3/aws4_request, "
            + "SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token, Signature=",
            put.Headers["Authorization"], StringComparison.Ordinal);
        Assert.Contains("SignedHeaders=host;x-amz-content-sha256;x-amz-date;x-amz-security-token, ", handler.Requests[1].Headers["Authorization"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "AccessDenied", PhotoStoreFault.NotThere)]
    [InlineData(HttpStatusCode.NotFound, "NoSuchKey", PhotoStoreFault.NotThere)]
    // The engine's own trouble, not a missing file.
    [InlineData(HttpStatusCode.Forbidden, "SignatureDoesNotMatch", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, "RequestTimeTooSkewed", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.Forbidden, "InvalidAccessKeyId", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, "NoSuchBucket", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, "ExpiredToken", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "SlowDown", PhotoStoreFault.Unavailable)]
    [InlineData(HttpStatusCode.TemporaryRedirect, "TemporaryRedirect", PhotoStoreFault.Unavailable)]
    public async Task T23_13_ARefusedRead_IsAMissingFileOnlyWhenTheStoreSaysSo(HttpStatusCode status, string code, PhotoStoreFault fault)
    {
        var failed = await Assert.ThrowsAsync<PhotoStoreException>(
            () => Store(new StubHttpHandler(_ => Refusal(status, code))).GetAsync(PhotoFiles.Original(PhotoId)));

        Assert.Equal((fault, "http-" + (int)status), (failed.Fault, failed.Reason));
        AssertTellsNothing(failed);
    }

    [Fact]
    public async Task T23_13_ARefusedWriteOrDelete_IsWorthAnotherTry_AndADeleteOfNothingIsDone()
    {
        var refusing = Store(new StubHttpHandler(_ => Refusal(HttpStatusCode.Forbidden, "AccessDenied")));
        foreach (var call in new Func<Task>[]
                 {
                     () => refusing.PutAsync(PhotoFiles.Small(PhotoId, 1), new byte[] { 1 }),
                     () => refusing.DeleteAsync(PhotoFiles.Small(PhotoId, 1))
                 })
        {
            Assert.Equal(PhotoStoreFault.Unavailable, (await Assert.ThrowsAsync<PhotoStoreException>(call)).Fault);
        }

        await Store(new StubHttpHandler(_ => Refusal(HttpStatusCode.NotFound, "NoSuchKey"))).DeleteAsync(PhotoFiles.Small(PhotoId, 1));
        // The store itself is not found: nothing was deleted.
        var gone = Store(new StubHttpHandler(_ => Refusal(HttpStatusCode.NotFound, "NoSuchBucket")));
        var failed = await Assert.ThrowsAsync<PhotoStoreException>(() => gone.DeleteAsync(PhotoFiles.Small(PhotoId, 1)));
        Assert.Equal((PhotoStoreFault.Unavailable, "http-404"), (failed.Fault, failed.Reason));
    }

    [Fact]
    public async Task T23_13_AStoreThatIsDownOrSlow_IsUnavailable_AndTheCallersOwnStopGoesThrough()
    {
        var name = PhotoFiles.Original(PhotoId);
        var down = await Assert.ThrowsAsync<PhotoStoreException>(
            () => Store(new StubHttpHandler(_ => throw new HttpRequestException("sentinel " + Host))).GetAsync(name));
        Assert.Equal((PhotoStoreFault.Unavailable, "unreachable"), (down.Fault, down.Reason));
        AssertTellsNothing(down);

        var slowStore = new StubHttpHandler { Delay = TimeSpan.FromMinutes(5) };
        var slow = await Assert.ThrowsAsync<PhotoStoreException>(
            () => Store(slowStore, deadline: TimeSpan.FromMilliseconds(50)).GetAsync(name));
        Assert.Equal((PhotoStoreFault.Unavailable, "timeout"), (slow.Fault, slow.Reason));

        using var stopped = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store(slowStore).GetAsync(name, stopped.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFileOverTenMegabytes_IsNotReadToItsEnd(bool saysItsLength)
    {
        var most = new byte[PhotoLimits.MaxUploadBytes];
        var exact = Store(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = Body(most) }));
        Assert.Equal(most.Length, (await exact.GetAsync(PhotoFiles.Original(PhotoId))).Length);

        var over = Store(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = Body(new byte[most.Length + 1]) }));
        Assert.Equal(PhotoStoreFault.TooLarge, (await Assert.ThrowsAsync<PhotoStoreException>(() => over.GetAsync(PhotoFiles.Original(PhotoId)))).Fault);

        HttpContent Body(byte[] bytes) => saysItsLength ? new ByteArrayContent(bytes) : new UnsizedContent(bytes);
    }

    private sealed class UnsizedContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static void AssertTellsNothing(Exception failed)
    {
        Assert.Null(failed.InnerException);
        foreach (var text in new[] { "sentinel", Host, Bucket, PhotoId.ToString(), KeyId, SessionToken })
            Assert.DoesNotContain(text, failed.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // ---- The store in memory ---------------------------------------------------------------------

    private sealed class SetClock : TimeProvider
    {
        public DateTimeOffset At { get; set; } = Now;

        public override DateTimeOffset GetUtcNow() => At;
    }

    [Fact]
    public async Task TheStoreInMemory_TakesWhatTheRealOneTakes()
    {
        var clock = new SetClock();
        var store = new MemoryPhotoStore(clock);
        var name = PhotoFiles.Original(PhotoId);
        var upload = await store.MakeUploadAsync(name, "image/jpeg");
        byte[] file = [1, 2, 3];

        Assert.False(store.Upload(Changed("key", PhotoFiles.Original(Guid.NewGuid())), file));
        Assert.False(store.Upload(Changed("Content-Type", "text/html"), file));
        Assert.False(store.Upload(Changed("x-amz-signature", "0"), file));
        Assert.False(store.Upload(upload.Fields, []));
        Assert.False(store.Upload(upload.Fields, new byte[PhotoLimits.MaxUploadBytes + 1]));
        Assert.Equal(PhotoStoreFault.NotThere, (await Assert.ThrowsAsync<PhotoStoreException>(() => store.GetAsync(name))).Fault);

        Assert.True(store.Upload(upload.Fields, file));
        Assert.Equal(file, await store.GetAsync(name));
        var address = await store.MakeReadAddressAsync(name);
        Assert.Equal(file, store.Open(address.Url));

        clock.At = Now.AddMinutes(10);
        Assert.False(store.Upload(upload.Fields, file));
        Assert.Null(store.Open(address.Url));

        store.Fail = _ => new PhotoStoreException(PhotoStoreFault.Unavailable, "down");
        await Assert.ThrowsAsync<PhotoStoreException>(() => store.DeleteAsync(name));
        store.Fail = null;
        await store.DeleteAsync(name);
        await store.DeleteAsync(name);
        Assert.Empty(store.Names);

        Dictionary<string, string> Changed(string field, string value) => new(upload.Fields) { [field] = value };
    }
}

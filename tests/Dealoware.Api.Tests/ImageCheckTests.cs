using System.Net;
using System.Text.Json;
using Dealoware.Domain.Photos;
using Dealoware.Infrastructure.Mail;
using Dealoware.Infrastructure.Photos;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-33 (task document 3.6): the image check's adapter against the requests and the answers of the
/// service's own documentation: words of every score asked for, the lines with their words, the labels
/// with their parents, and what each failure means. An answer with a part missing is a failure. No
/// test calls AWS.
/// </summary>
public class ImageCheckTests
{
    private const string Region = "test-region";
    private const string TextAction = "RekognitionService.DetectText";
    private const string LabelsAction = "RekognitionService.DetectModerationLabels";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 30, 15, TimeSpan.Zero);
    private static readonly byte[] Picture = [0xFF, 0xD8, 0xFF, 0xE0, 10, 20, 30, 40];

    // The developer guide's DetectText answer, with its outlines cut short.
    private const string GuideText = """
        {"TextDetections":[
          {"Confidence":99.35693359375,"DetectedText":"IT'S","Geometry":{"BoundingBox":{"Height":0.09,"Left":0.66,"Top":0.18,"Width":0.14}},"Id":0,"Type":"LINE"},
          {"Confidence":99.6207275390625,"DetectedText":"MONDAY","Geometry":{"BoundingBox":{"Height":0.11,"Left":0.55,"Top":0.35,"Width":0.39}},"Id":1,"Type":"LINE"},
          {"Confidence":99.6160888671875,"DetectedText":"but keep","Geometry":{"BoundingBox":{"Height":0.08,"Left":0.63,"Top":0.52,"Width":0.20}},"Id":2,"Type":"LINE"},
          {"Confidence":88.95134735107422,"DetectedText":"Smiling","Geometry":{"BoundingBox":{"Height":0.43,"Left":0.46,"Top":0.56,"Width":0.53}},"Id":3,"Type":"LINE"},
          {"Confidence":99.35693359375,"DetectedText":"IT'S","Id":4,"ParentId":0,"Type":"WORD"},
          {"Confidence":99.6207275390625,"DetectedText":"MONDAY","Id":5,"ParentId":1,"Type":"WORD"},
          {"Confidence":99.96778869628906,"DetectedText":"but","Id":6,"ParentId":2,"Type":"WORD"},
          {"Confidence":99.26438903808594,"DetectedText":"keep","Id":7,"ParentId":2,"Type":"WORD"},
          {"Confidence":41.5,"DetectedText":"Smiling","Id":8,"ParentId":3,"Type":"WORD"}
        ],"TextModelVersion":"3.0"}
        """;

    // The developer guide's DetectModerationLabels answer.
    private const string GuideLabels = """
        {"ModerationLabels":[
          {"Confidence":99.44782257080078,"Name":"Smoking","ParentName":"Drugs & Tobacco Paraphernalia & Use","TaxonomyLevel":3},
          {"Confidence":99.44782257080078,"Name":"Drugs & Tobacco Paraphernalia & Use","ParentName":"Drugs & Tobacco","TaxonomyLevel":2},
          {"Confidence":99.44782257080078,"Name":"Drugs & Tobacco","ParentName":"","TaxonomyLevel":1}
        ],"ModerationModelVersion":"7.0","ContentTypes":[{"Confidence":99.9999008178711,"Name":"Illustrated"}]}
        """;

    private const string NoText = """{"TextDetections":[],"TextModelVersion":"3.0"}""";
    private const string NoLabels = """{"ModerationLabels":[],"ModerationModelVersion":"7.0","ContentTypes":[]}""";

    private sealed class SetCredentials : IAwsCredentialSource
    {
        public ValueTask<AwsCredentials> GetCredentialsAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(new AwsCredentials("ROLETESTKEYID", "made-up-role-signing-value", "made-up-session-token", Now.AddHours(1)));
    }

    private static StubHttpHandler Answering(string text, string labels)
        => new(request => StubHttpHandler.Json(request.Headers.GetValues("X-Amz-Target").Single() == TextAction ? text : labels));

    private static RekognitionImageCheck Check(StubHttpHandler handler, TimeSpan? deadline = null)
        => new(Region, new HttpClient(handler), new SetCredentials(), () => Now, deadline);

    [Fact]
    public async Task T23_33_BothRequests_AreAsDocumented_AndSigned()
    {
        var handler = Answering(NoText, NoLabels);

        await Check(handler).CheckAsync(Picture);

        Assert.Equal([LabelsAction, TextAction], handler.Requests.Select(r => r.Headers["X-Amz-Target"]).Order(StringComparer.Ordinal));
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://rekognition.test-region.amazonaws.com/", request.Uri.AbsoluteUri);
            Assert.Equal("application/x-amz-json-1.1", request.Headers["Content-Type"]);
            Assert.StartsWith(
                "AWS4-HMAC-SHA256 Credential=ROLETESTKEYID/20261228/test-region/rekognition/aws4_request, "
                + "SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date;x-amz-security-token;x-amz-target, Signature=",
                request.Headers["Authorization"], StringComparison.Ordinal);
        });

        // The picture and what is asked for, and nothing else.
        var image = JsonSerializer.Serialize(new { Bytes = Convert.ToBase64String(Picture) });
        AssertJson($$$$"""{"Image":{{{{image}}}},"Filters":{"WordFilter":{"MinConfidence":0}}}""", Sent(TextAction));
        AssertJson($$$$"""{"Image":{{{{image}}}},"MinConfidence":50}""", Sent(LabelsAction));

        string Sent(string action) => handler.Requests.Single(r => r.Headers["X-Amz-Target"] == action).Body;

        static void AssertJson(string expected, string actual)
        {
            using var one = JsonDocument.Parse(expected);
            using var other = JsonDocument.Parse(actual);
            Assert.True(JsonElement.DeepEquals(one.RootElement, other.RootElement));
        }
    }

    [Fact]
    public async Task T23_33_TheGuidesAnswers_AreRead_LineByLineAndLabelByLabel()
    {
        var result = await Check(Answering(GuideText, GuideLabels)).CheckAsync(Picture);

        Assert.Equal(["IT'S", "MONDAY", "but keep", "Smiling"], result.Lines.Select(l => l.Text));
        Assert.Equal(["but", "keep"], result.Lines[2].Words.Select(w => w.Text));
        Assert.Equal(99.96778869628906, result.Lines[2].Words[0].Score);
        // Far under the service's own limit of 80, and still here.
        Assert.Equal(41.5, Assert.Single(result.Lines[3].Words).Score);
        Assert.Equal(5, result.WordCount);

        Assert.Equal(
            [
                new ImageLabel("Smoking", "Drugs & Tobacco Paraphernalia & Use", 99.44782257080078),
                new ImageLabel("Drugs & Tobacco Paraphernalia & Use", "Drugs & Tobacco", 99.44782257080078),
                new ImageLabel("Drugs & Tobacco", null, 99.44782257080078)
            ],
            result.Labels);

        // The text read is in nothing that could be written to a log.
        foreach (var text in new[] { result.ToString(), result.Lines[1].ToString(), result.Lines[1].Words[0].ToString() })
            Assert.DoesNotContain("MONDAY", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T23_33_NoTextIsLost_WhenAWordHasNoLineOrALineNoWord()
    {
        const string text = """
            {"TextDetections":[
              {"Confidence":95.0,"DetectedText":"alone","Id":0,"Type":"LINE"},
              {"Confidence":70.0,"DetectedText":"stray","Id":7,"ParentId":3,"Type":"WORD"},
              {"Confidence":60.0,"DetectedText":"lost","Id":8,"Type":"WORD"}]}
            """;

        var result = await Check(Answering(text, NoLabels)).CheckAsync(Picture);

        Assert.Equal(["alone", "stray", "lost"], result.Lines.Select(l => l.Text));
        Assert.Equal([95.0, 70.0, 60.0], result.Lines.Select(l => Assert.Single(l.Words).Score));
    }

    [Theory]
    [InlineData("""{"TextModelVersion":"3.0"}""", NoLabels)]
    [InlineData("""{"TextDetections":null}""", NoLabels)]
    [InlineData("""{"TextDetections":[{"DetectedText":"a","Id":0,"Type":"LINE"}]}""", NoLabels)]
    [InlineData("""{"TextDetections":[{"Confidence":90,"Id":0,"Type":"LINE"}]}""", NoLabels)]
    [InlineData("""{"TextDetections":[{"Confidence":90,"DetectedText":"a","Id":0,"Type":"PAGE"}]}""", NoLabels)]
    [InlineData(NoText, """{"ModerationModelVersion":"7.0"}""")]
    [InlineData(NoText, """{"ModerationLabels":[{"Name":"Weapons","ParentName":"Violence"}]}""")]
    [InlineData(NoText, """{"ModerationLabels":[{"Confidence":"high","Name":"Weapons"}]}""")]
    [InlineData(NoText, "<html>")]
    [InlineData(NoText, "[]")]
    [InlineData("", NoLabels)]
    public async Task T23_33_AnAnswerThatIsNotUnderstood_IsAFailure_NeverNothingFound(string text, string labels)
    {
        var failed = await Assert.ThrowsAsync<ImageCheckException>(() => Check(Answering(text, labels)).CheckAsync(Picture));

        Assert.Equal((ImageCheckFault.Unavailable, "bad-answer"), (failed.Fault, failed.Reason));
        Assert.Null(failed.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "ProvisionedThroughputExceededException", ImageCheckFault.Unavailable, "over-rate")]
    [InlineData(HttpStatusCode.BadRequest, "ThrottlingException", ImageCheckFault.Unavailable, "over-rate")]
    [InlineData(HttpStatusCode.InternalServerError, "ThrottlingException", ImageCheckFault.Unavailable, "http-500")]
    [InlineData(HttpStatusCode.InternalServerError, "InternalServerError", ImageCheckFault.Unavailable, "http-500")]
    [InlineData(HttpStatusCode.BadRequest, "AccessDeniedException", ImageCheckFault.Unavailable, "access-denied")]
    [InlineData(HttpStatusCode.BadRequest, "InvalidParameterException", ImageCheckFault.Unavailable, "http-400")]
    [InlineData(HttpStatusCode.BadRequest, "InvalidImageFormatException", ImageCheckFault.Picture, "invalid-image-format")]
    [InlineData(HttpStatusCode.BadRequest, "com.amazonaws.rekognition#ImageTooLargeException", ImageCheckFault.Picture, "image-too-large")]
    public async Task T23_33_EachError_SaysWhetherAnotherTryHelps(HttpStatusCode status, string type, ImageCheckFault fault, string reason)
    {
        // One of the two calls fails; the check has no half answer.
        foreach (var failing in new[] { TextAction, LabelsAction })
        {
            var handler = new StubHttpHandler(request => request.Headers.GetValues("X-Amz-Target").Single() == failing
                ? StubHttpHandler.Json(JsonSerializer.Serialize(new { __type = type, Message = "sentinel-answer" }), status)
                : StubHttpHandler.Json(failing == TextAction ? NoLabels : NoText));

            var failed = await Assert.ThrowsAsync<ImageCheckException>(() => Check(handler).CheckAsync(Picture));

            Assert.Equal((fault, reason), (failed.Fault, failed.Reason));
            Assert.DoesNotContain("sentinel", failed.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task T23_33_ASlowOrUnreachableService_IsUnavailable_AndTheCallersOwnStopGoesThrough()
    {
        var slow = new StubHttpHandler { Delay = TimeSpan.FromMinutes(5) };
        var late = await Assert.ThrowsAsync<ImageCheckException>(() => Check(slow, TimeSpan.FromMilliseconds(50)).CheckAsync(Picture));
        Assert.Equal((ImageCheckFault.Unavailable, "timeout"), (late.Fault, late.Reason));

        var down = new StubHttpHandler(_ => throw new HttpRequestException("sentinel"));
        var gone = await Assert.ThrowsAsync<ImageCheckException>(() => Check(down).CheckAsync(Picture));
        Assert.Equal((ImageCheckFault.Unavailable, "unreachable"), (gone.Fault, gone.Reason));

        using var stopped = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Check(slow).CheckAsync(Picture, stopped.Token));
    }

    [Fact]
    public async Task TheCheckWithSetAnswers_FindsNothing_UntilToldOtherwise()
    {
        var check = new SetAnswersImageCheck();
        Assert.Same(SetAnswersImageCheck.Nothing, await check.CheckAsync(Picture));

        check.Answer = _ => throw new ImageCheckException(ImageCheckFault.Unavailable, "down");
        await Assert.ThrowsAsync<ImageCheckException>(() => check.CheckAsync(Picture));
    }
}

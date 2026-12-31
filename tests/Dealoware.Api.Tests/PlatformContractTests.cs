using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.Api.Events;
using Dealoware.Api.Platform;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Ratings;
using Dealoware.Infrastructure.Contracts;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Photos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.PlatformContractExamples;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T25-22, T25-23, T25-24 (T25e, the engine's side of the contract with the Platform): the
/// folder <c>contracts/platform/v1/</c> against the engine's own code.
/// <list type="bullet">
/// <item>Each signed call of <c>requests/</c> gives its <c>Dealoware-Platform</c> header byte for
/// byte (the HMAC is deterministic), the engine's verifier takes it, and refuses it with any part
/// changed.</item>
/// <item>Each signed call, sent through the engine's real pipeline with its fixed IDs mapped to
/// things made for real, is answered with its <c>expectedStatus</c>, and the engine takes what its
/// body and query say; every <c>/platform</c> route of the engine has an example.</item>
/// <item>Each event message of <c>messages/</c> is the body the engine's writer gives for the same
/// event, byte for byte; its signature (and the deal's) checks with the published key (ES256 is
/// not deterministic, so a signature is verified, never compared); one changed byte fails both.
/// The deal inside the <c>deal</c> example is the deal the engine writes on a real accept, and each
/// message's <c>by</c>, <c>reason</c> and members are those of a message the engine sends for an
/// event it records on real moves. T64-08: the counter's example is the mover's own copy of a
/// move its assistant made at the doorway, and names that assistant bot, never another's.</item>
/// <item>The largest deal message the engine can make stays within <c>maxMessageBytes</c>.</item>
/// <item>Outside Development the engine refuses the published test-only keys.</item>
/// </list>
/// A change to the signed text, a route's target, a body's shape or a message's format fails this
/// class. Runs on SQLite, and in CI's PostgreSQL job, which names it.
/// </summary>
public class PlatformContractTests
{
    /// <summary>The cap the T25 task document sets on <c>maxMessageBytes</c>: 16 MiB.</summary>
    private const long MostMessageBytes = 16L * 1024 * 1024;

    private readonly ITestOutputHelper _output;

    public PlatformContractTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public static TheoryData<string> RequestNames() => Data(PlatformContract.Names("requests"));

    public static TheoryData<string> MessageNames() => Data(PlatformContract.Names("messages"));

    public static TheoryData<string, string> RequestChanges()
    {
        var data = new TheoryData<string, string>();
        foreach (var name in PlatformContract.Names("requests"))
        {
            foreach (var change in new[] { "method", "target", "body", "authorization", "idempotency-key", "time", "nonce", "signature", "key-id" })
                data.Add(name, change);

            // T28: version 2 signs two more headers; version 1 may not have the If-Match it does not sign.
            foreach (var change in RequestExample.Read(name).SignatureVersion == 2 ? new[] { "content-type", "if-match", "version" } : ["if-match"])
                data.Add(name, change);
        }

        return data;
    }

    /// <summary>T67: the example of a start on a listing where the caller has a live negotiation.</summary>
    private const string StartExisting = "36-assistant-start-existing";

    // ---- The folder ----

    [Fact]
    public void T25_22_TheFolder_HoldsAnExampleOfEverySignedCall_AndAMessageOfEveryEventType()
    {
        Assert.Equal(Requests.Select(r => r.Name), PlatformContract.Names("requests"));
        Assert.Equal(Messages.Select(m => m.Name), PlatformContract.Names("messages"));
        Assert.Equal(EngineEvent.Types.Order(StringComparer.Ordinal), Messages.Select(m => m.Type).Order(StringComparer.Ordinal));
        foreach (var spec in Messages)
            Assert.Equal(spec.Type, MessageExample.Read(spec.Name).Type);

        // The powers' routes, a pass, a request key and an encoded target are all among the calls.
        var requests = PlatformContract.Names("requests").Select(RequestExample.Read).ToList();
        foreach (var route in new[] { "/platform/participants", "/contact", "/bots", "/key", "/cancel", "/platform/passes", "/platform/sessions/end", "/rating" })
            Assert.Contains(requests, r => r.Target.Contains(route, StringComparison.Ordinal));
        Assert.Contains(requests, r => r.Authorization is not null && r.IdempotencyKey is not null);
        Assert.Contains(requests, r => r.Target.Contains('%', StringComparison.Ordinal) && r.Target.Contains('?', StringComparison.Ordinal));
        Assert.Contains(requests, r => r.Body.Length == 0);
        Assert.Contains(requests, r => r.BodyBytes.Length != r.Body.Length);
        Assert.Equal(Requests.Select(r => r.ExpectedStatus), requests.Select(r => r.ExpectedStatus));
        // T67: one example alone is of a refusal, a start where there is a live negotiation already.
        Assert.All(requests, r => Assert.True(r.ExpectedStatus is >= 200 and <= 299 || (r.Name, r.ExpectedStatus) == (StartExisting, 409), r.Name));
        // T28: both versions of the signature, and in version 2 a call with its two headers and one with neither.
        Assert.Equal(Requests.Select(r => r.SignatureVersion), requests.Select(r => r.SignatureVersion));
        Assert.Contains(requests, r => r.SignatureVersion == 1);
        Assert.Contains(requests, r => r is { SignatureVersion: 2, ContentType: not null, IfMatch: not null });
        Assert.Contains(requests, r => r is { SignatureVersion: 2, ContentType: null, IfMatch: null });
        Assert.All(requests.Where(r => r.SignatureVersion == 1), r => Assert.Equal((null, null), (r.ContentType, r.IfMatch)));
    }

    [Fact]
    public void T25_22_TheMaximum_IsAtMost16MiB()
    {
        var max = PlatformContract.MaxMessageBytes;

        Assert.InRange(max, 1, MostMessageBytes);
    }

    // ---- Signed calls (T20's signature) ----

    [Theory]
    [MemberData(nameof(RequestNames))]
    public async Task T25_22_EachRequestExample_GivesItsHeaderByteForByte_AndTheVerifierTakesIt(string name)
    {
        var keys = PlatformContract.Keys;
        var example = RequestExample.Read(name);

        Assert.Equal(keys.PlatformKeyId, example.KeyId);
        Assert.Equal(PlatformSignature.BodyHash(example.BodyBytes), example.BodySha256);
        var seconds = example.Time.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (signedText, header) = example.SignatureVersion == 1
            ? (PlatformSignature.SignedText(
                    seconds, example.Nonce, example.Method, example.Target, example.BodySha256, example.Authorization, example.IdempotencyKey),
                PlatformSignature.Header(
                    example.KeyId, keys.PlatformSecret, example.At, example.Nonce, example.Method, example.Target,
                    example.BodyBytes, example.Authorization, example.IdempotencyKey))
            : (PlatformSignature.SignedTextV2(
                    seconds, example.Nonce, example.Method, example.Target, example.BodySha256, example.Authorization, example.IdempotencyKey,
                    example.ContentType, example.IfMatch),
                PlatformSignature.HeaderV2(
                    example.KeyId, keys.PlatformSecret, example.At, example.Nonce, example.Method, example.Target,
                    example.BodyBytes, example.Authorization, example.IdempotencyKey, example.ContentType, example.IfMatch));
        Assert.Equal(example.SignedText, signedText);
        Assert.Equal(Encoding.UTF8.GetBytes(example.Header), Encoding.UTF8.GetBytes(header));

        var (call, refusal) = await VerifyAsync(example);

        Assert.Null(refusal);
        Assert.Equal(example.KeyId, call!.KeyId);
        Assert.Equal(example.Nonce, call.Nonce);
        Assert.Equal((example.Time, example.SignatureVersion), (call.Seconds, call.Version));
    }

    [Theory]
    [MemberData(nameof(RequestChanges))]
    public async Task T25_22_EachRequestExample_WithAPartChanged_IsRefused(string name, string change)
    {
        var example = RequestExample.Read(name);
        var parts = example.Header.Split(',');
        string WithPart(string part, string value) => string.Join(',', parts.Select(p => p.StartsWith(part + "=", StringComparison.Ordinal) ? $"{part}={value}" : p));

        var changed = change switch
        {
            "method" => example with { Method = example.Method == "GET" ? "POST" : "GET" },
            "target" => example with { Target = example.Target + "x" },
            "body" => example with { Body = example.Body + " " },
            "authorization" => example with { Authorization = example.Authorization is null ? Pass : example.Authorization + "x" },
            "idempotency-key" => example with { IdempotencyKey = example.IdempotencyKey is null ? "key-0001" : null },
            "time" => example with { Header = WithPart("t", (example.Time + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)) },
            "nonce" => example with { Header = WithPart("n", Nonce("another")) },
            "signature" => example with { Header = WithPart("sig", FlipFirst(example.Header.Split("sig=")[1])) },
            "key-id" => example with { Header = WithPart("kid", "contract-other") },
            "content-type" => example with { ContentType = example.ContentType is null ? "application/json" : example.ContentType + "; charset=utf-8" },
            "if-match" => example with { IfMatch = example.IfMatch is null ? "\"1\"" : "\"4\"" },
            // The same header as a call of version 1, which has no v part.
            "version" => example with { Header = string.Join(',', parts.Where(p => !p.StartsWith("v=", StringComparison.Ordinal))), IfMatch = null },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };

        var (call, refusal) = await VerifyAsync(changed);

        Assert.Null(call);
        Assert.Equal(
            change switch
            {
                "key-id" => PlatformSignature.UnknownKey,
                "if-match" when example.SignatureVersion == 1 => PlatformSignature.Form,
                _ => PlatformSignature.Signature
            },
            refusal);
    }

    /// <summary>
    /// Each signed call of <c>requests/</c>, sent through the engine's real pipeline: its method,
    /// target, body, <c>Authorization</c> and <c>Idempotency-Key</c> as the file holds them, with
    /// only the example's fixed values (subs, IDs, the Platform's references, the session, the
    /// pass) replaced by those of things made for real on the host, signed with the host's key at
    /// the host's time. The engine answers with the example's <c>expectedStatus</c> and takes
    /// what the body and the query say: each query parameter, set to a value that must change the
    /// answer, changes it. So a route, a body member or a query parameter the engine renamed fails
    /// here, in the engine's own build.
    /// </summary>
    [Theory]
    [MemberData(nameof(RequestNames))]
    public async Task T25_22_EachRequestExample_IsAnsweredByTheEngine_WithItsStatus_AndWhatItSaysIsTaken(string name)
    {
        var example = RequestExample.Read(name);
        await using var host = new PlatformTestHost(more: new Dictionary<string, string?> { [PhotoOptions.BucketSetting] = PhotoOptions.Memory });
        var world = await ContractWorld.MakeAsync(host);

        // T23: the photo the example names; its file only waits where the example says it is there.
        if (example.Path.Contains("/photos", StringComparison.Ordinal) && example.Body.Length == 0)
            world = await world.WithPhotoAsync(host, shown: !example.Path.EndsWith("/uploaded", StringComparison.Ordinal));

        // T67: the start's listing, on which the buyer has no negotiation.
        if (example.Body.Contains(PlatformContractExamples.SecondListing.ToString("D"), StringComparison.Ordinal))
            world = await world.WithSecondListingAsync();

        // T49: feedback is given after an accept, so the example's negotiation is agreed first.
        if (example.Path.EndsWith("/feedback", StringComparison.Ordinal))
            await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(world.Buyer.Client, world.Offer));

        var listing = await ListingTestHarness.ListingAsync(host, world.Listing);
        var call = world.Call(host, example, listing.Version);
        var sent = $"{call.Target}\n{Utf8(call.Body)}\n{call.Authorization}";
        Assert.All(world.Values, v => Assert.DoesNotContain(v.Example, sent, StringComparison.Ordinal));
        Assert.Equal(example.Method, call.Method.Method);
        Assert.Equal(example.IdempotencyKey, call.IdempotencyKey);
        Assert.Equal((example.SignatureVersion, example.ContentType, example.IfMatch is null), (call.Version, call.ContentType, call.IfMatch is null));

        using var response = await SendAsync(host, call);
        var text = await response.Content.ReadAsStringAsync();

        Assert.True(
            (int)response.StatusCode == example.ExpectedStatus,
            $"{name}: {call.Method} {call.Target} answered {(int)response.StatusCode}, not {example.ExpectedStatus}: {text}");
        await AssertTakenAsync(host, world, example, text);
        await AssertEachQueryParameterTakenAsync(host, world, example);
    }

    /// <summary>
    /// Every route of the engine under <c>/platform</c> (with the identity set) has an example,
    /// and every example's method and path is a route of the engine: a route added, renamed or
    /// moved without its example fails here.
    /// </summary>
    [Fact]
    public async Task T25_22_EveryPlatformRoute_HasARequestExample_AndEveryExample_IsARouteOfTheEngine()
    {
        await using var host = new PlatformTestHost();
        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Select(e => (e.RoutePattern, Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []))
            .ToList();
        var requests = PlatformContract.Names("requests").Select(RequestExample.Read).ToList();

        var platform = routes
            .Where(r => r.RoutePattern.PathSegments.FirstOrDefault()?.Parts is [RoutePatternLiteralPart { Content: "platform" }])
            .ToList();
        Assert.NotEmpty(platform);
        foreach (var route in platform)
        {
            Assert.True(
                requests.Any(r => route.Methods.Contains(r.Method) && IsRoute(route.RoutePattern, r.Path)),
                $"No example of {string.Join('|', route.Methods)} {route.RoutePattern.RawText}.");
        }

        foreach (var request in requests)
        {
            Assert.True(
                routes.Any(r => r.Methods.Contains(request.Method) && IsRoute(r.RoutePattern, request.Path)),
                $"{request.Name}: {request.Method} {request.Path} is no route of the engine.");
        }
    }

    /// <summary>
    /// T67: the answers the folder's README shows are the engine's: each JSON block marked there has
    /// the members, the field names and classes, in order, and the kinds of values of an answer the
    /// engine gives for the same thing.
    /// </summary>
    [Fact]
    public async Task T67_TheAnswersInTheReadme_HaveTheShapeOfTheEnginesOwn()
    {
        await using var host = new PlatformTestHost();
        var world = await (await ContractWorld.MakeAsync(host)).WithSecondListingAsync();
        async Task<JsonElement> AnswerAsync(string name)
        {
            var example = RequestExample.Read(name);
            using var response = await SendAsync(host, world.Call(host, example));
            return await JsonOf(response, (HttpStatusCode)example.ExpectedStatus);
        }

        AssertSameShape("start", await AnswerAsync("35-assistant-start"));
        AssertSameShape("start-existing", await AnswerAsync(StartExisting));

        // The list as shown: one negotiation, an open offer of each side, the other's refused by the owner.
        await ListingTestHarness.OkAsync(WaitingAcceptSupport.RejectAsync(world.Buyer.Client, world.WaitingAccept));
        await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(world.Buyer.Client, world.Negotiation, 424.99m));
        await host.ReadAsync(db => db.Negotiations.Where(n => n.PartyAParticipantId == world.Buyer.Sub && n.Id != world.Negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Status, Dealoware.Domain.Negotiations.NegotiationStatus.Closed)));
        AssertSameShape("list", await AnswerAsync("37-assistant-list"));

        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(world.Buyer.Client, world.Offer));
        var contact = (await AnswerAsync("38-assistant-read-contact")).GetProperty("toolResult").GetProperty("allowedFields").EnumerateArray().Last();
        AssertSameShape("contact", contact);

        static void AssertSameShape(string marker, JsonElement real)
        {
            var readme = File.ReadAllText(Path.Combine(PlatformContract.RepoRoot(), "contracts", "platform", "v1", "README.md")).ReplaceLineEndings("\n");
            var from = $"<!-- T67: {marker} -->\n```json\n";
            var start = readme.IndexOf(from, StringComparison.Ordinal);
            Assert.True(start >= 0, $"The README has no block marked {marker}.");
            start += from.Length;
            var shown = JsonDocument.Parse(readme[start..readme.IndexOf("\n```", start, StringComparison.Ordinal)]).RootElement;
            Assert.Equal(ShapeLines(shown), ShapeLines(real));
        }

        // Every member's path and kind; a field of an answer by its name and class. The fixed texts as they are.
        static List<string> ShapeLines(JsonElement element, string path = "") => element.ValueKind switch
        {
            JsonValueKind.Object when element.TryGetProperty("fieldClass", out var fieldClass)
                => [$"{path}{element.GetProperty("name").GetString()} {fieldClass.GetString()} {element.GetProperty("value").ValueKind}", .. element.EnumerateObject().Select(p => p.Name)],
            JsonValueKind.Object => element.EnumerateObject().SelectMany(p => ShapeLines(p.Value, $"{path}.{p.Name}")).ToList(),
            JsonValueKind.Array => element.EnumerateArray().SelectMany(i => ShapeLines(i, path + "[]")).ToList(),
            JsonValueKind.String when !path.EndsWith(".negotiationId", StringComparison.Ordinal) => [$"{path} {element.GetString()}"],
            _ => [$"{path} {element.ValueKind}"]
        };
    }

    // ---- Event messages (T17's writer and signature) ----

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_IsTheWritersBody_ByteForByte_WithItsHeaders(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);
        var spec = Assert.Single(Messages, m => m.Name == name);

        var body = spec.Body(example.Deal);

        Assert.Equal(Encoding.UTF8.GetBytes(body), example.BodyBytes);
        Assert.Equal(EventHeaders.Of(spec.MessageId, keys.EventKeyId, example.Headers[EventHeaders.Signature]), example.Headers);
        Assert.Equal(EventMessages.Kind, example.Json.GetProperty("kind").GetString());
        Assert.Equal(spec.MessageId, example.Json.GetProperty("id").GetGuid());
        Assert.Equal(spec.EventId, example.Json.GetProperty("eventId").GetGuid());
        Assert.Equal(EngineEvent.CurrentFormatVersion, example.Json.GetProperty("formatVersion").GetInt32());
        Assert.InRange(example.BodyBytes.Length, 1, PlatformContract.MaxMessageBytes);
    }

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_ChecksWithThePublishedKey(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);

        Assert.Equal(keys.EventKeyId, example.Headers[EventHeaders.KeyId]);
        Assert.True(EventSigner.Verify(example.BodyBytes, example.Headers[EventHeaders.Signature], keys.EventPublicKey));
        if (example.Deal is { } deal)
        {
            Assert.Equal(keys.EventKeyId, deal.KeyId);
            Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(deal.Body), deal.Signature, keys.EventPublicKey));
        }
    }

    [Theory]
    [MemberData(nameof(MessageNames))]
    public void T25_22_EachMessageExample_WithOneByteChanged_FailsItsSignature_AndTheWriter(string name)
    {
        var keys = PlatformContract.Keys;
        var example = MessageExample.Read(name);
        var spec = Assert.Single(Messages, m => m.Name == name);
        // One character of the body's recipient, which every message has.
        var recipient = example.Json.GetProperty("recipient").GetString()!;
        var changed = example.Body.Replace(recipient, recipient[..^1] + (recipient[^1] == '0' ? '1' : '0'), StringComparison.Ordinal);
        Assert.Equal(example.Body.Length, changed.Length);
        Assert.NotEqual(example.Body, changed);

        Assert.False(EventSigner.Verify(Encoding.UTF8.GetBytes(changed), example.Headers[EventHeaders.Signature], keys.EventPublicKey));
        Assert.NotEqual(spec.Body(example.Deal), changed);
        if (example.Deal is { } deal)
        {
            var changedDeal = deal.Body.Replace("\"kind\"", "\"kinD\"", StringComparison.Ordinal);
            Assert.NotEqual(deal.Body, changedDeal);
            Assert.False(EventSigner.Verify(Encoding.UTF8.GetBytes(changedDeal), deal.Signature, keys.EventPublicKey));
        }
    }

    /// <summary>
    /// Each message example is one the engine sends: for an event of its type that the engine
    /// records on real moves, the example's recipient (with its other party) is one the delivery
    /// sends that event to, and the message built for it has the example's <c>by</c>,
    /// <c>reason</c> and members. The moves: on one listing a start, an offer, a counter, its
    /// decline, an offer of terms only withdrawn, the owner's material edit with an offer open, an
    /// accept that pauses another buyer's negotiation, the owner's reopen, a second deal and the
    /// owner's complete; on a second listing the doorway's repeat stop (T22e1, by an assistant
    /// key), a negotiation warned, then expired, then the owner's removal. T63f (T63 2.10): each
    /// start is on a listing whose owner has no copy and no own default, by a buyer who names no
    /// strategy and has no own default, so it records <c>parameters-needed</c> for each side. T49:
    /// the buyer gives its feedback after the first deal, and the seller the opposite one. T61:
    /// on a third listing an edit a check is not sure about, and the operator's release. T24:
    /// last, the operator's suspension of the other buyer. T30: the seller acts with the Platform's
    /// pass, as a person on the website does, and so does the buyer when it gives its feedback; the
    /// buyer's other steps are its full bot's, the reject of the waiting accept among them. T67: the
    /// buyer's assistant starts the negotiation on the second listing at the doorway.
    /// </summary>
    [Fact]
    public async Task T25_22_EachMessageExample_IsAMessageTheEngineSends_ForAnEventItRecords()
    {
        await using var host = new PlatformTestHost();
        var seller = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var other = await PlatformPartyAsync(host);
        var third = await PlatformPartyAsync(host);
        var owner = await ByPassAsync(host, seller.Sub);

        var listing = await ListingTestHarness.CreateIdAsync(owner, ListingJson);
        var first = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var placed = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner, first, 449.99m));
        var counter = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.CounterAsync(buyer.Client, placed, 424.99m));
        await ListingTestHarness.OkAsync(ListingTestHarness.DeclineAsync(owner, counter));
        var termsOnly = await ListingTestHarness.CreatedIdAsync(owner.PostAsJsonAsync($"/negotiations/{first}/offers", new { terms = "Collected in person" }));
        await ListingTestHarness.OkAsync(owner.PostAsync($"/offers/{termsOnly}/withdraw", null));
        await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner, first, 439.99m));
        var version = (await ListingTestHarness.ListingAsync(host, listing)).Version;
        // An edit names the version it read, which the pass client's version 1 signature cannot cover; no edit's event names a bot.
        await ListingTestHarness.EditOkAsync(seller.Client, listing, ListingJson.Replace("Cafe racer", "Cafe racer, repainted", StringComparison.Ordinal), version);
        var paused = await ListingTestHarness.StartIdAsync(other.Client, listing);
        var accepted = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner, first, 434.99m));
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, accepted));
        await DealFeedbackSupport.GivenAsync(await ByPassAsync(host, buyer.Sub), first, wentThrough: true, "up");
        await DealFeedbackSupport.GivenAsync(owner, first, wentThrough: false, "down");
        await ListingTestHarness.OkAsync(NegotiationDealHelper.ReopenAsync(owner, listing));
        var last = await ListingTestHarness.StartIdAsync(third.Client, listing);
        var secondDeal = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner, last, 429.99m));
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(third.Client, secondDeal));
        await ListingTestHarness.OkAsync(NegotiationDealHelper.CompleteAsync(owner, listing));

        var removed = await ListingTestHarness.CreateIdAsync(owner, ListingJson);

        // T22e1: the doorway's repeat stop. The seller's 85 by hand, the buyer's assistant's 90
        // (an assistant key the Platform made, with a copy for the buyer's side), in turn: the
        // third 90 is refused and the engine tells both parties.
        // T67: the assistant starts that negotiation itself.
        var assistant = PlatformTestSupport.KeyClient(host, (await PlatformTestSupport.CreateBotAsync(host, buyer.Sub, "assistant")).ApiKey);
        var stopped = await DoorwayStartSupport.StartOkAsync(assistant, removed);
        var copy = await StrategyTestSupport.CreateIdAsync(buyer.Client, """{"name":"TEST neutral","strategyBody":"Talk it through."}""");
        await StrategyTestSupport.AttachOkAsync(buyer.Client, StrategyTestSupport.OnNegotiation(stopped), copy);
        var theirs = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner, stopped, 85m));
        for (var i = 0; i < 2; i++)
        {
            var ours = DoorwayMoveSupport.OfferIdOf(await DoorwayMoveSupport.MoveOkAsync(assistant, "counter_offer", DoorwayMoveSupport.Counter(theirs, 90m)));
            theirs = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.CounterAsync(owner, ours, 85m));
        }

        await DoorwayMoveSupport.AssertRefusedAsync(DoorwayTestSupport.InvokeAsync(assistant, "counter_offer", DoorwayMoveSupport.Counter(theirs, 90m)),
            Dealoware.Api.Doorway.DoorwayRefusals.RepeatStopReason, Dealoware.Api.Doorway.DoorwayRefusals.RepeatOneLeftText);

        // T22f: the assistant's final move after the stop, an accept of the seller's 85, waits
        // (approval-needed, to the buyer only); the buyer rejects it (approval-answered).
        var waiting = await DoorwayMoveSupport.WaitsOkAsync(assistant, theirs);
        await ListingTestHarness.OkAsync(buyer.Client.PostAsync($"/waiting-accepts/{waiting}/reject", null));

        var lapsing = await ListingTestHarness.StartIdAsync(other.Client, removed);
        await ListingTestHarness.SetEndsAtAsync(host, lapsing, DateTimeOffset.UtcNow.AddHours(2));
        await host.ReadAsync(db => Dealoware.Api.Negotiations.NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        await ListingTestHarness.SetEndsAtAsync(host, lapsing, DateTimeOffset.UtcNow.AddMinutes(-2));
        await host.ReadAsync(db => Dealoware.Api.Negotiations.NegotiationExpiryPass.RunAsync(db, DateTimeOffset.UtcNow));
        await ListingTestHarness.RemoveOkAsync(owner, removed);

        // T61: a listing whose edit a check is not sure about is held, then released by the operator.
        var held = await ListingTestHarness.CreateIdAsync(owner);
        await FieldCheckTestSupport.HoldByEditAsync(host, seller.Client, held);
        await FieldCheckTestSupport.ReleaseOkAsync(host, held);

        // T47: what the buyer's assistant learned waits for the buyer.
        var helper = await host.ReadAsync(db => db.Bots.AsNoTracking().SingleAsync(
            b => b.Scope == Dealoware.Domain.Participants.Bot.ScopeAssistant && db.Participants.Any(p => p.Id == b.ParticipantId && p.Sub == buyer.Sub)));
        await KnowledgeTestSupport.TellAsync(host, await KnowledgeTestSupport.StoreAsync(host, KnowledgeSuggestion.Waits(
            helper.ParticipantId, KnowledgeSubjectKind.Participant, helper.ParticipantId, KnowledgeAudience.Private, "Pays on collection.", helper.Id, first, DateTimeOffset.UtcNow)));

        // T24: last, the operator suspends the other buyer.
        await SuspensionTestSupport.SuspendAsync(host, other.Sub);

        var events = (await EventTestSupport.EventsOfListingAsync(host, listing))
            .Concat(await EventTestSupport.EventsOfListingAsync(host, removed))
            .Concat(await EventTestSupport.EventsOfListingAsync(host, held))
            .Concat(await KnowledgeTestSupport.EventsNamingOnlyAsync(host, buyer.Sub))
            .Concat(await SuspensionTestSupport.EventsAsync(host, other.Sub))
            .ToList();
        Assert.Equal(EngineEvent.Types.Order(StringComparer.Ordinal), events.Select(e => e.Type).Distinct().Order(StringComparer.Ordinal));
        Assert.Contains(events, e => e.Type == EngineEvent.NegotiationPaused && e.NegotiationId == paused);

        var subs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SellerSub] = seller.Sub,
            [BuyerSub] = buyer.Sub,
            [OtherBuyerSub] = other.Sub
        };
        foreach (var spec in Messages)
        {
            var example = MessageExample.Read(spec.Name);
            var recipient = subs[spec.Recipient];
            var otherParty = spec.OtherParty is null ? null : subs[spec.OtherParty];
            var sent = new List<string>();
            foreach (var engineEvent in events.Where(e => e.Type == spec.Type))
            {
                if (!(await PartiesOfAsync(host, engineEvent)).Contains((recipient, otherParty)))
                    continue;
                var feedback = engineEvent.Type == EngineEvent.DealFeedback
                    ? await DealFeedbackSupport.AnswersAsync(host, engineEvent.NegotiationId!.Value, engineEvent.ActorSub!)
                    : null;
                sent.Add(ShapeOf(EventMessages.Build(Guid.NewGuid(), engineEvent, recipient, otherParty, example.Deal, feedback)));
                // T49: the answers sent are the example's, the giver's own.
                if (feedback is not null)
                    Assert.Equal(spec.Feedback, feedback);
            }

            Assert.True(
                sent.Contains(ShapeOf(example.Body)),
                $"{spec.Name}: {ShapeOf(example.Body)} is not among the messages the engine sends that recipient for a {spec.Type} event: {string.Join(" / ", sent.Distinct())}.");
        }
    }

    /// <summary>T30: a client that acts as the person, with a pass of the Platform's, and through no bot.</summary>
    private static async Task<HttpClient> ByPassAsync(PlatformTestHost host, string sub)
        => host.CreateDefaultClient(new PassSigner(host, await PlatformTestSupport.IssuePassAsync(host, sub, PlatformTestSupport.NewSession())));

    /// <summary>
    /// T64-08 (E7.1, E7.3; T64 task document 2.6): the counter's example is the mover's own copy of
    /// a move its assistant made at the doorway, and its <c>botId</c> is that assistant: the
    /// buyer's, never the seller's bot of requests 03 to 05. T30: the accept that waits
    /// (19) has the member too, and T67: the start (01), and only the answer to it (20) has <c>fullBotId</c>, the buyer's full
    /// bot. No example, the deal's included, holds the ID of a bot that is not its recipient's.
    /// </summary>
    [Fact]
    public void T64_08_TheAssistantsCounter_NamesItsRecipientsOwnBot_AndNoExampleNamesAnothers()
    {
        var counter = MessageExample.Read("03-offer-countered");
        Assert.Equal(EngineEvent.OfferCountered, counter.Type);
        Assert.Equal(BuyerSub, counter.Json.GetProperty("recipient").GetString());
        Assert.Equal(
            ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "botId", "negotiationId", "offerId", "replacesOfferId", "amount", "currency"],
            counter.Json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal((EventMessages.ByYou, BuyerAssistant), (counter.Json.GetProperty("by").GetString(), counter.Json.GetProperty("botId").GetGuid()));
        Assert.NotEqual(Bot, BuyerAssistant);

        // Whose bots they are: the seller's by the call that makes it, the buyer's by its key's calls.
        Assert.Equal($"/platform/participants/{SellerSub}/bots", RequestExample.Read("03-create-bot").Target);
        Assert.Contains(Bot.ToString("D"), RequestExample.Read("04-replace-bot-key").Target, StringComparison.Ordinal);
        var waits = MessageExample.Read("19-approval-needed");
        Assert.Equal(
            ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "botId", "negotiationId", "offerId", "amount", "currency"],
            waits.Json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal((EventMessages.ByYou, BuyerAssistant), (waits.Json.GetProperty("by").GetString(), waits.Json.GetProperty("botId").GetGuid()));
        var started = MessageExample.Read("01-negotiation-started");
        Assert.Equal(
            ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "botId", "negotiationId"],
            started.Json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal((EventMessages.ByYou, BuyerAssistant), (started.Json.GetProperty("by").GetString(), started.Json.GetProperty("botId").GetGuid()));
        var answered = MessageExample.Read("20-approval-answered");
        Assert.Equal(
            ["kind", "id", "eventId", "type", "formatVersion", "time", "recipient", "by", "fullBotId", "negotiationId", "offerId", "reason"],
            answered.Json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal((EventMessages.ByYou, BuyerFullBot), (answered.Json.GetProperty("by").GetString(), answered.Json.GetProperty("fullBotId").GetGuid()));

        var ownerOf = new Dictionary<Guid, string> { [Bot] = SellerSub, [BuyerAssistant] = BuyerSub, [BuyerFullBot] = BuyerSub };
        Assert.Equal(3, ownerOf.Count);
        foreach (var example in PlatformContract.Names("messages").Select(MessageExample.Read))
        {
            Assert.Equal(new[] { started.Name, counter.Name, waits.Name }.Contains(example.Name), example.Json.TryGetProperty("botId", out _));
            Assert.Equal(example.Name == answered.Name, example.Json.TryGetProperty("fullBotId", out _));
            var recipient = example.Json.GetProperty("recipient").GetString();
            foreach (var (bot, owner) in ownerOf)
            {
                Assert.True(
                    owner == recipient || !example.Body.Contains(bot.ToString("D"), StringComparison.OrdinalIgnoreCase),
                    $"{example.Name}: the message holds another participant's bot.");
            }
        }

        // The same event, to the seller: the copy of any counter, with no sign of the assistant.
        var others = EventMessages.Build(Guid.NewGuid(), Messages.Single(m => m.Name == counter.Name).Event(), SellerSub, BuyerSub, null);
        Assert.Contains("\"by\":\"other-party\",\"negotiationId\"", others, StringComparison.Ordinal);
        Assert.DoesNotContain(BuyerAssistant.ToString("D"), others, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("botId", others, StringComparison.Ordinal);
    }

    [Fact]
    public void T25_22_ThePublishedKeySet_IsWhatTheEnginePublishesForTheTestKey()
    {
        var keys = PlatformContract.Keys;
        using var signer = keys.Signer();

        var published = JsonNode.Parse(JsonSerializer.Serialize(signer.KeySet(), new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        Assert.True(JsonNode.DeepEquals(published, JsonNode.Parse(keys.KeySet.GetRawText())), published!.ToJsonString());
        // The private key's public point is the published one.
        using var key = ECDsa.Create(keys.EventKey);
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        Assert.Equal(keys.EventKey.Q.X, point.X);
        Assert.Equal(keys.EventKey.Q.Y, point.Y);
    }

    /// <summary>
    /// The <c>deal</c> example carries the deal the engine writes: the example listing made
    /// through the real create call by a participant the Platform made, started, offered and
    /// accepted, with this run's IDs, subs and time replaced by the example's. Byte for byte, so
    /// a change to the deal's shape fails here.
    /// </summary>
    [Fact]
    public async Task T25_22_TheDealExample_IsTheDealTheEngineWrites()
    {
        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, ListingJson, SellerEmail, BuyerEmail, DealOfferBody);
        var example = MessageExample.Read(Messages.Single(m => m.Type == EngineEvent.Deal).Name).Deal!;

        Assert.Equal(example.Body, real.AsExample());
        // The real deal's own messages have the example's shape: the same members in the same order.
        var shape = MembersOf(JsonDocument.Parse(MessageExample.Read(Messages.Single(m => m.Type == EngineEvent.Deal).Name).Body).RootElement);
        Assert.All(real.Messages(), m => Assert.Equal(shape, MembersOf(JsonDocument.Parse(m).RootElement)));
    }

    // ---- The largest deal message (T25-22; the task document's 2.7) ----

    /// <summary>
    /// The largest deal message a participant can make: a listing whose create body is full
    /// (1,048,576 bytes), every text at its cap as far as it goes, of the character that escapes
    /// to the most bytes, both contact emails at their cap of 256 characters, terms at their cap
    /// of 2,000. It is at most half of <c>maxMessageBytes</c>.
    /// </summary>
    [Fact]
    public async Task T25_22_TheLargestDealMessage_AParticipantCanMake_IsAtMostHalfOfTheMaximum()
    {
        var request = LargestListing.ForParticipant();
        var requestBytes = Encoding.UTF8.GetByteCount(request);
        Assert.InRange(requestBytes, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes - 8, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, request, Email('a'), Email('b'), LargestOffer());

        var largest = real.Messages().Max(m => Encoding.UTF8.GetByteCount(m));
        _output.WriteLine($"Create body {requestBytes:N0} bytes; deal {Encoding.UTF8.GetByteCount(real.Body):N0} bytes; largest deal message {largest:N0} bytes; maxMessageBytes {PlatformContract.MaxMessageBytes:N0}.");

        // Every byte of the body's text is 7 in the message: the deal escapes '<' to 6 bytes and
        // the message escapes the deal's backslash once more.
        Assert.True(largest > 7L * (requestBytes - 64 * 1024), $"The largest message ({largest:N0} bytes) is not the full listing's.");
        Assert.True(2L * largest <= PlatformContract.MaxMessageBytes, $"Twice the largest deal message ({largest:N0} bytes) is over maxMessageBytes.");
    }

    /// <summary>
    /// The largest deal message the engine can make at all: the operator's edit (E3, E4) sets a
    /// subject entity's name and description, each up to 4,096 characters, on a listing whose
    /// create body is already full, which no create body has room for. With all 50 entities so
    /// edited the message is over half of 16 MiB, so, as the T25 task document provides, the
    /// factor drops to 1.5: the message is at most two thirds of <c>maxMessageBytes</c>.
    /// </summary>
    [Fact]
    public async Task T25_22_TheLargestDealMessage_WithTheOperatorsEdits_IsAtMostTwoThirdsOfTheMaximum()
    {
        var request = LargestListing.ForOperatorEdits();
        var requestBytes = Encoding.UTF8.GetByteCount(request);
        Assert.InRange(requestBytes, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes - 8, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, request, Email('a'), Email('b'), LargestOffer(), async listing =>
        {
            var entities = (await ListingTestHarness.ListingWithContentAsync(host, listing)).Entities.Select(e => e.Id).ToList();
            Assert.Equal(Dealoware.Application.Artifacts.Validation.ArtifactValidator.MaxEntities, entities.Count);
            var text = LargestListing.Text(Dealoware.Domain.Artifacts.SubjectEntity.MaxTextLength);

            // The first entity through the operator's edit, which takes both texts at their cap;
            // the other 49 written to the store as that edit writes them (fifty edits through
            // the console, each reading the whole listing back, take over a minute).
            var session = await ListingTestHarness.AdminSessionAsync(host);
            using (var edit = await ListingTestHarness.AdminSendAsync(
                       host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
                       LargestListing.Json(new { name = text, description = text, entityId = entities[0] }),
                       await ListingTestHarness.AdminETagAsync(host, session, listing)))
            {
                Assert.True(edit.StatusCode == HttpStatusCode.OK, $"edit: {(int)edit.StatusCode} {await edit.Content.ReadAsStringAsync()}");
            }

            var rest = entities.Skip(1).ToList();
            Assert.Equal(rest.Count, await ListingTestHarness.ReadAsync(host, db => db.SubjectEntities
                .Where(e => rest.Contains(e.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Name, text).SetProperty(e => e.Description, text))));
            var edited = await ListingTestHarness.ListingWithContentAsync(host, listing);
            Assert.All(edited.Entities, e => Assert.Equal((text, text), (e.Name, e.Description)));
        });

        var largest = real.Messages().Max(m => Encoding.UTF8.GetByteCount(m));
        _output.WriteLine($"Create body {requestBytes:N0} bytes, then 50 entities' names and descriptions at their cap; deal {Encoding.UTF8.GetByteCount(real.Body):N0} bytes; largest deal message {largest:N0} bytes; maxMessageBytes {PlatformContract.MaxMessageBytes:N0}.");

        Assert.True(3L * largest <= 2L * PlatformContract.MaxMessageBytes, $"One and a half times the largest deal message ({largest:N0} bytes) is over maxMessageBytes.");
    }

    // ---- The published test-only keys (T25-23) ----

    [Fact]
    public void T25_23_TheEnginesFingerprints_AreTheKeysOfTheFolder()
    {
        var keys = PlatformContract.Keys;

        // The key HMAC-SHA256 makes of a 32-byte secret: the secret padded with zero bytes to 64.
        byte[] hmacKey = [.. keys.PlatformSecret, .. new byte[64 - keys.PlatformSecret.Length]];
        Assert.Equal(
            new[] { Convert.ToHexString(SHA256.HashData(hmacKey)).ToLowerInvariant() },
            PublishedTestKeys.PlatformSecretFingerprints);
        Assert.Equal(
            new[] { (EventSigner.Base64Url(keys.EventKey.Q.X!), EventSigner.Base64Url(keys.EventKey.Q.Y!)) },
            PublishedTestKeys.EventKeyPoints);
        Assert.True(PublishedTestKeys.IsPlatformSecret(keys.PlatformSecret));
        Assert.True(PublishedTestKeys.IsEventKey(keys.EventKey));
        Assert.True(PublishedTestKeys.IsEventKey(keys.EventPublicKey));
        Assert.False(PublishedTestKeys.IsPlatformSecret(RandomNumberGenerator.GetBytes(32)));
        // Zero bytes added to the end sign exactly as the secret does (RFC 2104), so they are the
        // published key too; a byte less is another key.
        Assert.True(PublishedTestKeys.IsPlatformSecret([.. keys.PlatformSecret, 0]));
        Assert.True(PublishedTestKeys.IsPlatformSecret(hmacKey));
        Assert.False(PublishedTestKeys.IsPlatformSecret(keys.PlatformSecret[..^1]));
        Assert.False(PublishedTestKeys.IsPlatformSecret([.. hmacKey, 0]));
        Assert.Equal(
            PlatformSignature.Header("k", keys.PlatformSecret, At, Nonce("hmac"), "GET", "/health", [], null, null),
            PlatformSignature.Header("k", [.. keys.PlatformSecret, 0], At, Nonce("hmac"), "GET", "/health", [], null, null));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.False(PublishedTestKeys.IsEventKey(other.ExportParameters(includePrivateParameters: false)));
    }

    [Fact]
    public void T25_23_ThePublishedPlatformKey_IsRefusedOutsideDevelopment_AndTakenInIt()
    {
        var keys = PlatformContract.Keys;
        // As the only key, beside a key of the operator's own, under another key ID, and with
        // zero bytes added to its end (one, and up to the 64-byte block), which HMAC-SHA256 signs
        // with as the same key.
        var settings = new[]
        {
            keys.PlatformSetting,
            $"own-1:{Base64Url(RandomNumberGenerator.GetBytes(32))};{keys.PlatformSetting}",
            $"renamed:{keys.PlatformSecretText}",
            $"own-2:{Base64Url([.. keys.PlatformSecret, 0])}",
            $"padded:{Base64Url([.. keys.PlatformSecret, .. new byte[64 - keys.PlatformSecret.Length]])}"
        };

        foreach (var keysSetting in settings)
        {
            string? Read(string name) => name switch
            {
                PlatformSettings.KeysSetting => keysSetting,
                PlatformSettings.OpenSignUpSetting => "off",
                _ => null
            };

            var refused = Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(Read));
            Assert.Contains(PlatformSettings.KeysSetting, refused.Message);
            Assert.Contains("published test-only key", refused.Message);
            Assert.DoesNotContain(keys.PlatformSecretText, refused.Message);
            Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(Read, isDevelopment: false));

            Assert.True(PlatformSettings.Read(Read, isDevelopment: true).IdentitySet);
        }
    }

    /// <summary>
    /// The settings' other two checks of a Platform secret compare HMAC keys too: two entries
    /// whose secrets differ only by zero bytes at the end are one secret, and so is a secret that
    /// is the token signing key's bytes with zero bytes added.
    /// </summary>
    [Fact]
    public void T25_23_TwoSecrets_AreComparedAsTheHmacKeysTheyMake()
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        string? Read(string name, string keysSetting) => name switch
        {
            PlatformSettings.KeysSetting => keysSetting,
            PlatformSettings.OpenSignUpSetting => "off",
            _ => null
        };

        var twice = Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(
            name => Read(name, $"k1:{Base64Url(secret)};k2:{Base64Url([.. secret, 0, 0])}"), isDevelopment: true));
        Assert.Contains("is the secret of another key ID", twice.Message);

        var tokenKey = Base64Url(RandomNumberGenerator.GetBytes(32));
        var token = Assert.Throws<InvalidOperationException>(() => PlatformSettings.Read(
            name => Read(name, $"k1:{Base64Url([.. Encoding.UTF8.GetBytes(tokenKey), 0])}"), tokenKey, isDevelopment: true));
        Assert.Contains("is the token signing key", token.Message);

        Assert.Equal(2, PlatformSettings.Read(
            name => Read(name, $"k1:{Base64Url(secret)};k2:{Base64Url([.. secret[..^1], (byte)(secret[^1] ^ 1)])}"), tokenKey, isDevelopment: true).KeyIds.Count);
    }

    /// <summary>
    /// The published Platform secret is long enough for a token signing key, and anyone can read
    /// it, so outside Development it is refused as <c>DEALOWARE_JWT_SIGNING_KEY</c> too: as its
    /// text, padded, or in standard base64. Development takes it.
    /// </summary>
    [Fact]
    public void T25_23_ThePublishedPlatformKey_IsRefusedAsTheTokenSigningKey_OutsideDevelopment()
    {
        var keys = PlatformContract.Keys;
        var text = keys.PlatformSecretText;

        foreach (var key in new[] { text, text + "=", Convert.ToBase64String(keys.PlatformSecret), $" {text} " })
        {
            var refused = Assert.Throws<InvalidOperationException>(() => Dealoware.Infrastructure.Auth.JwtSigningKeyValidator.Validate(key, requireStrictKey: true));
            Assert.StartsWith(Dealoware.Infrastructure.Auth.JwtSigningKeyValidator.EnvironmentVariableName + " ", refused.Message);
            Assert.Contains("published test-only key", refused.Message);
            Assert.DoesNotContain(text, refused.Message);
            Assert.Equal(key, Dealoware.Infrastructure.Auth.JwtSigningKeyValidator.Validate(key, requireStrictKey: false));
        }

        var own = Base64Url(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(own, Dealoware.Infrastructure.Auth.JwtSigningKeyValidator.Validate(own, requireStrictKey: true));
    }

    [Fact]
    public void T25_23_ThePublishedEventKey_IsRefusedOutsideDevelopment_AsTheCurrentKeyOrARetiredOne_AndTakenInIt()
    {
        var keys = PlatformContract.Keys;
        var publicPem = EventSigningKeys.PublicKeyPemOf(keys.EventKeyPem);
        Func<string, string?> AsCurrent() => name => name switch
        {
            EventSigningKeys.KeySetting => keys.EventKeyPem,
            EventSigningKeys.KeyIdSetting => "2026-12",
            _ => null
        };
        var ownKey = EventSigningKeys.NewPrivateKeyPem();
        Func<string, string?> AsRetired() => name => name switch
        {
            EventSigningKeys.KeySetting => ownKey,
            EventSigningKeys.KeyIdSetting => "2027-01",
            EventSigningKeys.RetiredKeysSetting => EventSigningKeys.RetiredKeysJson(("2026-12", publicPem)),
            _ => null
        };

        var current = Assert.Throws<InvalidOperationException>(() => EventSigningKeyValidator.Load(AsCurrent(), isDevelopment: false));
        Assert.StartsWith(EventSigningKeys.KeySetting + " ", current.Message);
        Assert.Contains("published test-only key", current.Message);
        var retired = Assert.Throws<InvalidOperationException>(() => EventSigningKeyValidator.Load(AsRetired(), isDevelopment: false));
        Assert.StartsWith(EventSigningKeys.RetiredKeysSetting + " ", retired.Message);
        Assert.Contains("published test-only key", retired.Message);
        foreach (var message in new[] { current.Message, retired.Message })
        {
            Assert.DoesNotContain("PRIVATE KEY", message);
            Assert.DoesNotContain(EventSigner.Base64Url(keys.EventKey.D!), message);
        }

        Assert.Equal("2026-12", EventSigningKeyValidator.Load(AsCurrent(), isDevelopment: true).CurrentKeyId);
        Assert.Equal(2, EventSigningKeyValidator.Load(AsRetired(), isDevelopment: true).Published.Count);
    }

    // ---- CI (T25-24, the engine's side) ----

    [Fact]
    public void T25_24_CI_RunsThisClass_OnSqliteAndOnPostgreSql()
    {
        var ci = File.ReadAllText(Path.Combine(PlatformContract.RepoRoot(), ".github", "workflows", "ci.yml"));
        var filters = System.Text.RegularExpressions.Regex.Matches(ci, "--filter \"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();

        Assert.Contains(filters, f => f.Split('|').Contains($"FullyQualifiedName~{nameof(PlatformContractTests)}"));
        // The main job's only filter leaves out the PostgreSQL-only audit class, nothing of this one.
        Assert.Contains("FullyQualifiedName!~AdminAuditPostgres", filters);
        Assert.DoesNotContain(filters, f => f.Contains("!~", StringComparison.Ordinal) && f.Contains("PlatformContract", StringComparison.Ordinal));
    }

    // ---- The writer of the examples ----

    /// <summary>
    /// Writes <c>requests/</c> and <c>messages/</c> from <see cref="PlatformContractExamples"/>
    /// and the published keys (the deal from a real accept, as the check above makes it). Runs
    /// only with <c>DEALOWARE_CONTRACT_WRITE=1</c>; a new writing changes every ES256 signature,
    /// which the Platform verifies and never compares.
    /// </summary>
    [ContractWriteFact]
    public async Task WriteTheExamples()
    {
        var keys = PlatformContract.Keys;
        foreach (var spec in Requests)
        {
            var nonce = Nonce(spec.Name);
            var body = Encoding.UTF8.GetBytes(spec.Body);
            var seconds = At.ToUnixTimeSeconds();
            var bodyHash = PlatformSignature.BodyHash(body);
            PlatformContract.Write($"requests/{spec.Name}.json", json =>
            {
                json.WriteStartObject();
                json.WriteString("description", spec.Description);
                json.WriteString("keyId", keys.PlatformKeyId);
                json.WriteNumber("time", seconds);
                json.WriteString("nonce", nonce);
                json.WriteString("method", spec.Method);
                json.WriteString("target", spec.Target);
                json.WriteString("body", spec.Body);
                WriteStringOrNull(json, "authorization", spec.Authorization);
                WriteStringOrNull(json, "idempotencyKey", spec.IdempotencyKey);
                var secondsText = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (spec.SignatureVersion == 1)
                {
                    json.WriteString("bodySha256", bodyHash);
                    json.WriteString("signedText", PlatformSignature.SignedText(
                        secondsText, nonce, spec.Method, spec.Target, bodyHash, spec.Authorization, spec.IdempotencyKey));
                    json.WriteString("header", PlatformSignature.Header(
                        keys.PlatformKeyId, keys.PlatformSecret, At, nonce, spec.Method, spec.Target, body, spec.Authorization, spec.IdempotencyKey));
                }
                else
                {
                    json.WriteNumber("signatureVersion", spec.SignatureVersion);
                    WriteStringOrNull(json, "contentType", spec.ContentType);
                    WriteStringOrNull(json, "ifMatch", spec.IfMatch);
                    json.WriteString("bodySha256", bodyHash);
                    json.WriteString("signedText", PlatformSignature.SignedTextV2(
                        secondsText, nonce, spec.Method, spec.Target, bodyHash, spec.Authorization, spec.IdempotencyKey, spec.ContentType, spec.IfMatch));
                    json.WriteString("header", PlatformSignature.HeaderV2(
                        keys.PlatformKeyId, keys.PlatformSecret, At, nonce, spec.Method, spec.Target, body, spec.Authorization, spec.IdempotencyKey, spec.ContentType, spec.IfMatch));
                }

                json.WriteNumber("expectedStatus", spec.ExpectedStatus);
                json.WriteEndObject();
            });
        }

        await using var host = new PlatformTestHost();
        var real = await DealAsync(host, ListingJson, SellerEmail, BuyerEmail, DealOfferBody);
        using var signer = keys.Signer();
        var dealBody = real.AsExample();
        var deal = new EventMessages.SignedDealText(dealBody, signer.Sign(dealBody), signer.KeyId);

        foreach (var spec in Messages)
        {
            var body = spec.Body(spec.Type == EngineEvent.Deal ? deal : null);
            var headers = EventHeaders.Of(spec.MessageId, signer.KeyId, signer.Sign(body));
            PlatformContract.Write($"messages/{spec.Name}.json", json =>
            {
                json.WriteStartObject();
                json.WriteString("description", spec.Description);
                json.WriteString("type", spec.Type);
                json.WriteStartObject("headers");
                foreach (var name in new[] { EventHeaders.MessageId, EventHeaders.KeyId, EventHeaders.Signature })
                    json.WriteString(name, headers[name]);
                json.WriteEndObject();
                json.WriteString("body", body);
                json.WriteEndObject();
            });
        }
    }

    // ---- Shared steps ----

    private static TheoryData<string> Data(IEnumerable<string> names)
    {
        var data = new TheoryData<string>();
        foreach (var name in names)
            data.Add(name);
        return data;
    }

    /// <summary>The engine's verifier on the example as a request, at the example's time, with the published key (Development).</summary>
    private static async Task<(PlatformCall? Call, string? Refusal)> VerifyAsync(RequestExample example)
    {
        var keys = PlatformContract.Keys;
        var settings = PlatformSettings.Read(
            name => name switch
            {
                PlatformSettings.KeysSetting => keys.PlatformSetting,
                PlatformSettings.OpenSignUpSetting => "off",
                _ => null
            },
            isDevelopment: true);
        var context = new DefaultHttpContext();
        context.Request.Method = example.Method;
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = example.Target;
        context.Request.Headers[PlatformSignature.HeaderName] = example.Header;
        if (example.Authorization is not null)
            context.Request.Headers.Authorization = example.Authorization;
        if (example.IdempotencyKey is not null)
            context.Request.Headers[PlatformSignature.IdempotencyKeyHeader] = example.IdempotencyKey;
        if (example.ContentType is not null)
            context.Request.Headers.ContentType = example.ContentType;
        if (example.IfMatch is not null)
            context.Request.Headers.IfMatch = example.IfMatch;
        context.Request.Body = new MemoryStream(example.BodyBytes);
        return await PlatformSignature.VerifyAsync(context, settings, example.At, CancellationToken.None);
    }

    /// <summary>
    /// The engine did what the example's call says. Each member of the body is in the answer with
    /// the same value; one an answer never gives back is found where the engine keeps it (a
    /// Platform reference) or in its effect (a session: the pass issued in it, or no pass of it
    /// acting once it is ended). A call with no body: the bot it names is re-keyed or cancelled,
    /// the read lists the negotiation its query asks for, the accept makes the deal, the search
    /// finds the listing its query and filters name.
    /// </summary>
    private static async Task AssertTakenAsync(PlatformTestHost host, ContractWorld world, RequestExample example, string answerText)
    {
        var answer = answerText.Length == 0 ? default : JsonDocument.Parse(answerText).RootElement;
        var path = world.Map(example.Path);
        var body = world.Map(example.Body);

        // T22h: the doorway's calls. The tool list names the fifteen tools; a call's tool and its
        // parameters are those the answer gives back, but for T67's three, each with its own check.
        if (path == "/assistant/capabilities")
        {
            Assert.Equal(
                DoorwayTestSupport.AllTools,
                answer.GetProperty("availableTools").EnumerateArray().Select(t => t.GetString()!).Order(StringComparer.Ordinal));
            return;
        }

        if (path == "/assistant/invoke")
        {
            var sent = JsonDocument.Parse(body).RootElement;
            var tool = sent.GetProperty("toolName").GetString()!;
            var parameters = sent.GetProperty("toolParameters");
            if (example.Name == StartExisting)
            {
                Assert.Equal((false, "MOVE_REFUSED", world.Negotiation),
                    (answer.GetProperty("success").GetBoolean(), answer.GetProperty("errorCode").GetString(), answer.GetProperty("negotiationId").GetGuid()));
                return;
            }

            Assert.True(answer.GetProperty("success").GetBoolean(), $"{example.Name}: {answerText}");
            Assert.Equal(tool, answer.GetProperty("toolResult").GetProperty("toolName").GetString());
            var fields = DoorwayTestSupport.ByName(answer);
            if (tool == "start_negotiation")
            {
                Assert.Equal(parameters.GetProperty("artifactId").GetGuid(), fields["listingId"].Value.GetGuid());
                Assert.Equal(parameters.GetProperty("callerIntent").GetString(), fields["yourIntent"].Value.GetString());
                var made = fields["negotiationId"].Value.GetGuid();
                Assert.Equal(world.Buyer.Sub, await host.ReadAsync(db => db.Negotiations.Where(n => n.Id == made).Select(n => n.PartyAParticipantId).SingleAsync()));
                return;
            }

            if (tool == "list_negotiations")
            {
                Assert.Equal((world.Negotiation, parameters.GetProperty("status").GetString()),
                    (fields["items.0.negotiationId"].Value.GetGuid(), fields["items.0.status"].Value.GetString()));
                // Each member is taken: another status lists nothing, a limit out of range is refused.
                using var assistant = PlatformTestSupport.KeyClient(host, world.BuyerAssistantKey);
                Assert.Equal(["nextCursor"], DoorwayTestSupport.FieldsOf(await DoorwayTestSupport.ReadOkAsync(assistant, tool, new { status = "Closed" })).Select(f => f.Name));
                using var outOfRange = await DoorwayTestSupport.InvokeAsync(assistant, tool, new { limit = 0 });
                Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
                return;
            }

            if (parameters.TryGetProperty("includeContact", out var asked))
            {
                // No deal yet, so no contact; the same call after the deal has it, the seller's.
                Assert.True(asked.GetBoolean());
                Assert.Equal(parameters.GetProperty("negotiationId").GetGuid(), fields["negotiationId"].Value.GetGuid());
                Assert.False(fields.ContainsKey("dealContactEmail"));
                await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(world.Buyer.Client, world.Offer));
                using var again = await SendAsync(host, world.Call(host, example));
                var contact = DoorwayTestSupport.FieldsOf(await PlatformTestSupport.JsonOf(again, HttpStatusCode.OK))[^1];
                Assert.Equal(("dealContactEmail", "DealContactEmail"), (contact.Name, contact.Class));
                Assert.Equal(
                    await host.ReadAsync(db => db.Participants.Where(p => p.Sub == world.Seller.Sub).Select(p => p.ContactEmail).SingleAsync()),
                    contact.Value.GetString());
                return;
            }

            foreach (var parameter in sent.GetProperty("toolParameters").EnumerateObject())
                Assert.Equal(parameter.Value.GetGuid(), fields[parameter.Name].Value.GetGuid());
            if (tool == "accept_offer")
            {
                Assert.Equal("waits", answer.GetProperty("outcome").GetString());
                Assert.Equal(world.WaitingAccept, fields["waitingAcceptId"].Value.GetGuid());
                Assert.Equal("waiting", fields["status"].Value.GetString());
            }

            return;
        }

        // T67: the strategy of the pass's own side, the platform's default as the start copied it; the
        // edit is one version on, with every limit as sent, and leaves nothing unset.
        if (path == $"/negotiations/{world.Negotiation}/strategy")
        {
            Assert.Equal(world.Negotiation, answer.GetProperty("negotiationId").GetGuid());
            var attached = answer.GetProperty("attached");
            var limits = attached.GetProperty("guardrails");
            var notSet = limits.GetProperty("notSet").EnumerateArray().Select(n => n.GetString()).ToArray();
            if (body.Length == 0)
            {
                Assert.Equal(0u, attached.GetProperty("version").GetUInt32());
                Assert.Equal(["lowestValue", "highestValue"], notSet);
                return;
            }

            var sent = JsonDocument.Parse(body).RootElement;
            Assert.Equal(sent.GetProperty("version").GetUInt32() + 1, attached.GetProperty("version").GetUInt32());
            Assert.Empty(notSet);
            foreach (var limit in sent.GetProperty("guardrails").EnumerateObject())
            {
                if (limit.Name == "latestEndAt")
                    Assert.Equal(limit.Value.GetDateTimeOffset(), limits.GetProperty(limit.Name).GetDateTimeOffset());
                else
                    Assert.True(SameValue(limit.Value, limits.GetProperty(limit.Name)), $"{example.Name}: {limit.Name} was {limit.Value.GetRawText()}, the answer has {limits.GetProperty(limit.Name).GetRawText()}.");
            }

            return;
        }

        // T47: the file as written, one version after the one sent, in the pass's own person's profile.
        if (path == "/knowledge/participant/public")
        {
            var sent = JsonDocument.Parse(body).RootElement;
            Assert.Equal(["body", "version"], sent.EnumerateObject().Select(p => p.Name));
            Assert.Equal(sent.GetProperty("body").GetString(), answer.GetProperty("body").GetString());
            Assert.Equal(sent.GetProperty("version").GetUInt32() + 1, answer.GetProperty("version").GetUInt32());
            // The two people of this world alone: on PostgreSQL other classes write files in the same database.
            var owner = await KnowledgeTestSupport.ParticipantIdAsync(host, world.Buyer.Sub);
            var file = Assert.Single(await KnowledgeTestSupport.StoredFilesAsync(host, owner));
            Assert.Empty(await KnowledgeTestSupport.StoredFilesAsync(host, await KnowledgeTestSupport.ParticipantIdAsync(host, world.Seller.Sub)));
            Assert.Equal((owner, "participant", owner, "public"), (file.ParticipantId, file.SubjectKind, file.SubjectId, file.Audience));
            Assert.Equal((sent.GetProperty("body").GetString(), 1u), (file.Body, file.Version));
            return;
        }

        // T28: the edit: the listing one version on, with every member as sent, in its owner's answer.
        if (example.Method == "PUT" && path == $"/artifacts/{world.Listing}")
        {
            var sent = JsonDocument.Parse(body).RootElement;
            Assert.Equal(world.Listing, answer.GetProperty("id").GetGuid());
            foreach (var name in new[] { "intent", "kind", "category" })
                Assert.Equal(sent.GetProperty(name).GetString(), answer.GetProperty(name).GetString());
            Assert.Equal(sent.GetProperty("location").GetProperty("zip").GetString(), answer.GetProperty("location").GetProperty("zip").GetString());
            Assert.Equal(sent.GetProperty("locations")[0].GetString(), answer.GetProperty("locations")[0].GetString());
            var (part, given) = (sent.GetProperty("entities")[0], Assert.Single(answer.GetProperty("entities").EnumerateArray()));
            Assert.Equal(part.GetProperty("name").GetString(), given.GetProperty("name").GetString());
            Assert.Equal(part.GetProperty("description").GetString(), given.GetProperty("description").GetString());
            Assert.Equal(sent.GetProperty("values")[0].GetProperty("amount").GetDecimal(), answer.GetProperty("values")[0].GetProperty("amount").GetDecimal());
            return;
        }

        if (body.Length > 0)
        {
            foreach (var member in JsonDocument.Parse(body).RootElement.EnumerateObject())
            {
                if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty(member.Name, out var given))
                {
                    Assert.True(SameValue(member.Value, given), $"{example.Name}: {member.Name} was {member.Value.GetRawText()}, the answer has {given.GetRawText()}.");
                    continue;
                }

                switch (member.Name)
                {
                    case "platformRef":
                    {
                        var reference = member.Value.GetString();
                        Assert.True(
                            await host.ReadAsync(db => db.Participants.AnyAsync(p => p.PlatformRef == reference))
                            || await host.ReadAsync(db => db.Bots.AnyAsync(b => b.PlatformRef == reference)),
                            $"{example.Name}: no participant or bot has the platformRef sent.");
                        break;
                    }
                    case "session" when path == "/platform/passes":
                    {
                        var hash = PlatformEndpoints.SessionHash(member.Value.GetString()!);
                        Assert.Equal(2, await host.ReadAsync(db => db.PlatformPasses.CountAsync(p => p.SessionHash == hash)));
                        break;
                    }
                    case "session" when path == "/platform/sessions/end":
                    {
                        using var read = await WithPassAsync(host, world.Pass, HttpMethod.Get, "/negotiations");
                        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);
                        break;
                    }
                    // T49: the answer never gives the reasons back; the rating stored for the subject
                    // the path names holds them, with the score and the level sent.
                    case "reasons" when path.EndsWith("/rating", StringComparison.Ordinal):
                    {
                        var sent = JsonDocument.Parse(body).RootElement;
                        var (kind, subject) = path.Split('/')[2] switch
                        {
                            "participants" => (Rating.KindParticipant, await host.ReadAsync(db => db.Participants.Where(p => p.Sub == world.Seller.Sub).Select(p => p.Id).SingleAsync())),
                            "bots" => (Rating.KindBot, world.Bot),
                            _ => (Rating.KindListing, world.Listing)
                        };
                        var stored = await host.ReadAsync(db => db.Ratings.AsNoTracking().SingleAsync(r => r.Kind == kind && r.SubjectId == subject));
                        Assert.Equal(member.Value.EnumerateArray().Select(r => r.GetString()), stored.Reasons);
                        Assert.Equal((sent.GetProperty("score").GetInt32(), sent.GetProperty("level").GetString()), (stored.Score, stored.Level));
                        Assert.False(answer.GetProperty("repeat").GetBoolean());
                        break;
                    }
                    // T23: the type is a field of the upload the answer gives.
                    case "contentType" when path == $"/artifacts/{world.Listing}/photos":
                    {
                        Assert.Equal(member.Value.GetString(), answer.GetProperty("upload").GetProperty("fields").GetProperty("Content-Type").GetString());
                        var id = answer.GetProperty("photoId").GetGuid();
                        var slot = await host.ReadAsync(db => db.ListingPhotos.AsNoTracking().SingleAsync(p => p.Id == id));
                        Assert.Equal((world.Listing, world.Seller.Sub, null), (slot.ArtifactId, slot.RequestedBySub, slot.ShownAt));
                        break;
                    }
                    // T24: a report's answer repeats neither its target nor its text.
                    case "listingId" when path == "/reports":
                        Assert.Equal(member.Value.GetString(), (await ReportAsync()).SubjectId);
                        break;
                    case "reason" when path == "/reports":
                        Assert.Equal(member.Value.GetString(), (await ReportAsync()).Reason);
                        break;
                    default:
                        Assert.Fail($"{example.Name}: the answer has no {member.Name}, and this test does not know where the engine keeps it.");
                        break;
                }
            }

            // T49: the feedback given is the buyer's side's one row, and the other side has none.
            if (path.EndsWith("/feedback", StringComparison.Ordinal))
            {
                Assert.Equal(["given", "wentThrough", "thumb", "givenAt"], answer.EnumerateObject().Select(p => p.Name).ToArray());
                var row = Assert.Single(await host.ReadAsync(db => db.DealFeedbacks.AsNoTracking().Where(f => f.NegotiationId == world.Negotiation).ToListAsync()));
                Assert.Equal((DealFeedback.SideA, true, DealFeedback.ThumbUp), (row.Side, row.WentThrough, row.Thumb));
            }

            // T24: made by the pass's own person, about the listing, or against the other party.
            if (path == "/reports")
            {
                var report = await ReportAsync();
                Assert.Equal((world.Buyer.Sub, "listing", "open"), (report.ReporterSub, report.SubjectKind, report.Status));
            }
            else if (path == "/blocks")
            {
                var block = await host.ReadAsync(db => db.ParticipantBlocks.AsNoTracking().SingleAsync(b => b.OwnerSub == world.Buyer.Sub));
                Assert.Equal((world.Seller.Sub, null), (block.BlockedSub, block.RemovedAt));
            }

            return;

            Task<Dealoware.Domain.Reports.Report> ReportAsync()
                => host.ReadAsync(db =>
                {
                    var id = answer.GetProperty("id").GetGuid();
                    return db.Reports.AsNoTracking().SingleAsync(r => r.Id == id);
                });
        }

        if (path.StartsWith("/platform/bots/", StringComparison.Ordinal))
        {
            Assert.Equal(world.Bot, answer.GetProperty("botId").GetGuid());
            Assert.Equal(
                path.EndsWith("/cancel", StringComparison.Ordinal) ? "cancelledAt" : "apiKey",
                answer.EnumerateObject().Select(p => p.Name).Single(n => n is "cancelledAt" or "apiKey"));
        }
        else if (path == "/negotiations")
        {
            Assert.Contains(
                answer.GetProperty("items").EnumerateArray(),
                n => n.GetProperty("id").GetGuid() == world.Negotiation && n.GetProperty("status").GetString() == "Open");
        }
        else if (path.StartsWith("/offers/", StringComparison.Ordinal) && path.EndsWith("/accept", StringComparison.Ordinal))
        {
            Assert.True(await host.ReadAsync(db => db.DealRecords.AnyAsync(d => d.NegotiationId == world.Negotiation)), $"{example.Name}: no deal was made.");
        }
        else if (path == "/search/artifacts")
        {
            var q = example.Target.Split('?')[1].Split('&').Single(p => p.StartsWith("q=", StringComparison.Ordinal))[2..];
            Assert.Equal(Uri.UnescapeDataString(q), answer.GetProperty("query").GetString());
            Assert.True(
                answer.GetProperty("results").EnumerateArray().Any(r => r.GetProperty("id").GetGuid() == world.Listing),
                $"{example.Name}: the search does not find the listing: {answerText}");
        }
        else if (path == $"/search/artifacts/{world.Listing}")
        {
            // T28: the buyer reads the seller's listing, on which it has an open negotiation.
            Assert.Equal(
                ["id", "entities", "intent", "values", "locations", "timePeriods", "createdAt", "cover", "photoCount", "photos", "canNegotiate", "negotiationId"],
                answer.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal((world.Listing, true, world.Negotiation),
                (answer.GetProperty("id").GetGuid(), answer.GetProperty("canNegotiate").GetBoolean(), answer.GetProperty("negotiationId").GetGuid()));
        }
        else if (path == "/artifacts/summaries")
        {
            var item = Assert.Single(answer.GetProperty("items").EnumerateArray());
            Assert.Equal(
                ["id", "name", "status", "onHold", "intent", "values", "cover", "photoCount", "createdAt"],
                item.EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal((world.Listing, "Cafe racer", "Active"), (item.GetProperty("id").GetGuid(), item.GetProperty("name").GetString(), item.GetProperty("status").GetString()));
        }
        else if (path.StartsWith($"/artifacts/{world.Listing}/photos", StringComparison.Ordinal))
        {
            // T23: shown by "uploaded" and in the list; the delete answers nothing.
            var photo = await host.ReadAsync(db => db.ListingPhotos.AsNoTracking().SingleAsync(p => p.Id == world.Photo));
            Assert.NotNull(photo.ShownAt);
            Assert.Equal(example.Method == "DELETE", photo.DeletedAt is not null);
            if (example.Method != "DELETE")
            {
                var given = answer.ValueKind == JsonValueKind.Array ? Assert.Single(answer.EnumerateArray()) : answer;
                Assert.Equal((world.Photo, true), (given.GetProperty("photoId").GetGuid(), given.GetProperty("cover").GetBoolean()));
            }
        }
        else if (path == "/profile/standing")
        {
            // T49: the buyer has no rating in this world, so its standing is new with no reasons.
            Assert.Equal("""{"level":"new","reasons":[]}""", answerText);
        }
        else if (path == "/waiting-accepts")
        {
            Assert.Equal([world.WaitingAccept], answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToArray());
        }
        else if (path == $"/waiting-accepts/{world.WaitingAccept}")
        {
            Assert.Equal(world.WaitingAccept, answer.GetProperty("id").GetGuid());
            Assert.Equal(world.Offer, answer.GetProperty("offerId").GetGuid());
            Assert.Equal("waiting", answer.GetProperty("status").GetString());
        }
        else if (path.StartsWith($"/waiting-accepts/{world.WaitingAccept}/", StringComparison.Ordinal))
        {
            var approve = path.EndsWith("/approve", StringComparison.Ordinal);
            var row = await host.ReadAsync(db => db.WaitingAccepts.AsNoTracking().SingleAsync(w => w.Id == world.WaitingAccept));
            Assert.Equal(
                (approve ? Dealoware.Domain.Doorway.WaitingAccept.Approved : Dealoware.Domain.Doorway.WaitingAccept.Rejected, Dealoware.Domain.Doorway.WaitingAccept.ViaPass),
                (row.Status, row.DecidedVia));
            Assert.Equal(approve, await host.ReadAsync(db => db.DealRecords.AnyAsync(d => d.NegotiationId == world.Negotiation)));
        }
        else
        {
            Assert.Fail($"{example.Name}: this test has no check of what {example.Method} {example.Path} does.");
        }
    }

    /// <summary>
    /// Each query parameter of the example is read by the engine under its name: the same call
    /// with that one parameter set to a value that must change the answer (a limit out of range,
    /// another status, words, a category or a state the listing does not have) no longer lists
    /// what the example's call lists. A parameter the engine renamed would be ignored, the answer
    /// would be unchanged, and this fails. A parameter this test has no such value for fails too.
    /// </summary>
    private static async Task AssertEachQueryParameterTakenAsync(PlatformTestHost host, ContractWorld world, RequestExample example)
    {
        var parts = example.Target.Split('?', 2);
        if (parts.Length == 1)
            return;

        var parameters = parts[1].Split('&');
        for (var i = 0; i < parameters.Length; i++)
        {
            var name = parameters[i].Split('=', 2)[0];
            var other = name switch
            {
                "limit" => "0",
                "status" => "Closed",
                "q" => "zzzzqx",
                "category" => "electronics",
                "state" => "CA",
                _ => null
            };
            Assert.True(other is not null, $"{example.Name}: this test has no value that shows the engine takes {name}.");

            var changed = parameters.ToArray();
            changed[i] = $"{name}={other}";
            var call = world.Call(host, example with { Target = $"{parts[0]}?{string.Join('&', changed)}" });
            using var response = await SendAsync(host, call);
            var text = await response.Content.ReadAsStringAsync();

            Assert.False(
                response.StatusCode == HttpStatusCode.OK && Lists(world, example.Path, text),
                $"{example.Name}: with {name}={other} the engine still lists what the example's call lists, so it does not take {name}: {text}");
        }
    }

    /// <summary>Whether a read's answer lists the negotiation, or a search's the listing, made for the example.</summary>
    private static bool Lists(ContractWorld world, string path, string answerText)
    {
        var answer = JsonDocument.Parse(answerText).RootElement;
        return path switch
        {
            "/negotiations" => answer.GetProperty("items").EnumerateArray().Any(n => n.GetProperty("id").GetGuid() == world.Negotiation),
            "/artifacts/summaries" => answer.GetProperty("items").EnumerateArray().Any(l => l.GetProperty("id").GetGuid() == world.Listing),
            "/search/artifacts" => answer.GetProperty("results").EnumerateArray().Any(r => r.GetProperty("id").GetGuid() == world.Listing),
            _ => throw new ArgumentOutOfRangeException(nameof(path), path, "No query check for this path.")
        };
    }

    /// <summary>The recipients the delivery gives an event, each with its other party: both parties of a negotiation, a listing's owner, or the one participant it names.</summary>
    private static Task<List<(string Recipient, string? OtherParty)>> PartiesOfAsync(PlatformTestHost host, EngineEvent engineEvent)
        => host.ReadAsync(async db =>
        {
            if (engineEvent.NegotiationId is { } negotiation)
            {
                var n = await db.Negotiations.AsNoTracking().SingleAsync(x => x.Id == negotiation);
                var both = new List<(string, string?)> { (n.PartyAParticipantId, n.PartyBParticipantId), (n.PartyBParticipantId, n.PartyAParticipantId) };
                // T22f (T22 2.10): an approval event goes to its actor, the owner, only; T63f (T63
                // 2.10): so does parameters-needed; named by type and reason, not read from the
                // rule under test.
                return WaitingAcceptSupport.IsToItsOwnerAlone(engineEvent.Type, engineEvent.Reason)
                    ? both.Where(p => p.Item1 == engineEvent.ActorSub).ToList()
                    : both;
            }

            // T24 (T24 3.6): the participant it is about, alone.
            if (engineEvent.Type == EngineEvent.ParticipantSuspended)
                return new List<(string, string?)> { (engineEvent.ParticipantSub!, null) };

            // T47 (T47 2.10): the owner whose assistant suggested, alone.
            if (engineEvent.Type == EngineEvent.KnowledgeWaiting)
                return new List<(string, string?)> { (engineEvent.ActorSub!, null) };

            var listingOwner = await db.Artifacts.AsNoTracking().Where(a => a.Id == engineEvent.ArtifactId).Select(a => a.OwnerParticipantId).SingleAsync();
            return new List<(string, string?)> { (listingOwner!, null) };
        });

    /// <summary>What a message says beyond its IDs and times: its <c>by</c>, its <c>reason</c>, its members in order.</summary>
    private static string ShapeOf(string message)
    {
        using var document = JsonDocument.Parse(message);
        var root = document.RootElement;
        var reason = root.TryGetProperty("reason", out var r) ? r.GetString() : null;
        return $"by {root.GetProperty("by").GetString()}, reason {reason ?? "none"}, members {string.Join(',', root.EnumerateObject().Select(p => p.Name))}";
    }

    private static bool SameValue(JsonElement sent, JsonElement given)
        => (sent.ValueKind, given.ValueKind) switch
        {
            (JsonValueKind.String, JsonValueKind.String) => string.Equals(sent.GetString(), given.GetString(), StringComparison.Ordinal),
            (JsonValueKind.Number, JsonValueKind.Number) => sent.GetDecimal() == given.GetDecimal(),
            _ => sent.GetRawText() == given.GetRawText()
        };

    /// <summary>Whether <paramref name="path"/> matches the route's pattern: each literal segment, and any value for a parameter.</summary>
    private static bool IsRoute(RoutePattern pattern, string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != pattern.PathSegments.Count)
            return false;
        for (var i = 0; i < segments.Length; i++)
        {
            var matches = pattern.PathSegments[i].Parts switch
            {
                [RoutePatternLiteralPart literal] => string.Equals(literal.Content, segments[i], StringComparison.OrdinalIgnoreCase),
                [RoutePatternParameterPart { IsCatchAll: false }] => true,
                _ => false
            };
            if (!matches)
                return false;
        }

        return true;
    }

    private static void WriteStringOrNull(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
            json.WriteNull(name);
        else
            json.WriteString(name, value);
    }

    /// <summary>Every member's path, in document order; an array by its first item.</summary>
    private static List<string> MembersOf(JsonElement element, string path = "")
    {
        var members = new List<string>();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    members.Add($"{path}.{property.Name}:{property.Value.ValueKind}");
                    members.AddRange(MembersOf(property.Value, $"{path}.{property.Name}"));
                }

                break;
            case JsonValueKind.Array:
                if (element.GetArrayLength() > 0)
                    members.AddRange(MembersOf(element[0], path + "[0]"));
                break;
        }

        return members;
    }

    private static string FlipFirst(string text) => (text[0] == 'A' ? 'B' : 'A') + text[1..];

    private static string Base64Url(byte[] bytes) => EventSigner.Base64Url(bytes);

    /// <summary>A contact email at its cap of 256 characters, of the character that escapes most, with its one '@'.</summary>
    private static string Email(char tag)
        => LargestListing.Text(126) + tag + "@" + LargestListing.Text(Dealoware.Domain.Participants.Participant.ContactEmailMax - 128);

    /// <summary>An offer at its caps: terms of 2,000 escaping characters, a currency of three.</summary>
    private static object LargestOffer()
        => new { amount = 99_999_999.99m, currency = "<<<", terms = LargestListing.Text(Dealoware.Domain.Negotiations.OfferTerms.MaxLength) };
}

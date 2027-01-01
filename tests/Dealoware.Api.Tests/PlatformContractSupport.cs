using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dealoware.Api.Events;
using Dealoware.Api.Platform;
using Dealoware.Application.Artifacts.Validation;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T25e: the engine's contract folder with the Platform, <c>contracts/platform/v1/</c>, as the
/// engine's tests read it: <c>contract.json</c> (<c>maxMessageBytes</c>), <c>test-keys.json</c>
/// (the published test-only keys), <c>requests/</c> (signed calls) and <c>messages/</c> (event
/// messages).
/// </summary>
internal static class PlatformContract
{
    /// <summary>Set to <c>1</c>, the examples' writer runs (<see cref="ContractWriteFactAttribute"/>).</summary>
    public const string WriteSetting = "DEALOWARE_CONTRACT_WRITE";

    private static readonly Lazy<ContractKeys> TheKeys = new(ContractKeys.Read);

    public static string Folder { get; } = Path.Combine(RepoRoot(), "contracts", "platform", "v1");

    public static ContractKeys Keys => TheKeys.Value;

    /// <summary>The contract's largest message, in bytes.</summary>
    public static long MaxMessageBytes => Json("contract.json").GetProperty("maxMessageBytes").GetInt64();

    public static JsonElement Json(string relative)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, relative), Encoding.UTF8));
        return document.RootElement.Clone();
    }

    /// <summary>The example files of a subfolder, by name (no extension), in order.</summary>
    public static IReadOnlyList<string> Names(string subfolder)
        => Directory.GetFiles(Path.Combine(Folder, subfolder), "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f)!)
            .Order(StringComparer.Ordinal)
            .ToList();

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>A file as the writer leaves it: indented JSON, LF, a final line feed.</summary>
    public static void Write(string relative, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            write(json);
        }

        stream.WriteByte((byte)'\n');
        var path = Path.Combine(Folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, stream.ToArray());
    }
}

/// <summary>The published test-only keys of <c>test-keys.json</c>.</summary>
internal sealed record ContractKeys(
    string PlatformKeyId,
    string PlatformSecretText,
    byte[] PlatformSecret,
    string EventKeyId,
    ECParameters EventKey,
    JsonElement KeySet)
{
    /// <summary>The Platform key as <c>DEALOWARE_PLATFORM_KEYS</c> takes it.</summary>
    public string PlatformSetting => $"{PlatformKeyId}:{PlatformSecretText}";

    /// <summary>The event key as <c>DEALOWARE_EVENT_SIGNING_KEY</c> takes it (PKCS#8 PEM).</summary>
    public string EventKeyPem
    {
        get
        {
            using var key = ECDsa.Create(EventKey);
            return key.ExportPkcs8PrivateKeyPem();
        }
    }

    public ECParameters EventPublicKey => new() { Curve = EventKey.Curve, Q = EventKey.Q };

    /// <summary>The engine's signer with the published event key (Development takes it).</summary>
    public EventSigner Signer()
    {
        var pem = EventKeyPem;
        return new EventSigner(EventSigningKeyValidator.Load(
            name => name switch
            {
                EventSigningKeys.KeySetting => pem,
                EventSigningKeys.KeyIdSetting => EventKeyId,
                _ => null
            },
            isDevelopment: true));
    }

    public static ContractKeys Read()
    {
        var root = PlatformContract.Json("test-keys.json");
        var platform = root.GetProperty("platform");
        var events = root.GetProperty("events");
        var jwk = events.GetProperty("privateJwk");
        var secretText = platform.GetProperty("secret").GetString()!;
        return new ContractKeys(
            platform.GetProperty("keyId").GetString()!,
            secretText,
            EventSigner.FromBase64Url(secretText),
            events.GetProperty("keyId").GetString()!,
            new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = EventSigner.FromBase64Url(jwk.GetProperty("d").GetString()!),
                Q = new ECPoint
                {
                    X = EventSigner.FromBase64Url(jwk.GetProperty("x").GetString()!),
                    Y = EventSigner.FromBase64Url(jwk.GetProperty("y").GetString()!)
                }
            },
            events.GetProperty("keySet").Clone());
    }
}

/// <summary>
/// One signed call of <c>requests/</c>, as the file holds it. T28: a file of version 2 says so with
/// <c>signatureVersion</c> and has <c>contentType</c> and <c>ifMatch</c>; one without is of version 1.
/// </summary>
internal sealed record RequestExample(
    string Name,
    string KeyId,
    long Time,
    string Nonce,
    string Method,
    string Target,
    string Body,
    string? Authorization,
    string? IdempotencyKey,
    string BodySha256,
    string SignedText,
    string Header,
    int ExpectedStatus,
    int SignatureVersion,
    string? ContentType,
    string? IfMatch)
{
    public byte[] BodyBytes => Encoding.UTF8.GetBytes(Body);

    public DateTimeOffset At => DateTimeOffset.FromUnixTimeSeconds(Time);

    /// <summary>The target's path, without its query.</summary>
    public string Path => Target.Split('?')[0];

    public static RequestExample Read(string name)
    {
        var e = PlatformContract.Json($"requests/{name}.json");
        return new RequestExample(
            name,
            e.GetProperty("keyId").GetString()!,
            e.GetProperty("time").GetInt64(),
            e.GetProperty("nonce").GetString()!,
            e.GetProperty("method").GetString()!,
            e.GetProperty("target").GetString()!,
            e.GetProperty("body").GetString()!,
            e.GetProperty("authorization").GetString(),
            e.GetProperty("idempotencyKey").GetString(),
            e.GetProperty("bodySha256").GetString()!,
            e.GetProperty("signedText").GetString()!,
            e.GetProperty("header").GetString()!,
            e.GetProperty("expectedStatus").GetInt32(),
            e.TryGetProperty("signatureVersion", out var version) ? version.GetInt32() : 1,
            e.TryGetProperty("contentType", out var contentType) ? contentType.GetString() : null,
            e.TryGetProperty("ifMatch", out var ifMatch) ? ifMatch.GetString() : null);
    }
}

/// <summary>One event message of <c>messages/</c>, as the file holds it.</summary>
internal sealed record MessageExample(string Name, string Type, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public byte[] BodyBytes => Encoding.UTF8.GetBytes(Body);

    public JsonElement Json
    {
        get
        {
            using var document = JsonDocument.Parse(Body);
            return document.RootElement.Clone();
        }
    }

    /// <summary>The signed deal a <c>deal</c> message carries, as the writer takes it; null on any other.</summary>
    public EventMessages.SignedDealText? Deal
        => Json.TryGetProperty("deal", out var deal)
            ? new EventMessages.SignedDealText(deal.GetString()!, Json.GetProperty("dealSignature").GetString()!, Json.GetProperty("dealKeyId").GetString()!)
            : null;

    public static MessageExample Read(string name)
    {
        var e = PlatformContract.Json($"messages/{name}.json");
        var headers = e.GetProperty("headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
        return new MessageExample(name, e.GetProperty("type").GetString()!, headers, e.GetProperty("body").GetString()!);
    }
}

/// <summary>
/// The contract's examples as the engine's tests make them: the signed calls, and the events of
/// the messages, with fixed IDs and times. The writer (<see cref="PlatformContractTests"/>) writes
/// the files from these; the checks build each message again from the same event.
/// </summary>
internal static class PlatformContractExamples
{
    /// <summary>The examples' time: 23 December 2026, 15:00 UTC.</summary>
    public static readonly DateTimeOffset At = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    public static readonly string SellerSub = "participant:" + Id("participant:seller");
    public static readonly string BuyerSub = "participant:" + Id("participant:buyer");
    public static readonly string OtherBuyerSub = "participant:" + Id("participant:other-buyer");

    public static readonly Guid Listing = Id("listing");
    public static readonly Guid Negotiation = Id("negotiation");
    public static readonly Guid OtherNegotiation = Id("negotiation:other");

    /// <summary>T67: a second listing of the seller's, on which the buyer has no negotiation: the one its assistant starts on.</summary>
    public static readonly Guid SecondListing = Id("listing:second");
    /// <summary>The seller's assistant bot, which requests 03 to 05 make, re-key and cancel.</summary>
    public static readonly Guid Bot = Id("bot");

    /// <summary>
    /// T64: the buyer's assistant bot, whose key is <see cref="AssistantKey"/> (requests 12 to
    /// 14): the one the buyer's own copy of its move names as <c>botId</c>. Never <see cref="Bot"/>
    /// there, which is the other party's.
    /// </summary>
    public static readonly Guid BuyerAssistant = Id("bot:buyer-assistant");

    /// <summary>T30: the buyer's full bot, which the buyer's own copy of what it did names as <c>fullBotId</c>.</summary>
    public static readonly Guid BuyerFullBot = Id("bot:buyer-full");
    public static readonly Guid FirstOffer = Id("offer:first");
    public static readonly Guid Counter = Id("offer:counter");
    public static readonly Guid WithdrawnOffer = Id("offer:withdrawn");
    public static readonly Guid CancelledOffer = Id("offer:cancelled");
    public static readonly Guid DealOffer = Id("offer:deal");
    public static readonly Guid WaitingOffer = Id("offer:waiting");

    /// <summary>T22h: the buyer's waiting accept, made by its assistant's accept of the seller's offer.</summary>
    public static readonly Guid WaitingAccept = Id("waiting-accept");

    /// <summary>When the example deal was agreed: the time of its accept.</summary>
    public static readonly DateTimeOffset AgreedAt = At.AddMinutes(6);

    public const string SellerEmail = "seller@example.com";
    public const string BuyerEmail = "buyer@example.com";

    /// <summary>A placeholder pass: the signature covers the <c>Authorization</c> value, whatever it holds.</summary>
    public const string Pass = "Bearer example-pass-not-a-real-token";

    /// <summary>T23: a placeholder pass of the seller, whose listing the photos are; <see cref="Pass"/> is the buyer's.</summary>
    public const string SellerPass = "Bearer example-seller-pass-not-a-real-token";

    /// <summary>T23: a photo of the seller's listing.</summary>
    public static readonly Guid Photo = Id("photo");

    /// <summary>
    /// T22h: a placeholder assistant key, as the doorway's caller sends it. An assistant bot's key
    /// works unsigned too; when the Platform signs the call, the signature covers this value.
    /// </summary>
    public const string AssistantKey = "ApiKey example-assistant-key-not-a-real-key";

    /// <summary>The Platform's own reference of the example participant it makes.</summary>
    public const string ParticipantRef = "acct-1001";

    /// <summary>The Platform's own reference of the example bot it makes.</summary>
    public const string BotRef = "bot-2001";

    /// <summary>The Platform's reference of a signed-in user's session (the engine keeps only its hash).</summary>
    public const string Session = "session-4f1c9a7e2b6d8e03";

    /// <summary>
    /// The example listing, made through the real create call for the deal example. Its name is
    /// plain ASCII, so the search example's <c>café</c> finds it on both databases (the engine's
    /// cut folds the accent away; SQLite compares the stored text as it is); its description keeps
    /// a character outside ASCII, which the signed deal escapes.
    /// </summary>
    public const string ListingJson = """
        {
          "entities": [
            {
              "name": "Cafe racer",
              "description": "A 1972 frame, rebuilt in 2025 in café style",
              "properties": [ { "name": "colour", "type": "text", "value": "British racing green" } ],
              "facts": [ "Serviced in May", "New tyres" ]
            }
          ],
          "intent": "sell",
          "kind": "single",
          "category": "vehicles",
          "location": { "state": "TX", "city": "Austin", "zip": "78701" },
          "values": [ { "amount": 4499.9999, "currency": "USD" } ],
          "locations": [ "Austin, Texas" ]
        }
        """;

    /// <summary>
    /// The example deal's offer. Its amount, and the listing value's, use every decimal place
    /// their columns keep (2 and 4), so both databases give them back as written.
    /// </summary>
    public static readonly object DealOfferBody = new { amount = 434.99m, currency = "USD", terms = "Collected in person; cash or bank transfer" };

    /// <summary>A GUID made from a name, the same on every run (version 4 form).</summary>
    public static Guid Id(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("dealoware-contract-v1:" + name));
        hash[7] = (byte)((hash[7] & 0x0F) | 0x40);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>A nonce made from a name: 32 base64url characters (192 bits), as the Platform sends.</summary>
    public static string Nonce(string name)
        => EventSigner.Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes("dealoware-contract-v1:nonce:" + name)))[..32];

    /// <summary>A signed call to write as an example, and the engine's answer to it; T28: with the version it is signed with.</summary>
    public sealed record RequestSpec(
        string Name, string Description, string Method, string Target, string Body, string? Authorization, string? IdempotencyKey, int ExpectedStatus,
        int SignatureVersion = 1, string? ContentType = null, string? IfMatch = null);

    /// <summary>T28: the version of the listing the edit example read; a test's own takes its place.</summary>
    public const string ListingETag = "\"3\"";

    /// <summary>T28: the example listing as its owner sends it changed: another description and another price.</summary>
    public const string ListingEditJson =
        """{"entities":[{"name":"Cafe racer","description":"A 1972 frame, rebuilt in 2025 in café style, new chain","properties":[{"name":"colour","type":"text","value":"British racing green"}],"facts":["Serviced in May","New tyres"]}],"intent":"sell","kind":"single","category":"vehicles","location":{"state":"TX","city":"Austin","zip":"78701"},"values":[{"amount":4350,"currency":"USD"}],"locations":["Austin, Texas"]}""";

    public static IReadOnlyList<RequestSpec> Requests { get; } =
    [
        new("01-create-participant",
            "Power 1: make a participant, its contact email verified. The body holds a character outside ASCII: the hash is over the body's exact UTF-8 bytes.",
            "POST", "/platform/participants",
            $$"""{"platformRef":"{{ParticipantRef}}","contactEmail":"{{SellerEmail}}","displayName":"Zoë's bikes"}""", null, null, 201),
        new("02-set-contact",
            "Power 1: set a participant's contact email. The sub's colon is sent as it is, and signed as sent.",
            "PUT", $"/platform/participants/{SellerSub}/contact",
            """{"contactEmail":"sales@example.com"}""", null, null, 200),
        new("03-create-bot",
            "Power 1: give a participant an assistant bot.",
            "POST", $"/platform/participants/{SellerSub}/bots",
            $$"""{"platformRef":"{{BotRef}}","name":"Price watcher","scope":"assistant"}""", null, null, 201),
        new("04-replace-bot-key",
            "Power 1: replace a bot's key. No body: the hash is the hash of no bytes.",
            "POST", $"/platform/bots/{Bot}/key", "", null, null, 200),
        new("05-cancel-bot",
            "Power 1: cancel a bot.",
            "POST", $"/platform/bots/{Bot}/cancel", "", null, null, 200),
        new("06-issue-pass",
            "Power 2: a pass for a signed-in user's session.",
            "POST", "/platform/passes",
            $$"""{"participant":"{{BuyerSub}}","session":"{{Session}}"}""", null, null, 201),
        new("07-end-session",
            "Power 2: end a session, and every pass of it.",
            "POST", "/platform/sessions/end",
            $$"""{"session":"{{Session}}"}""", null, null, 204),
        new("08-pass-read",
            "A user's read with a pass: the Authorization value is in the signed text.",
            "GET", "/negotiations?limit=20&status=Open", "", Pass, null, 200),
        new("09-pass-place-offer",
            "A user's deal action with a pass and T16's request key: both header values are in the signed text.",
            "POST", $"/negotiations/{Negotiation}/offers",
            """{"amount":449.99,"currency":"USD","terms":"Collected in person"}""", Pass, "offer-7c2e-0001", 201),
        new("10-pass-accept",
            "A deal action with no body, a pass and a request key.",
            "POST", $"/offers/{DealOffer}/accept", "", Pass, "accept-7c2e-0002", 200),
        new("11-search-encoded-target",
            "A user's search with a pass, on a route with a query. The target is signed exactly as sent: path and query, percent-encoding and all, never decoded.",
            "GET", "/search/artifacts?q=caf%C3%A9%20racer&category=vehicles&state=TX", "", Pass, null, 200),
        new("12-assistant-capabilities",
            "T22: the assistant doorway's tool list, with the buyer's assistant bot's key. Only an assistant key works at the doorway (a participant key, a full bot's key or a pass is 403); the call may be sent unsigned, and signed it is verified like any other.",
            "GET", "/assistant/capabilities", "", AssistantKey, null, 200),
        new("13-assistant-read",
            "T22: a read through the doorway: the tool's name and its parameters. The answer is the doorway's (success, toolResult with its allowed fields, strategyUsed null), never a name, contact or sub.",
            "POST", "/assistant/invoke",
            $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{Negotiation}}}"}}""", AssistantKey, null, 200),
        new("14-assistant-accept-waits",
            "T22: the buyer's assistant accepts the seller's offer with T16's request key; the accept waits for the buyer (outcome waits, the waiting accept's ID, the offer's ID and status waiting). An accept of an offer already waiting answers the same waiting accept.",
            "POST", "/assistant/invoke",
            $$$"""{"toolName":"accept_offer","toolParameters":{"offerId":"{{{DealOffer}}}"}}""", AssistantKey, "assistant-accept-7c2e-0003", 200),
        new("15-pass-waiting-accepts",
            "T22: the website's approvals page: the user's waiting accepts still waiting, newest first, with a pass.",
            "GET", "/waiting-accepts", "", Pass, null, 200),
        new("16-pass-waiting-accept",
            "T22: one of the user's waiting accepts, in any status (waiting, approved, rejected or ended), with a pass; another participant's is 404.",
            "GET", $"/waiting-accepts/{WaitingAccept}", "", Pass, null, 200),
        new("17-pass-approve",
            "T22: the user approves the waiting accept with a pass and T16's request key; the accept is made as by hand, the deal with it, and the answer is the accept's.",
            "POST", $"/waiting-accepts/{WaitingAccept}/approve", "", Pass, "approve-7c2e-0004", 200),
        new("18-pass-reject",
            "T22: the user rejects the waiting accept with a pass; the offer stays open and the assistant is told ownerRejected on its next accept of it.",
            "POST", $"/waiting-accepts/{WaitingAccept}/reject", "", Pass, null, 200),
        new("19-set-participant-rating",
            "T49, power 4: set a participant's rating: the score (a whole number from 0 to 1000, never shown to anyone), the level (low, new, known or trusted) and 1 to 5 reasons, which the participant reads. "
            + "The answer gives back the score and the level, with repeat true when the stored rating already was this one. A participant's lower level lowers its bots that stand above it.",
            "PUT", $"/platform/participants/{SellerSub}/rating",
            """{"score":720,"level":"known","reasons":["Most of your deals went through.","A second reason, as an example."]}""", null, null, 200),
        new("20-set-bot-rating",
            "T49, power 4: set a bot's rating. Its level is never above its participant's (409); a participant with no rating stands at new.",
            "PUT", $"/platform/bots/{Bot}/rating",
            """{"score":410,"level":"new","reasons":["An example reason for this bot."]}""", null, null, 200),
        new("21-set-listing-rating",
            "T49, power 4: set a listing's rating, in any status of the listing but removed.",
            "PUT", $"/platform/listings/{Listing}/rating",
            """{"score":655,"level":"known","reasons":["An example reason for this listing."]}""", null, null, 200),
        new("22-pass-standing",
            "T49: the user's own standing, with a pass: the level and the reasons of the user's own rating, or new with no reasons when it has none. Never the score.",
            "GET", "/profile/standing", "", Pass, null, 200),
        new("23-pass-feedback",
            "T49: the user's feedback after a deal, with a pass: did the deal go through (true or false), and a thumb about the other party (up or down). Once for each side of an agreed negotiation: "
            + "the same again answers 200 with the stored one, so the call is safe to repeat and takes no request key; a different one is 409. The other party is never told.",
            "POST", $"/negotiations/{Negotiation}/feedback",
            """{"wentThrough":true,"thumb":"up"}""", Pass, null, 201),
        new("24-pass-report",
            "T24: the user reports a listing (or, with participantId in place of listingId, a person) with a pass. The report waits for the operator; nobody else is told of it, and no answer repeats its text. The same report again while the first is open is 200 with the same answer.",
            "POST", "/reports",
            $$"""{"listingId":"{{Listing}}","reason":"The pictures are of another bicycle."}""", Pass, null, 201),
        new("25-pass-block",
            "T24: the user blocks a person with a pass: that person can start no negotiation about the user's listings. Nobody is told; GET /blocks lists the user's own, and DELETE /blocks/{participantId} lifts one.",
            "POST", "/blocks",
            $$"""{"participantId":"{{SellerSub}}"}""", Pass, null, 201),
        new("26-pass-knowledge-rewrite",
            "T47: the user rewrites one of their own knowledge files with a pass: here the public file of their profile (participant, bots/{botId} or artifacts/{artifactId}, then public or private). version is the version the user read, 0 for a file never written; the answer is the file with its new version, and 409 with the stored version when it changed in the meantime. The answer never says who wrote a line.",
            "PUT", "/knowledge/participant/public",
            """{"body":"Collection from the workshop, weekdays after five.","version":0}""", Pass, null, 200),
        new("27-pass-photo-slot",
            "T23: the listing's owner asks for a place for one photo with a pass: image/jpeg, image/png or image/webp. The answer is the photo's ID and upload: the file goes straight to the photo store, as a multipart/form-data POST to its url with every one of its fields and then the file, last, as file, at most 10 MB and before expiresAt. 409 at 10 photos.",
            "POST", $"/artifacts/{Listing}/photos",
            """{"contentType":"image/jpeg"}""", SellerPass, null, 201),
        new("28-pass-photo-uploaded",
            "T23: the file is in the store: the engine writes it again as two pictures and answers with the shown photo. It takes a few seconds, at most 45. A shown photo answers the same again, so ask again after a 429, a 503 or no answer; a refused or deleted one is 404; 409 when no file arrived or the slot is older than 20 minutes; 400 with error and reason (not-an-image, too-large or took-too-long) when the file is refused.",
            "POST", $"/artifacts/{Listing}/photos/{Photo}/uploaded", "", SellerPass, null, 200),
        new("29-pass-photos",
            "T23: a listing's photos in order, the cover first, each with the addresses of its large and its small picture until expiresAt. With the pass of anyone else it answers while a search would show the listing, and 404 otherwise.",
            "GET", $"/artifacts/{Listing}/photos", "", SellerPass, null, 200),
        new("30-pass-photo-delete",
            "T23: the listing's owner deletes a photo with a pass; again is 204 too.",
            "DELETE", $"/artifacts/{Listing}/photos/{Photo}", "", SellerPass, null, 204),
        new("31-pass-listing",
            "T28: one listing of somebody else with a pass, while a search would show it or the pass's person has a negotiation on it and it is neither removed nor on hold; anything else is 404, their own listing too. "
            + "The answer is a search result's, with the photos in order, canNegotiate (whether a search would show it) and negotiationId (the person's own open or paused negotiation on it, or null). Signed with version 2: no Content-Type and no If-Match are empty values.",
            "GET", $"/search/artifacts/{Listing}", "", Pass, null, 200, SignatureVersion: 2),
        new("32-pass-listing-summaries",
            "T28: the person's own listings in short with a pass, newest first, in pages: the first part's name, the status, whether it is on hold, the price, the cover's small picture and how many photos. Removed listings are left out. Signed with version 2.",
            "GET", "/artifacts/summaries?limit=20", "", SellerPass, null, 200, SignatureVersion: 2),
        new("33-pass-listing-edit",
            "T28: the owner's edit of a listing with a pass. ifMatch is the version the person read, and version 2 signs it and the Content-Type exactly as sent; a call of version 1 with an If-Match is 401. 409 when the listing changed since.",
            "PUT", $"/artifacts/{Listing}", ListingEditJson, SellerPass, null, 200, SignatureVersion: 2, ContentType: "application/json", IfMatch: ListingETag),
        new("34-set-negotiation-contact",
            "T28, power 1: set the contact email a participant gives after a deal in one of its negotiations, while that is open or paused. It is also the address its next negotiations start with. The same address again is a repeat, in any status; signed with version 1, as every power's example.",
            "PUT", $"/platform/participants/{SellerSub}/negotiations/{Negotiation}/contact",
            """{"contactEmail":"bikes@example.com"}""", null, null, 200),
        new("35-assistant-start",
            "T67: the buyer's assistant starts a negotiation at the doorway, with T16's request key: the listing and the buyer's own intent, and nothing else. The answer is what get_negotiation answers, and guardrails.notSet.N, the limits the buyer must give. "
            + "The same key again answers the same, and starts nothing.",
            "POST", "/assistant/invoke",
            $$$"""{"toolName":"start_negotiation","toolParameters":{"artifactId":"{{{SecondListing}}}","callerIntent":"buy"}}""", AssistantKey, "assistant-start-7c2e-0005", 200),
        new("36-assistant-start-existing",
            "T67: the same on a listing where the buyer has an open or paused negotiation already: 409, errorCode MOVE_REFUSED, with that negotiation's negotiationId beside the text.",
            "POST", "/assistant/invoke",
            $$$"""{"toolName":"start_negotiation","toolParameters":{"artifactId":"{{{Listing}}}","callerIntent":"buy"}}""", AssistantKey, "assistant-start-7c2e-0006", 409),
        new("37-assistant-list",
            "T67: the buyer's negotiations through the doorway, the newest start first, in pages: status, limit (1 to 50, 50 when left out) and cursor, each optional.",
            "POST", "/assistant/invoke",
            """{"toolName":"list_negotiations","toolParameters":{"status":"Open","limit":20}}""", AssistantKey, null, 200),
        new("38-assistant-read-contact",
            "T67: a read that also asks for the contact email of the deal. The answer has dealContactEmail only after a deal in which this assistant made a move or asked to accept, and only on a call the Platform signed; otherwise the answer is that of 13.",
            "POST", "/assistant/invoke",
            $$$"""{"toolName":"get_negotiation","toolParameters":{"negotiationId":"{{{Negotiation}}}","includeContact":true}}""", AssistantKey, null, 200),
        new("39-pass-strategy",
            "T67: the strategy of the user's own side in a negotiation, with a pass: the copy (attached), what is not set on it (guardrails.notSet) and its version. Never the other side's.",
            "GET", $"/negotiations/{Negotiation}/strategy", "", Pass, null, 200),
        new("40-pass-strategy-edit",
            "T67: the user sets the limits of that copy, with a pass: guardrails is the whole set (a member left out takes its default), sent back as read with the prices added and without notSet; version is the version read. 409 with version when the copy changed since.",
            "PATCH", $"/negotiations/{Negotiation}/strategy",
            """{"guardrails":{"lowestValue":300,"highestValue":440,"currency":"USD","maxRounds":8,"latestEndAt":"2036-12-31T00:00:00Z","acceptNeedsOwner":true,"acceptedTerms":[],"stricterAfterDeal":false},"version":0}""", Pass, null, 200),
    ];

    /// <summary>
    /// An event message to write as an example: its event, recipient and other party; T64: and, for
    /// a move made at the assistant doorway, the mover's assistant bot; T30: and, for what a person
    /// did through a full bot, that bot; T49: and, for feedback, the giver's own answers.
    /// </summary>
    public sealed record MessageSpec(
        string Name,
        string Description,
        string Type,
        DateTimeOffset Time,
        string Recipient,
        string? OtherParty,
        string Actor,
        Guid? Negotiation = null,
        Guid? Offer = null,
        Guid? Listing = null,
        string? Reason = null,
        Guid? Replaces = null,
        decimal? Amount = null,
        string? Currency = null,
        DateTimeOffset? EndsAt = null,
        Guid? ParticipantId = null,
        Guid? DoorwayBot = null,
        EventMessages.FeedbackAnswers? Feedback = null,
        Guid? FullBot = null)
    {
        public Guid MessageId => Id("message:" + Name);

        public Guid EventId => Id("event:" + Name);

        /// <summary>The event as the engine records it, with the example's ID.</summary>
        public EngineEvent Event()
        {
            var engineEvent = EngineEvent.Record(
                Type, Time, Actor, negotiationId: Negotiation, offerId: Offer, artifactId: Listing, reason: Reason,
                replacesOfferId: Replaces, amount: Amount, currency: Currency, endsAt: EndsAt,
                participantId: ParticipantId, participantSub: Type == EngineEvent.ParticipantSuspended ? Recipient : null, doorwayBotId: DoorwayBot);
            typeof(EngineEvent).GetProperty(nameof(EngineEvent.Id))!.SetValue(engineEvent, EventId);
            if (FullBot is { } fullBot)
                engineEvent.NoteFullBot(new AskingFullBot(Actor, fullBot));
            return engineEvent;
        }

        /// <summary>The body, as the engine writes it for the recipient.</summary>
        public string Body(EventMessages.SignedDealText? deal) => EventMessages.Build(MessageId, Event(), Recipient, OtherParty, deal, Feedback);
    }

    public static IReadOnlyList<MessageSpec> Messages { get; } =
    [
        new("01-negotiation-started",
            "The buyer's assistant started a negotiation on the seller's listing at the doorway; to the buyer. "
            + "T67: botId is the buyer's own assistant bot that started it, on the buyer's copy alone; the seller's copy has by other-party and no botId, as of any start.",
            EngineEvent.NegotiationStarted, At, BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, DoorwayBot: BuyerAssistant),
        new("02-offer-placed", "The seller placed an offer; to the buyer.",
            EngineEvent.OfferPlaced, At.AddMinutes(1), BuyerSub, SellerSub, SellerSub, Negotiation: Negotiation, Offer: FirstOffer, Amount: 449.99m, Currency: "USD"),
        new("03-offer-countered",
            "The buyer's assistant countered it at the doorway; to the buyer. replacesOfferId names the offer the counter replaces. "
            + "T64: botId is the buyer's own assistant bot that made the move, on the mover's copy alone; the seller's copy has by other-party and no botId, as of any counter.",
            EngineEvent.OfferCountered, At.AddMinutes(2), BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, Offer: Counter, Replaces: FirstOffer, Amount: 424.99m, Currency: "USD", DoorwayBot: BuyerAssistant),
        new("04-offer-declined", "The seller declined the counter; to the buyer.",
            EngineEvent.OfferDeclined, At.AddMinutes(3), BuyerSub, SellerSub, SellerSub, Negotiation: Negotiation, Offer: Counter, Amount: 424.99m, Currency: "USD"),
        new("05-offer-withdrawn", "The seller withdrew an offer of terms only; to the buyer. An offer with no amount sends neither amount nor currency.",
            EngineEvent.OfferWithdrawn, At.AddMinutes(4), BuyerSub, SellerSub, SellerSub, Negotiation: Negotiation, Offer: WithdrawnOffer),
        new("06-offer-cancelled", "The owner's material edit of the listing cancelled an open offer; to the buyer. The edit is the owner's move.",
            EngineEvent.OfferCancelled, At.AddMinutes(5), BuyerSub, SellerSub, SellerSub, Negotiation: Negotiation, Offer: CancelledOffer, Reason: EngineEvent.ReasonListingChanged, Amount: 439.99m, Currency: "USD"),
        new("07-offer-accepted", "The buyer accepted the seller's offer; to the seller.",
            EngineEvent.OfferAccepted, AgreedAt, SellerSub, BuyerSub, BuyerSub, Negotiation: Negotiation, Offer: DealOffer, Amount: 434.99m, Currency: "USD"),
        new("08-deal", "The deal of that accept; to the seller. deal is the signed deal's exact text, checked with dealSignature and the key dealKeyId names.",
            EngineEvent.Deal, AgreedAt, SellerSub, BuyerSub, BuyerSub, Negotiation: Negotiation, Offer: DealOffer),
        new("09-listing-reserved", "The accept reserved the listing; to its owner. Another participant's move on a listing is the engine's.",
            EngineEvent.ListingReserved, AgreedAt, SellerSub, null, BuyerSub, Listing: Listing),
        new("10-negotiation-paused", "The item was agreed in another negotiation; to that negotiation's buyer.",
            EngineEvent.NegotiationPaused, AgreedAt, OtherBuyerSub, SellerSub, BuyerSub, Negotiation: OtherNegotiation),
        new("11-listing-completed", "The owner completed the listing; to the owner.",
            EngineEvent.ListingCompleted, At.AddMinutes(30), SellerSub, null, SellerSub, Listing: Listing),
        new("12-negotiation-closed", "The complete closed the paused negotiation; to its buyer.",
            EngineEvent.NegotiationClosed, At.AddMinutes(30), OtherBuyerSub, SellerSub, SellerSub, Negotiation: OtherNegotiation, Reason: EngineEvent.ReasonListingCompleted),
        new("13-listing-reopened", "The owner reopened the listing; to the owner.",
            EngineEvent.ListingReopened, At.AddMinutes(60), SellerSub, null, SellerSub, Listing: Listing),
        new("14-negotiation-resumed", "The reopen resumed a paused negotiation; to its buyer.",
            EngineEvent.NegotiationResumed, At.AddMinutes(60), OtherBuyerSub, SellerSub, SellerSub, Negotiation: OtherNegotiation),
        new("15-negotiation-expiring", "The 24-hour warning before a negotiation's end time; to the buyer.",
            EngineEvent.NegotiationExpiring, At.AddMinutes(61), OtherBuyerSub, SellerSub, EngineEvent.ActorEngine, Negotiation: OtherNegotiation, EndsAt: At.AddMinutes(61).AddHours(24)),
        new("16-negotiation-expired", "The negotiation reached its end time; to the buyer.",
            EngineEvent.NegotiationExpired, At.AddMinutes(61).AddHours(24), OtherBuyerSub, SellerSub, EngineEvent.ActorEngine, Negotiation: OtherNegotiation),
        new("17-listing-removed", "The owner removed the listing; to the owner.",
            EngineEvent.ListingRemoved, At.AddHours(26), SellerSub, null, SellerSub, Listing: Listing),
        new("18-doorway-stopped",
            "The same two amounts kept repeating, so the engine stopped both sides' assistants in the negotiation; to the seller. "
            + "A stop by the platform's limit on a side's assistant rounds has reason round-limit, and is that side's move (by you or other-party).",
            EngineEvent.DoorwayStopped, At.AddMinutes(5).AddSeconds(30), SellerSub, BuyerSub, EngineEvent.ActorEngine, Negotiation: Negotiation, Reason: EngineEvent.ReasonRepeat),
        new("19-approval-needed",
            "The buyer's assistant asked to accept the seller's offer, and the accept waits for the buyer's approval; to the buyer only, never to the other party. "
            + "T30: botId is the buyer's own assistant bot that asked.",
            EngineEvent.ApprovalNeeded, At.AddMinutes(5).AddSeconds(40), BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, Offer: WaitingOffer, Amount: 85m, Currency: "USD", DoorwayBot: BuyerAssistant),
        new("20-approval-answered",
            "The buyer's full bot rejected the waiting accept; to the buyer only. An approval has reason approved, and its accept also sends offer-accepted and the rest to both parties, as any accept. "
            + "T30: fullBotId is the buyer's own full bot that did it, on the buyer's copy alone; without it the buyer did it by hand, or it is not known.",
            EngineEvent.ApprovalAnswered, At.AddMinutes(5).AddSeconds(50), BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, Offer: WaitingOffer, Reason: EngineEvent.ReasonRejected, FullBot: BuyerFullBot),
        new("21-parameters-needed",
            "The start gave the buyer's side the platform's default strategy, whose prices are never set for the person, so the buyer is asked for them; to the buyer only, never to the other party. "
            + "A copy of the side's own default with a parameter not set has reason own-default. The message names no value and no parameter: what is missing is read from GET /negotiations/{id}/strategy (guardrails.notSet).",
            EngineEvent.ParametersNeeded, At, BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, Reason: EngineEvent.ReasonPlatformDefault),
        new("22-deal-feedback",
            "The buyer gave its feedback on the deal: it went through, and a thumb up about the seller; to the buyer only, never to the other party. "
            + "Each side gives it once, so each side's message holds that side's own answers. The deal message of the same negotiationId names both parties.",
            EngineEvent.DealFeedback, At.AddHours(48), BuyerSub, SellerSub, BuyerSub, Negotiation: Negotiation, Listing: Listing,
            Feedback: new EventMessages.FeedbackAnswers(WentThrough: true, Thumb: "up")),
        new("23-participant-suspended",
            "The platform's operator suspended the other buyer; to that person only. The message names no reason: "
            + "the website reads it in the refusal of the person's next pass (POST /platform/passes, 409, reason). "
            + "It is sent although the person is suspended, as listing-removed by the operator is; every other message to them is dropped until the suspension is lifted, which sends no message.",
            EngineEvent.ParticipantSuspended, At.AddHours(49), OtherBuyerSub, null, EngineEvent.ActorOperator, ParticipantId: Id("participant-row:other-buyer")),
        new("24-listing-held",
            "A check was not sure about the listing's text, so the listing waits for the platform's operator; to its owner only. reason names the check, not the text and not the field. "
            + "What is on hold is read from the owner's GET /artifacts/{id} (hold).",
            EngineEvent.ListingHeld, At.AddHours(25), SellerSub, null, EngineEvent.ActorEngine, Listing: Listing, Reason: ListingHold.SourceFieldCheck),
        new("25-listing-released", "The platform's operator released the listing, which is Active again; to its owner only.",
            EngineEvent.ListingReleased, At.AddHours(25).AddMinutes(20), SellerSub, null, EngineEvent.ActorOperator, Listing: Listing),
        new("26-knowledge-waiting",
            "Something the buyer's assistant suggested for the buyer's own knowledge waits for the buyer; to the buyer only. The message names no negotiation, no file and no text. "
            + "What waits is read with the buyer's GET /knowledge/suggestions. It is sent at most once a day (UTC) for each person, however much waits.",
            EngineEvent.KnowledgeWaiting, At.AddMinutes(3), BuyerSub, null, BuyerSub, ParticipantId: Id("participant-row:buyer")),
    ];

    /// <summary>A deal made through the engine's real calls, by two participants the Platform made.</summary>
    public sealed record RealDeal(
        string Body,
        string Signature,
        string KeyId,
        EngineEvent Event,
        string SellerSub,
        string BuyerSub,
        Guid Listing,
        Guid Negotiation,
        Guid Offer)
    {
        public string AgreedAt
        {
            get
            {
                using var document = JsonDocument.Parse(Body);
                return document.RootElement.GetProperty("agreedAt").GetString()!;
            }
        }

        public EventMessages.SignedDealText Text => new(Body, Signature, KeyId);

        /// <summary>The <c>deal</c> messages to both parties, as the delivery pass builds them.</summary>
        public IReadOnlyList<string> Messages()
            =>
            [
                EventMessages.Build(Guid.NewGuid(), Event, BuyerSub, SellerSub, Text),
                EventMessages.Build(Guid.NewGuid(), Event, SellerSub, BuyerSub, Text)
            ];

        /// <summary>The deal's body with this run's IDs, subs and time replaced by the example's.</summary>
        public string AsExample()
            => Body
                .Replace(SellerSub, PlatformContractExamples.SellerSub, StringComparison.Ordinal)
                .Replace(BuyerSub, PlatformContractExamples.BuyerSub, StringComparison.Ordinal)
                .Replace(Listing.ToString("D"), PlatformContractExamples.Listing.ToString("D"), StringComparison.Ordinal)
                .Replace(Negotiation.ToString("D"), PlatformContractExamples.Negotiation.ToString("D"), StringComparison.Ordinal)
                .Replace(Offer.ToString("D"), DealOffer.ToString("D"), StringComparison.Ordinal)
                .Replace(AgreedAt, SignedDealTime(PlatformContractExamples.AgreedAt), StringComparison.Ordinal);
    }

    /// <summary>A time as every signed body writes it: UTC, milliseconds.</summary>
    public static string SignedDealTime(DateTimeOffset at)
        => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// A deal through the real calls: two participants the Platform made (contact emails verified),
    /// a listing the seller makes with <paramref name="listingJson"/>, the buyer's start, the
    /// seller's offer and the buyer's accept. <paramref name="beforeStart"/> runs on the listing
    /// before the negotiation starts.
    /// </summary>
    public static async Task<RealDeal> DealAsync(
        PlatformTestHost host, string listingJson, string sellerEmail, string buyerEmail, object offer, Func<Guid, Task>? beforeStart = null)
    {
        var seller = await PlatformPartyAsync(host, sellerEmail);
        var buyer = await PlatformPartyAsync(host, buyerEmail);
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client, listingJson);
        if (beforeStart is not null)
            await beforeStart(listing);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var offerId = await ListingTestHarness.CreatedIdAsync(seller.Client.PostAsJsonAsync($"/negotiations/{negotiation}/offers", offer));
        await ListingTestHarness.OkAsync(ListingTestHarness.AcceptAsync(buyer.Client, offerId));

        var record = await host.ReadAsync(db => db.DealRecords.AsNoTracking().SingleAsync(d => d.NegotiationId == negotiation));
        var dealEvent = await host.ReadAsync(db => db.EngineEvents.AsNoTracking()
            .SingleAsync(e => e.NegotiationId == negotiation && e.Type == EngineEvent.Deal));
        return new RealDeal(record.Body, record.Signature, record.KeyId, dealEvent, seller.Sub, buyer.Sub, listing, negotiation, offerId);
    }
}

/// <summary>
/// What the request examples name, made through the engine's real calls on one host: two
/// participants the Platform made (a seller with the example listing, and a buyer who started a
/// negotiation on it), an assistant bot of the seller's, the seller's open offer in that
/// negotiation, a pass of the buyer's for a session, and (T22h) an assistant bot of the buyer's
/// whose accept of that offer waits for the buyer, with fresh references for the
/// Platform's creates; T67: a second listing of the seller's, with no negotiation, made for the start example
/// alone (<see cref="WithSecondListingAsync"/>); T23: a pass of the seller's, and the photo the photo examples name, made for them
/// alone (<see cref="WithPhotoAsync"/>). <see cref="Map"/> puts these in place of the example's fixed values: the
/// reverse of <see cref="PlatformContractExamples.RealDeal.AsExample"/>.
/// </summary>
internal sealed record ContractWorld(
    ListingParty Seller,
    ListingParty Buyer,
    Guid Bot,
    Guid Listing,
    Guid Negotiation,
    Guid Offer,
    string Session,
    string Pass,
    string ParticipantRef,
    string BotRef,
    string BuyerAssistantKey,
    Guid WaitingAccept,
    string SellerPass,
    Guid Photo,
    Guid SecondListing)
{
    public static async Task<ContractWorld> MakeAsync(PlatformTestHost host)
    {
        var seller = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);
        var bot = await CreateBotAsync(host, seller.Sub, Dealoware.Domain.Participants.Bot.ScopeAssistant);
        var listing = await ListingTestHarness.CreateIdAsync(seller.Client, PlatformContractExamples.ListingJson);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(
            seller.Client.PostAsJsonAsync($"/negotiations/{negotiation}/offers", PlatformContractExamples.DealOfferBody));
        var session = NewSession();
        var pass = await IssuePassAsync(host, buyer.Sub, session);

        // T22h: the buyer's assistant accepts the seller's offer; the accept waits for the buyer
        // ("every accept waits" is on, and the buyer's side has no copy).
        var assistant = await CreateBotAsync(host, buyer.Sub, Dealoware.Domain.Participants.Bot.ScopeAssistant);
        using var assistantClient = KeyClient(host, assistant.ApiKey);
        var waiting = await DoorwayMoveSupport.WaitsOkAsync(assistantClient, offer);
        return new ContractWorld(seller, buyer, bot.BotId, listing, negotiation, offer, session, pass, NewRef("acct"), NewRef("bot"), assistant.ApiKey, waiting,
            await IssuePassAsync(host, seller.Sub, NewSession()), Guid.NewGuid(), Guid.NewGuid());
    }

    /// <summary>T67: this world with the seller's second listing, for the start example alone.</summary>
    public async Task<ContractWorld> WithSecondListingAsync()
        => this with { SecondListing = await ListingTestHarness.CreateIdAsync(Seller.Client, PlatformContractExamples.ListingJson) };

    /// <summary>T23: this world with a photo of the listing whose file is in the store, and shown when asked.</summary>
    public async Task<ContractWorld> WithPhotoAsync(PlatformTestHost host, bool shown)
    {
        var slot = await PhotoTestSupport.SlotAsync(Seller.Client, Listing);
        var store = Assert.IsType<Dealoware.Infrastructure.Photos.MemoryPhotoStore>(host.Services.GetRequiredService<Dealoware.Domain.Photos.IPhotoStore>());
        Assert.True(store.Upload(slot.Fields, PhotoTestSupport.Picture()));
        if (shown)
            await ListingTestHarness.OkAsync(PhotoTestSupport.UploadedAsync(Seller.Client, slot));
        return this with { Photo = slot.Photo };
    }

    /// <summary>Each fixed value of the examples, with this world's in its place.</summary>
    public IReadOnlyList<(string Example, string Run)> Values =>
    [
        (PlatformContractExamples.SellerSub, Seller.Sub),
        (PlatformContractExamples.BuyerSub, Buyer.Sub),
        (PlatformContractExamples.Bot.ToString("D"), Bot.ToString("D")),
        (PlatformContractExamples.Listing.ToString("D"), Listing.ToString("D")),
        (PlatformContractExamples.Negotiation.ToString("D"), Negotiation.ToString("D")),
        (PlatformContractExamples.DealOffer.ToString("D"), Offer.ToString("D")),
        (PlatformContractExamples.Pass, $"Bearer {Pass}"),
        (PlatformContractExamples.ParticipantRef, ParticipantRef),
        (PlatformContractExamples.BotRef, BotRef),
        (PlatformContractExamples.Session, Session),
        (PlatformContractExamples.AssistantKey, $"ApiKey {BuyerAssistantKey}"),
        (PlatformContractExamples.WaitingAccept.ToString("D"), WaitingAccept.ToString("D")),
        (PlatformContractExamples.SellerPass, $"Bearer {SellerPass}"),
        (PlatformContractExamples.Photo.ToString("D"), Photo.ToString("D")),
        (PlatformContractExamples.SecondListing.ToString("D"), SecondListing.ToString("D")),
    ];

    public string Map(string text)
    {
        foreach (var (example, run) in Values)
            text = text.Replace(example, run, StringComparison.Ordinal);
        return text;
    }

    /// <summary>
    /// The example as this world's call: its method, its target, body, <c>Authorization</c> and
    /// <c>Idempotency-Key</c> with the fixed values mapped and nothing else changed, signed with
    /// the host's key at the host's time. T28: with the example's version of the signature, and in
    /// version 2 its <c>Content-Type</c> and <c>If-Match</c>, whose version is <paramref name="listingVersion"/>.
    /// </summary>
    public SignedCall Call(PlatformTestHost host, RequestExample example, uint? listingVersion = null)
    {
        var method = new HttpMethod(example.Method);
        var target = Map(example.Target);
        var body = Encoding.UTF8.GetBytes(Map(example.Body));
        var authorization = example.Authorization is null ? null : Map(example.Authorization);
        if (example.SignatureVersion == 1)
            return Sign(host, method, target, body, authorization, example.IdempotencyKey);

        var ifMatch = example.IfMatch;
        if (ifMatch is not null)
        {
            Assert.Equal(PlatformContractExamples.ListingETag, ifMatch);
            ifMatch = $"\"{listingVersion ?? throw new ArgumentNullException(nameof(listingVersion))}\"";
        }

        return SignV2(host, method, target, body, authorization, example.IdempotencyKey, example.ContentType, ifMatch);
    }
}

/// <summary>
/// T25e (task document of T25, the largest deal message): the largest listing the engine takes,
/// every text at its cap as far as the request's body allows (1,048,576 bytes), filled with the
/// character that escapes to the most bytes. The engine's deal writes <c>&lt;</c> as
/// <c>\u003C</c> (6 bytes), and the message, which carries the deal as a string, writes that as
/// <c>\\u003C</c> (7 bytes): 7 bytes in the message for each byte of the request.
/// </summary>
internal static class LargestListing
{
    public const char Widest = '<';

    private static readonly JsonSerializerOptions Raw = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Text(int length) => new(Widest, length);

    /// <summary>A JSON body with the raw character, as a client may send it (1 byte each).</summary>
    public static string Json(object body) => JsonSerializer.Serialize(body, Raw);

    /// <summary>
    /// The largest create body a participant can send: intent, city, values, locations at their
    /// caps; a first entity with its name, description, 50 properties and 100 facts at their caps;
    /// a second with its name, description and as many facts as the body has room for.
    /// </summary>
    public static string ForParticipant()
    {
        var body = Common();
        body.Entities.Add(Entity(Text(ArtifactValidator.MaxStringLength), Text(ArtifactValidator.MaxStringLength), withProperties: true, withFacts: true));
        body.Entities.Add(Entity(Text(ArtifactValidator.MaxStringLength), Text(ArtifactValidator.MaxStringLength), withProperties: false, withFacts: true));
        return Fit(body);
    }

    /// <summary>
    /// The create body for the operator's edits: all 50 entities, each with a one-character name
    /// and no description (the operator then sets both to their caps, which no create body has
    /// room for), the last three with facts as far as the body has room.
    /// </summary>
    public static string ForOperatorEdits()
    {
        var body = Common();
        for (var i = 0; i < ArtifactValidator.MaxEntities; i++)
            body.Entities.Add(Entity(Text(1), null, withProperties: false, withFacts: i >= ArtifactValidator.MaxEntities - 3));
        return Fit(body);
    }

    private static ListingBody Common() => new()
    {
        Intent = Text(ArtifactValidator.MaxIntentLength),
        Kind = "repeatable",
        Category = "vehicles",
        Location = new LocationBody("TX", Text(Artifact.LocationCityMaxLength), "78701"),
        Values = Enumerable.Range(0, ArtifactValidator.MaxValues)
            .Select(i => new ValueBody(99_999_999_999_999.9999m, Currency(i)))
            .ToList(),
        Locations = Enumerable.Range(0, ArtifactValidator.MaxLocations).Select(_ => Text(ArtifactValidator.MaxStringLength)).ToList()
    };

    /// <summary>A currency at its cap, of characters that escape, different for each of the 20 values.</summary>
    private static string Currency(int i)
    {
        const string escaping = "<>&";
        return Text(ArtifactValidator.MaxCurrencyLength - 3) + escaping[i % 3] + escaping[i / 3 % 3] + escaping[i / 9 % 3];
    }

    private static EntityBody Entity(string name, string? description, bool withProperties, bool withFacts) => new()
    {
        Name = name,
        Description = description,
        Properties = withProperties
            ? Enumerable.Range(0, ArtifactValidator.MaxPropertiesPerEntity)
                .Select(_ => new PropertyBody(
                    Text(ArtifactValidator.MaxPropertyStringLength),
                    Text(ArtifactValidator.MaxPropertyStringLength),
                    Text(ArtifactValidator.MaxPropertyStringLength)))
                .ToList()
            : null,
        Facts = withFacts
            ? Enumerable.Range(0, ArtifactValidator.MaxFactsPerEntity).Select(_ => Text(ArtifactValidator.MaxStringLength)).ToList()
            : null
    };

    /// <summary>
    /// Shortens the facts of the last entities that have any until the body is at most
    /// <see cref="Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes"/> bytes: whole facts first, then the last
    /// one by exactly the bytes still over (each character is one byte).
    /// </summary>
    private static string Fit(ListingBody body)
    {
        while (true)
        {
            var json = Json(body);
            var over = Encoding.UTF8.GetByteCount(json) - Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes;
            if (over <= 0)
                return json;
            var facts = body.Entities.Last(e => e.Facts is { Count: > 0 }).Facts!;
            while (over > 0 && facts.Count > 0)
            {
                var last = facts[^1];
                if (last.Length > over)
                {
                    facts[^1] = last[..(int)(last.Length - over)];
                    over = 0;
                }
                else
                {
                    facts.RemoveAt(facts.Count - 1);
                    over -= last.Length + 3;
                }
            }
        }
    }

    private sealed class ListingBody
    {
        public List<EntityBody> Entities { get; } = [];
        public string Intent { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public LocationBody? Location { get; init; }
        public List<ValueBody> Values { get; init; } = [];
        public List<string> Locations { get; init; } = [];
    }

    private sealed class EntityBody
    {
        public string Name { get; init; } = string.Empty;
        public string? Description { get; init; }
        public List<PropertyBody>? Properties { get; init; }
        public List<string>? Facts { get; init; }
    }

    private sealed record PropertyBody(string Name, string Type, string Value);

    private sealed record LocationBody(string State, string City, string Zip);

    private sealed record ValueBody(decimal Amount, string Currency);
}

/// <summary>
/// The writer of the contract's examples: runs only when <see cref="PlatformContract.WriteSetting"/>
/// is <c>1</c>, so a normal run never changes the folder.
/// </summary>
public sealed class ContractWriteFactAttribute : FactAttribute
{
    public ContractWriteFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(PlatformContract.WriteSetting) != "1")
            Skip = $"Writes the contract's examples; runs only with {PlatformContract.WriteSetting}=1.";
    }
}

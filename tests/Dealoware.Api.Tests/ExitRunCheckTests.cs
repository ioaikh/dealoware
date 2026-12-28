using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dealoware.ExitRun;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-02 (task document 4): each of the tool's checks fails when it should, on made-up inputs:
/// a changed byte; an unknown key ID (the set read again once, then a failure); a message to the
/// wrong address; a message holding another participant's sub, name or email; a missing, repeated
/// or out-of-order message; a <c>deal</c> at the second buyer; a deal whose listing copy differs.
/// And each passes on the right input, so the failures are the inputs', not the checker's.
/// </summary>
public sealed class ExitRunCheckTests
{
    private const string RunId = "0a1b2c3d";

    private static readonly DealIds Ids = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    private static readonly Identity Seller = Who("seller", "seller");
    private static readonly Identity Buyer = Who("buyer", "buyer");
    private static readonly Identity Buyer2 = Who("buyer2", "second buyer");

    private static readonly (string, string)[] Forbidden = [("the listing's search word", "zqabcdefghij"), ("an offer's terms", "TEST terms")];

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static Identity Who(string role, string name)
        => new(role, "participant:" + Guid.NewGuid(), $"TEST exit run {RunId} {name}", $"{role}-{RunId}@example.com",
            $"{role}-login-{RunId}@example.com", $"https://receiver.example.com/in/secretsecretsecret/{RunId}/{role}");

    private static IReadOnlyList<Identity> Others(Identity me) => new[] { Seller, Buyer, Buyer2 }.Where(i => i != me).ToList();

    // ------------------------------------------------------------ signatures

    [Fact]
    public async Task ASignedMessagePasses_AndTheSameBodyWithOneByteChangedFails()
    {
        var keys = KeysOf(("k1", _key));
        var message = Signed("seller", Event(Seller, new Expected("negotiation-started", "you", "N1", Ids.N1)), "k1");
        Assert.Null(await keys.CheckMessageAsync(message, CancellationToken.None));

        var changed = new Dealoware.ExitRun.ReceivedMessage("seller", message.ReceivedAt, EventKeys.Changed(message.Body), message.Headers);
        Assert.Contains("does not check", await keys.CheckMessageAsync(changed, CancellationToken.None));
    }

    [Fact]
    public async Task AnUnknownKeyId_TheSetIsReadAgainOnce_ThenTheCheckFails()
    {
        var reads = 0;
        var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new EventKeys(_ => { reads++; return Task.FromResult<JsonElement?>(Set(("k1", _key))); });
        await keys.LoadAsync(CancellationToken.None);
        var message = Signed("seller", Event(Seller, new Expected("negotiation-started", "you", "N1", Ids.N1)), "k9", other);

        Assert.Contains("does not list", await keys.CheckMessageAsync(message, CancellationToken.None));
        Assert.Equal(2, reads);
        Assert.Contains("does not list", await keys.CheckMessageAsync(message, CancellationToken.None));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task AnUnknownKeyId_ThatTheSetReadAgainHolds_Passes()
    {
        var reads = 0;
        var rotated = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new EventKeys(_ => Task.FromResult<JsonElement?>(++reads == 1 ? Set(("k1", _key)) : Set(("k1", _key), ("k2", rotated))));
        await keys.LoadAsync(CancellationToken.None);
        var message = Signed("seller", Event(Seller, new Expected("negotiation-started", "you", "N1", Ids.N1)), "k2", rotated);
        Assert.Null(await keys.CheckMessageAsync(message, CancellationToken.None));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task AMessageSignedWithAnotherKey_OrWhoseIdHeaderDiffers_Fails()
    {
        var keys = KeysOf(("k1", _key));
        var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var forged = Signed("seller", Event(Seller, new Expected("negotiation-started", "you", "N1", Ids.N1)), "k1", stranger);
        Assert.Contains("does not check", await keys.CheckMessageAsync(forged, CancellationToken.None));

        var good = Signed("seller", Event(Seller, new Expected("negotiation-started", "you", "N1", Ids.N1)), "k1");
        var headers = new Dictionary<string, string>(good.Headers) { [Dealoware.ExitRun.ReceivedMessage.MessageIdHeader] = Guid.NewGuid().ToString() };
        Assert.Contains("Dealoware-Message-Id", await keys.CheckMessageAsync(new Dealoware.ExitRun.ReceivedMessage("seller", good.ReceivedAt, good.Body, headers), CancellationToken.None));
    }

    [Fact]
    public async Task TheDealsOwnSignature_FailsOnAChangedByte()
    {
        var keys = KeysOf(("k1", _key));
        var text = DealText(_ => { });
        var signature = EventKeys.Base64Url(_key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Null(await keys.CheckDealAsync(text, signature, "k1", CancellationToken.None));
        Assert.NotNull(await keys.CheckDealAsync(text.Replace("35", "36"), signature, "k1", CancellationToken.None));
        Assert.Contains("does not list", await keys.CheckDealAsync(text, signature, "k7", CancellationToken.None));
    }

    // ------------------------------------------------------------ what each address received

    [Fact]
    public void TheWholeTable_AtEachAddress_Passes()
    {
        var table = EventTable.Build(Ids, all: true);
        foreach (var me in new[] { Seller, Buyer, Buyer2 })
            Assert.Empty(MessageChecks.Check(me.Role, Received(me, table[me.Role]), table[me.Role], me, Others(me), RunId, Forbidden));
    }

    [Fact]
    public void AMessageToTheWrongAddress_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Seller, table["seller"]).ToList();

        // A message meant for the buyer (its recipient), at the seller's address.
        messages.Add(Unsigned("seller", Event(Buyer, new Expected("negotiation-started", "you", "N1", Ids.N1))));
        var failures = MessageChecks.Check("seller", messages, table["seller"], Seller, Others(Seller), RunId, Forbidden);
        Assert.Contains(failures, f => f.Contains("another recipient", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sub")]
    [InlineData("name")]
    [InlineData("contact")]
    [InlineData("login")]
    [InlineData("address")]
    [InlineData("word")]
    [InlineData("terms")]
    public void AnEventHoldingAnotherParticipantsIdentity_OrTextUsersWrote_Fails(string what)
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Seller, table["seller"]).ToList();
        var leaked = what switch
        {
            "sub" => Buyer.Sub,
            "name" => Buyer.DisplayName,
            "contact" => Buyer.ContactEmail,
            "login" => Buyer.LoginEmail,
            "address" => Buyer.Address,
            "word" => "zqabcdefghij",
            _ => "TEST terms A",
        };
        var body = JsonNode.Parse(messages[1].Text)!.AsObject();
        body["note"] = leaked;
        messages[1] = Unsigned("seller", body.ToJsonString(), messages[1].ReceivedAt);

        var failures = MessageChecks.Check("seller", messages, table["seller"], Seller, Others(Seller), RunId, Forbidden);
        Assert.Contains(failures, f => f.Contains("holds", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSecondBuyersAddress_IsNotTakenForTheBuyers()
    {
        // The buyer's address is the start of the second buyer's: a message naming the second
        // buyer's address does not count as the buyer's, and the reverse holds.
        Assert.False(Leaks.Contains($"to {Buyer2.Address} now", Buyer.Address));
        Assert.True(Leaks.Contains($"to {Buyer.Address} now", Buyer.Address));
        Assert.True(Leaks.Contains($"\"{Buyer.Address}\"", Buyer.Address));
    }

    [Fact]
    public void AMissingMessage_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer, table["buyer"]).ToList();
        messages.RemoveAt(3);
        var failures = MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden);
        Assert.Contains(failures, f => f.Contains("missing", StringComparison.Ordinal));
    }

    /// <summary>
    /// T24-19 (task document 5): the run suspends nobody, so its table has no
    /// <c>participant-suspended</c>, and one that reached an address fails the run: it names neither
    /// the run's negotiations nor its listing.
    /// </summary>
    [Fact]
    public void AParticipantSuspendedMessage_FailsTheRun()
    {
        var table = EventTable.Build(Ids, all: true);
        foreach (var me in new[] { Seller, Buyer, Buyer2 })
        {
            Assert.DoesNotContain(table[me.Role], e => e.Type == "participant-suspended");
            var messages = Received(me, table[me.Role]).ToList();
            var body = new JsonObject
            {
                ["kind"] = "dealoware.event",
                ["id"] = Guid.NewGuid().ToString(),
                ["eventId"] = Guid.NewGuid().ToString(),
                ["type"] = "participant-suspended",
                ["formatVersion"] = 1,
                ["time"] = "2026-12-21T10:00:00.000Z",
                ["recipient"] = me.Sub,
                ["by"] = "operator",
            };
            messages.Add(Unsigned(me.Role, body.ToJsonString(), messages[^1].ReceivedAt.AddSeconds(1)));
            Assert.NotEmpty(MessageChecks.Check(me.Role, messages, table[me.Role], me, Others(me), RunId, Forbidden));
        }
    }

    [Fact]
    public void ARepeatWithTheSameId_CountsOnce_ButARepeatedEventWithANewId_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer, table["buyer"]).ToList();
        var again = messages[2];
        messages.Add(new Dealoware.ExitRun.ReceivedMessage("buyer", messages[^1].ReceivedAt.AddSeconds(1), again.Body, again.Headers));
        Assert.Empty(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden));

        var body = JsonNode.Parse(again.Text)!.AsObject();
        body["id"] = Guid.NewGuid().ToString();
        messages.Add(Unsigned("buyer", body.ToJsonString(), messages[^1].ReceivedAt.AddSeconds(1)));
        var failures = MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden);
        Assert.NotEmpty(failures);
    }

    // ------------------------------------------------------------ the receiver's read (2.3)

    private const string ReadSecret = "readsecretreadsecretreadsecret01";

    private static string Item(string id, string role, long ms, string? messageId, byte[] body, int? size = null)
        => new JsonObject
        {
            ["id"] = id,
            ["role"] = role,
            ["receivedAt"] = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            ["receivedAtMs"] = ms,
            ["headers"] = new JsonObject { ["Dealoware-Message-Id"] = messageId, ["Dealoware-Key-Id"] = null, ["Dealoware-Signature"] = null },
            ["contentType"] = "application/json; charset=utf-8",
            ["size"] = size ?? body.Length,
            ["bodyBase64"] = Convert.ToBase64String(body),
        }.ToJsonString();

    private static string Page(string? next, params string[] items)
        => $"{{\"runId\":\"{RunId}\",\"messages\":[{string.Join(",", items)}],\"next\":{(next is null ? "null" : "\"" + next + "\"")}}}";

    private static (ReceiverClient Client, StubEngine Stub) Receiver()
    {
        var stub = new StubEngine();
        var record = new RunRecord(null, RunId, new Withheld(), new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var client = new ReceiverClient(stub, new Uri("https://receiver.example.net"), "writesecretwritesecretwritesecret1", ReadSecret, new RunSettings(), new FakeClock(), record);
        return (client, stub);
    }

    [Fact]
    public async Task TheReceiversRead_FollowsNextToTheEnd_AndSortsTheRunsMessagesByAddress()
    {
        var (client, stub) = Receiver();
        var a = Encoding.UTF8.GetBytes("""{"kind":"dealoware.challenge","id":"m1"}""");
        var b = Encoding.UTF8.GetBytes("""{"kind":"dealoware.challenge","id":"m2"}""");
        var c = Encoding.UTF8.GetBytes("""{"kind":"dealoware.challenge","id":"m3"}""");
        const string first = "1766311200000-0000000000000001";
        const string second = "1766311200005-0000000000000003";
        stub.Answers.Enqueue(_ => StubEngine.Status(200, body: Page(first, Item(first, "seller", 1766311200000, "m1", a))));
        // The engine's resend of m2 after a time-out: another item, the same Dealoware-Message-Id.
        stub.Answers.Enqueue(_ => StubEngine.Status(200, body: Page(second,
            Item("1766311200004-0000000000000002", "buyer", 1766311200004, "m2", b),
            Item(second, "buyer", 1766311200005, "m2", b))));
        stub.Answers.Enqueue(_ => StubEngine.Status(200, body: Page(null, Item("1766311200009-0000000000000004", "buyer2", 1766311200009, "m3", c))));
        var authorizations = new List<string?>();
        stub.OnSend = r => authorizations.Add(r.Headers.Authorization?.ToString());

        var since = new DateTimeOffset(2026, 12, 21, 9, 55, 0, TimeSpan.Zero);
        var read = await client.ReadAsync(1, "C01", RunId, since, withSecret: true, CancellationToken.None);

        Assert.Equal(200, read.Status);
        Assert.Equal(
            [$"/out/{RunId}?limit=50&since={since.ToUnixTimeMilliseconds()}", $"/out/{RunId}?limit=50&after={first}", $"/out/{RunId}?limit=50&after={second}"],
            stub.Sent.Select(s => s.Path));
        Assert.All(authorizations, x => Assert.Equal("Bearer " + ReadSecret, x));
        Assert.Equal(["seller", "buyer", "buyer", "buyer2"], read.Messages.Select(m => m.Address));
        Assert.Single(read.Of("seller"));
        Assert.Equal(2, read.Of("buyer").Count);
        Assert.Single(MessageChecks.Distinct(read.Of("buyer")));
        Assert.Equal(b, read.Of("buyer")[0].Body);
        Assert.Equal("m2", read.Of("buyer")[0].Header(Dealoware.ExitRun.ReceivedMessage.MessageIdHeader));
        Assert.Null(read.Of("buyer")[0].Header(Dealoware.ExitRun.ReceivedMessage.KeyIdHeader));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1766311200004), read.Of("buyer")[0].ReceivedAt);
    }

    [Fact]
    public async Task TheReceiversRead_WithoutTheSecret_SendsNoAuthorization_AndGivesBackItsStatus()
    {
        var (client, stub) = Receiver();
        stub.Answers.Enqueue(_ => StubEngine.Status(404, body: """{"error":"not_found"}"""));
        var authorizations = new List<string?>();
        stub.OnSend = r => authorizations.Add(r.Headers.Authorization?.ToString());

        var read = await client.ReadAsync(1, "C01", RunId, null, withSecret: false, CancellationToken.None);

        Assert.Equal(404, read.Status);
        Assert.Empty(read.Messages);
        Assert.Equal([$"/out/{RunId}?limit=50"], stub.Sent.Select(s => s.Path));
        Assert.Equal([null], authorizations);
    }

    public static TheoryData<string> BadPages => new()
    {
        // No bodyBase64.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAtMs":1766311200000,"headers":{},"size":2}],"next":null}""",
        // No role.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","receivedAtMs":1766311200000,"headers":{},"bodyBase64":"e30=","size":2}],"next":null}""",
        // No receivedAtMs.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","headers":{},"bodyBase64":"e30=","size":2}],"next":null}""",
        // A size other than the body's.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAtMs":1766311200000,"headers":{},"bodyBase64":"e30=","size":3}],"next":null}""",
        // Another run's messages.
        """{"runId":"ffffffff","messages":[],"next":null}""",
        // No messages member.
        """{"next":null}""",
        // No size.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAtMs":1766311200000,"headers":{},"bodyBase64":"e30="}],"next":null}""",
        // No headers.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAtMs":1766311200000,"bodyBase64":"e30=","size":2}],"next":null}""",
        // Headers that are not an object.
        $$"""{"runId":"{{RunId}}","messages":[{"id":"1766311200000-0000000000000001","role":"seller","receivedAtMs":1766311200000,"headers":"none","bodyBase64":"e30=","size":2}],"next":null}""",
        // A next that is not text.
        $$"""{"runId":"{{RunId}}","messages":[],"next":5}""",
    };

    [Theory]
    [MemberData(nameof(BadPages))]
    public async Task TheReceiversRead_FailsOnAnAnswerNotInTheReceiversForm(string page)
    {
        var (client, stub) = Receiver();
        stub.Answers.Enqueue(_ => StubEngine.Status(200, body: page));
        var failure = await Assert.ThrowsAsync<StepFailure>(() => client.ReadAsync(13, "C17", RunId, null, withSecret: true, CancellationToken.None));
        Assert.Equal("C17", failure.Check);
    }

    [Fact]
    public async Task TheReceiversRead_FailsWhenNextDoesNotMoveOn()
    {
        var (client, stub) = Receiver();
        const string next = "1766311200000-0000000000000001";
        stub.Otherwise = _ => StubEngine.Status(200, body: Page(next));
        var failure = await Assert.ThrowsAsync<StepFailure>(() => client.ReadAsync(15, "C19", RunId, null, withSecret: true, CancellationToken.None));
        Assert.Contains("does not move on", failure.Message, StringComparison.Ordinal);
        Assert.Equal(2, stub.Sent.Count);
    }

    [Fact]
    public void AMessageAtAnAddressOfNoParticipant_IsAStray()
    {
        var messages = new[]
        {
            Unsigned("seller", Challenge(Seller)),
            Unsigned("buyer3", Challenge(Buyer)),
        };
        Assert.Equal(1, MessageChecks.Strays(messages, ["seller", "buyer", "buyer2"]));
        Assert.Equal(0, MessageChecks.Strays(messages.Take(1), ["seller", "buyer", "buyer2"]));
    }

    [Fact]
    public void CopiesOfOneMessageThatDiffer_Fail()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer, table["buyer"]).ToList();
        var again = messages[2];
        var changed = JsonNode.Parse(again.Text)!.AsObject();
        changed["amount"] = 31;
        messages.Add(new Dealoware.ExitRun.ReceivedMessage("buyer", messages[^1].ReceivedAt.AddSeconds(1), Encoding.UTF8.GetBytes(changed.ToJsonString()), again.Headers));
        Assert.Contains(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden),
            f => f.Contains("copies of one message", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEscapedEmailOrAddress_IsFoundAllTheSame()
    {
        var escapedEmail = Seller.ContactEmail.Replace("@", "\\u0040", StringComparison.Ordinal);
        Assert.Contains("contact email", string.Join(",", Leaks.Holds($"{{\"note\":\"{escapedEmail}\"}}", Leaks.PersonalOf(Seller, RunId))));
        var escapedAddress = Seller.Address.Replace("/", "\\/", StringComparison.Ordinal);
        Assert.NotEmpty(Leaks.Holds($"{{\"note\":\"{escapedAddress}\"}}", Leaks.PersonalOf(Seller, RunId)));
        Assert.Empty(Leaks.Holds("{\"note\":\"nothing \\u0041 here\"}", Leaks.PersonalOf(Seller, RunId)));
    }

    [Fact]
    public void AnEscapedBackslash_IsTakenFirst_SoItsUIsNotDecoded()
    {
        // JSON "\\u0040" is a backslash followed by the text u0040, not an @.
        var text = "{\"note\":\"" + Seller.ContactEmail.Replace("@", "\\\\u0040", StringComparison.Ordinal) + "\"}";
        Assert.Equal("{\"note\":\"" + Seller.ContactEmail.Replace("@", "\\u0040", StringComparison.Ordinal) + "\"}", Leaks.Unescaped(text));
        Assert.Empty(Leaks.Holds(text, Leaks.PersonalOf(Seller, RunId)));
        Assert.Equal("a@b \\ \" /", Leaks.Unescaped("a\\u0040b \\\\ \\\" \\/"));
    }

    private static JsonElement Result(Guid id, string name)
        => JsonDocument.Parse(new JsonObject
        {
            ["id"] = id.ToString(),
            ["entities"] = new JsonArray(new JsonObject { ["name"] = name }),
        }.ToJsonString()).RootElement.Clone();

    [Fact]
    public void TheSearch_TakesOnlyTheRunsListing_ByItsName()
    {
        const string word = "zqabcdefghij";
        var listing = Guid.NewGuid();
        Assert.Equal(listing, SearchChecks.TheRunsListing([Result(listing, "TEST " + word)], word, listing, "buyer"));

        // Another listing first in the results, and the run's second: no first-result fallback.
        var two = Assert.Throws<StepFailure>(() => SearchChecks.TheRunsListing([Result(Guid.NewGuid(), "TEST other"), Result(listing, "TEST " + word)], word, listing, "buyer"));
        Assert.Contains("2 results", two.Reason, StringComparison.Ordinal);

        // One result, but not named for the word.
        Assert.Throws<StepFailure>(() => SearchChecks.TheRunsListing([Result(listing, "TEST other")], word, listing, "buyer"));

        // One result named for the word, but not the run's listing.
        var other = Assert.Throws<StepFailure>(() => SearchChecks.TheRunsListing([Result(Guid.NewGuid(), "TEST " + word)], word, listing, "buyer"));
        Assert.Contains("another listing", other.Reason, StringComparison.Ordinal);
        Assert.Equal("C06", other.Check);
    }

    [Fact]
    public void MessagesOutOfOrder_Fail()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Seller, table["seller"]).ToList();

        // N0's close and its offer's cancel, the other way round.
        var close = messages.FindIndex(m => m.Type == "negotiation-closed");
        var cancel = messages.FindIndex(m => m.Type == "offer-cancelled");
        (messages[close], messages[cancel]) = (Retimed(messages[cancel], messages[close].ReceivedAt), Retimed(messages[close], messages[cancel].ReceivedAt));
        var failures = MessageChecks.Check("seller", messages, table["seller"], Seller, Others(Seller), RunId, Forbidden);
        Assert.Contains(failures, f => f.Contains("N0", StringComparison.Ordinal));
    }

    [Fact]
    public void AWrongBy_OrAMissingAmount_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer, table["buyer"]).ToList();
        var placed = JsonNode.Parse(messages[1].Text)!.AsObject();
        placed["by"] = "other-party";
        messages[1] = Unsigned("buyer", placed.ToJsonString(), messages[1].ReceivedAt);
        Assert.Contains(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden), f => f.EndsWith("(by)", StringComparison.Ordinal));

        // messages[3] is N0's offer-placed (T63f: after N0's parameters-needed).
        messages = Received(Buyer, table["buyer"]).ToList();
        placed = JsonNode.Parse(messages[3].Text)!.AsObject();
        Assert.Equal("offer-placed", placed["type"]!.GetValue<string>());
        placed.Remove("amount");
        messages[3] = Unsigned("buyer", placed.ToJsonString(), messages[3].ReceivedAt);
        Assert.Contains(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden), f => f.Contains("amount", StringComparison.Ordinal));
    }

    [Fact]
    public void ADealAtTheSecondBuyersAddress_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer2, table["buyer2"]).ToList();
        messages.Add(Unsigned("buyer2", Event(Buyer2, new Expected("deal", "engine", "N1", Ids.N1, Ids.O2)), messages[^1].ReceivedAt.AddSeconds(1)));
        var failures = MessageChecks.Check("buyer2", messages, table["buyer2"], Buyer2, Others(Buyer2), RunId, Forbidden);
        Assert.Contains(failures, f => f.Contains("should hear nothing of", StringComparison.Ordinal));
    }

    [Fact]
    public void NoChallenge_OrTwo_Fails()
    {
        var table = EventTable.Build(Ids, all: true);
        var messages = Received(Buyer, table["buyer"]).Where(m => m.Kind != MessageChecks.ChallengeKind).ToList();
        Assert.Contains(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden), f => f.Contains("0 challenge", StringComparison.Ordinal));

        messages = Received(Buyer, table["buyer"]).ToList();
        messages.Add(Unsigned("buyer", Challenge(Buyer), messages[^1].ReceivedAt.AddSeconds(1)));
        Assert.Contains(MessageChecks.Check("buyer", messages, table["buyer"], Buyer, Others(Buyer), RunId, Forbidden), f => f.Contains("2 challenge", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ the deal's content

    [Fact]
    public void TheDeal_AsAgreedAndListed_Passes()
        => Assert.Empty(DealChecks.Check(DealText(_ => { }), Ids, Listed, Seller, Buyer, [Seller, Buyer, Buyer2], RunId));

    [Theory]
    [InlineData("entity name", "the listing copy's entity name differs")]
    [InlineData("description", "the listing copy's entity description differs")]
    [InlineData("fact", "the listing copy's facts differ")]
    [InlineData("property", "the listing copy's property differs")]
    [InlineData("value", "the listing copy's value differs")]
    [InlineData("city", "the listing copy's city differs")]
    [InlineData("state", "the listing copy's state differs")]
    [InlineData("category", "the listing copy's category differs")]
    [InlineData("kind", "the listing copy's kind is not Single")]
    [InlineData("locations", "the listing copy's free-text locations differ")]
    [InlineData("id", "the listing copy's ID differs")]
    public void ADealWhoseListingCopyDiffers_Fails(string what, string expected)
    {
        var text = DealText(deal =>
        {
            var listing = deal["listing"]!.AsObject();
            var entity = listing["entities"]![0]!.AsObject();
            switch (what)
            {
                case "entity name": entity["name"] = "TEST zqother"; break;
                case "description": entity["description"] = "TEST another"; break;
                case "fact": entity["facts"] = new JsonArray("TEST another fact"); break;
                case "property": entity["properties"]![0]!["value"] = "TEST iron"; break;
                case "value": listing["values"]![0]!["amount"] = 41m; break;
                case "city": listing["locationCity"] = "TEST Troy"; break;
                case "state": listing["locationState"] = "NJ"; break;
                case "category": listing["category"] = "other"; break;
                case "kind": listing["kind"] = "Repeatable"; break;
                case "locations": listing["locations"] = new JsonArray("TEST back room"); break;
                case "id": listing["id"] = Guid.NewGuid().ToString(); break;
            }
        });
        Assert.Contains(expected, DealChecks.Check(text, Ids, Listed, Seller, Buyer, [Seller, Buyer, Buyer2], RunId));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("name")]
    [InlineData("address")]
    [InlineData("owner")]
    [InlineData("contact")]
    [InlineData("terms")]
    [InlineData("terms-cleaned")]
    public void ADealHoldingWhatItMustNot_OrMissingWhatItMust_Fails(string what)
    {
        var text = DealText(deal =>
        {
            switch (what)
            {
                case "login": deal["partyA"]!["loginEmail"] = Buyer.LoginEmail; break;
                case "name": deal["partyB"]!["displayName"] = Seller.DisplayName; break;
                case "address": deal["partyB"]!["callback"] = Seller.Address; break;
                case "owner": deal["partyB"]!["ownsListing"] = false; break;
                case "contact": deal["partyA"]!["contactEmail"] = null; break;
                case "terms": deal["terms"] = "TEST terms A"; break;
                case "terms-cleaned": deal["terms"] = "TEST terms B"; break;
            }
        });
        Assert.NotEmpty(DealChecks.Check(text, Ids, Listed, Seller, Buyer, [Seller, Buyer, Buyer2], RunId));
    }

    // ------------------------------------------------------------ made-up inputs

    private static readonly DateTimeOffset At = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    private static readonly ListingInput Listed = new(
        "TEST zqabcdefghij", $"TEST exit run {RunId} item", "TEST stands on a table", "TEST material", "TEST text", "TEST brass",
        "sell", "single", "goods", "NY", "TEST Albany", "12207", "TEST front room", 40m, "USD", At, At.AddDays(7));

    private static string DealText(Action<JsonObject> change)
    {
        var deal = new JsonObject
        {
            ["kind"] = "dealoware.deal",
            ["formatVersion"] = 1,
            ["negotiationId"] = Ids.N1.ToString(),
            ["offerId"] = Ids.O2.ToString(),
            ["agreedAt"] = "2026-12-21T10:05:00.000Z",
            ["amount"] = 35m,
            ["currency"] = "USD",
            ["terms"] = $"TEST terms B terms-{RunId}@example.com",
            ["partyA"] = new JsonObject { ["sub"] = Buyer.Sub, ["contactEmail"] = Buyer.ContactEmail, ["ownsListing"] = false },
            ["partyB"] = new JsonObject { ["sub"] = Seller.Sub, ["contactEmail"] = Seller.ContactEmail, ["ownsListing"] = true },
            ["listing"] = new JsonObject
            {
                ["id"] = Ids.Listing.ToString(),
                ["intent"] = "sell",
                ["kind"] = "Single",
                ["category"] = "goods",
                ["locationState"] = "NY",
                ["locationCity"] = "TEST Albany",
                ["locationZip"] = "12207",
                ["locations"] = new JsonArray("TEST front room"),
                ["entities"] = new JsonArray(new JsonObject
                {
                    ["name"] = "TEST zqabcdefghij",
                    ["description"] = $"TEST exit run {RunId} item",
                    ["facts"] = new JsonArray("TEST stands on a table"),
                    ["properties"] = new JsonArray(new JsonObject { ["name"] = "TEST material", ["type"] = "TEST text", ["value"] = "TEST brass" }),
                }),
                ["values"] = new JsonArray(new JsonObject { ["amount"] = 40m, ["currency"] = "USD" }),
            },
        };
        change(deal);
        return deal.ToJsonString();
    }

    /// <summary>The messages <paramref name="me"/>'s address should receive, with its challenge first, as arrived.</summary>
    private static List<Dealoware.ExitRun.ReceivedMessage> Received(Identity me, IReadOnlyList<Expected> table)
    {
        var list = new List<Dealoware.ExitRun.ReceivedMessage> { Unsigned(me.Role, Challenge(me), At) };
        var i = 1;
        foreach (var expected in table)
            list.Add(Unsigned(me.Role, Event(me, expected), At.AddSeconds(i++)));
        return list;
    }

    private static string Challenge(Identity me)
        => new JsonObject
        {
            ["kind"] = "dealoware.challenge",
            ["id"] = Guid.NewGuid().ToString(),
            ["formatVersion"] = 1,
            ["callbackId"] = Guid.NewGuid().ToString(),
            ["recipient"] = me.Sub,
            ["code"] = "made-up-code",
        }.ToJsonString();

    private static string Event(Identity recipient, Expected e)
    {
        var body = new JsonObject
        {
            ["kind"] = "dealoware.event",
            ["id"] = Guid.NewGuid().ToString(),
            ["eventId"] = Guid.NewGuid().ToString(),
            ["type"] = e.Type,
            ["formatVersion"] = 1,
            ["time"] = "2026-12-21T10:00:00.000Z",
            ["recipient"] = recipient.Sub,
            ["by"] = e.By,
        };
        if (e.Group == "listing")
            body["listingId"] = e.GroupId.ToString();
        else
            body["negotiationId"] = e.GroupId.ToString();
        if (e.Offer is { } offer)
            body["offerId"] = offer.ToString();
        if (e.Replaces is { } replaces)
            body["replacesOfferId"] = replaces.ToString();
        if (e.Reason is { } reason)
            body["reason"] = reason;
        if (e.Amount is { } amount)
        {
            body["amount"] = amount;
            body["currency"] = "USD";
        }

        return body.ToJsonString();
    }

    private static Dealoware.ExitRun.ReceivedMessage Unsigned(string address, string body, DateTimeOffset? at = null)
    {
        var id = JsonNode.Parse(body)!["id"]!.GetValue<string>();
        return new Dealoware.ExitRun.ReceivedMessage(address, at ?? At, Encoding.UTF8.GetBytes(body), new Dictionary<string, string> { [Dealoware.ExitRun.ReceivedMessage.MessageIdHeader] = id });
    }

    private static Dealoware.ExitRun.ReceivedMessage Retimed(Dealoware.ExitRun.ReceivedMessage m, DateTimeOffset at) => new(m.Address, at, m.Body, m.Headers);

    private Dealoware.ExitRun.ReceivedMessage Signed(string address, string body, string keyId, ECDsa? key = null)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var signature = EventKeys.Base64Url((key ?? _key).SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return new Dealoware.ExitRun.ReceivedMessage(address, At, bytes, new Dictionary<string, string>
        {
            [Dealoware.ExitRun.ReceivedMessage.MessageIdHeader] = JsonNode.Parse(body)!["id"]!.GetValue<string>(),
            [Dealoware.ExitRun.ReceivedMessage.KeyIdHeader] = keyId,
            [Dealoware.ExitRun.ReceivedMessage.SignatureHeader] = signature,
        });
    }

    private static EventKeys KeysOf(params (string Id, ECDsa Key)[] keys)
    {
        var set = Set(keys);
        var loaded = new EventKeys(_ => Task.FromResult<JsonElement?>(set));
        loaded.LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        return loaded;
    }

    private static JsonElement Set(params (string Id, ECDsa Key)[] keys)
    {
        var list = new JsonArray();
        foreach (var (id, key) in keys)
        {
            var p = key.ExportParameters(false);
            list.Add(new JsonObject
            {
                ["kty"] = "EC", ["crv"] = "P-256", ["alg"] = "ES256", ["use"] = "sig", ["kid"] = id,
                ["x"] = EventKeys.Base64Url(p.Q.X!), ["y"] = EventKeys.Base64Url(p.Q.Y!),
            });
        }

        return JsonDocument.Parse(new JsonObject { ["keys"] = list }.ToJsonString()).RootElement.Clone();
    }
}

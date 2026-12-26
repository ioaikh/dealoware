using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Endpoints;
using Dealoware.Domain.Events;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.CallbackTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-17 and T17-18 (task document 2.7): the callback routes and the proof, against a local
/// test receiver. The limits under parallel requests, parallel guesses at a code included, are in
/// <see cref="CallbackChallengeLimitPostgresTests"/>.
/// </summary>
[Collection("WebAppTests")]
public class CallbackAddressTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public CallbackAddressTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T17_17_EveryRoute_WithoutSignIn_Is401WithNoBody()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));
        using var anonymous = env.Host.CreateClient();
        using var wrongKey = env.Host.CreateClient();
        wrongKey.DefaultRequestHeaders.Add("Authorization", "ApiKey not-a-key");

        foreach (var client in new[] { anonymous, wrongKey })
        {
            await AssertEmptyAsync(await AddAsync(client, UrlFor("other")), HttpStatusCode.Unauthorized);
            await AssertEmptyAsync(await client.GetAsync("/callbacks"), HttpStatusCode.Unauthorized);
            await AssertEmptyAsync(await ChallengeAsync(client, id), HttpStatusCode.Unauthorized);
            await AssertEmptyAsync(await ProveAsync(client, id, "00"), HttpStatusCode.Unauthorized);
            await AssertEmptyAsync(await RemoveCallbackAsync(client, id), HttpStatusCode.Unauthorized);
        }

        Assert.Equal(CallbackAddress.Pending, (await AddressAsync(_factory, id)).Status);
        Assert.Empty(env.Receiver.Requests);
    }

    [Fact]
    public async Task T17_17_Add_List_AndRemove()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var other = await RegisterAsync(env.Host, "other");

        using var added = await AddAsync(owner.Client, "https://Hooks.Receiver.Test/in/events?x=1");
        var text = await added.Content.ReadAsStringAsync();
        Assert.True(added.StatusCode == HttpStatusCode.Created, text);
        var body = JsonDocument.Parse(text).RootElement;
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"/callbacks/{id}", added.Headers.Location?.OriginalString);
        Assert.Equal("https://hooks.receiver.test/in/events?x=1", body.GetProperty("url").GetString());
        Assert.Equal("pending", body.GetProperty("status").GetString());
        Assert.True(body.TryGetProperty("createdAt", out _));

        var stored = await AddressAsync(_factory, id);
        Assert.Equal(owner.Sub, stored.OwnerSub);
        Assert.Equal("hooks.receiver.test", stored.Host);
        Assert.Null(stored.CodeHash);
        // Adding sends nothing: only a challenge calls the address.
        Assert.Empty(env.Receiver.Requests);

        var second = await AddedAsync(owner.Client, UrlFor("second"));
        await AddedAsync(other.Client, UrlFor("hook"));

        var listed = JsonDocument.Parse(await owner.Client.GetStringAsync("/callbacks")).RootElement.EnumerateArray().ToList();
        Assert.Equal([id, second], listed.Select(e => e.GetProperty("id").GetGuid()));
        Assert.All(listed, e =>
        {
            Assert.Equal("pending", e.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, e.GetProperty("provedAt").ValueKind);
            Assert.True(e.TryGetProperty("createdAt", out _));
            Assert.Equal(5, e.EnumerateObject().Count());
        });

        using var removed = await RemoveCallbackAsync(owner.Client, id);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var afterRemove = JsonDocument.Parse(await owner.Client.GetStringAsync("/callbacks")).RootElement.EnumerateArray();
        Assert.Equal([second], afterRemove.Select(e => e.GetProperty("id").GetGuid()));

        // The row stays, marked removed, for the records and the limits.
        var kept = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.Removed, kept.Status);
        Assert.NotNull(kept.RemovedAt);

        // A removed address is 404 on every route; the same address may be added again.
        await AssertEmptyAsync(await RemoveCallbackAsync(owner.Client, id), HttpStatusCode.NotFound);
        await AssertEmptyAsync(await ChallengeAsync(owner.Client, id), HttpStatusCode.NotFound);
        await AssertEmptyAsync(await ProveAsync(owner.Client, id, "00"), HttpStatusCode.NotFound);
        Assert.NotEqual(id, await AddedAsync(owner.Client, "https://hooks.receiver.test/in/events?x=1"));
    }

    [Fact]
    public async Task T17_17_AnotherParticipantsAddress_OrAnUnknownOne_Is404WithNoBody_OnEveryRoute()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var other = await RegisterAsync(env.Host, "other");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));

        foreach (var target in new[] { id, Guid.NewGuid() })
        {
            await AssertEmptyAsync(await ChallengeAsync(other.Client, target), HttpStatusCode.NotFound);
            await AssertEmptyAsync(await ProveAsync(other.Client, target, "00"), HttpStatusCode.NotFound);
            await AssertEmptyAsync(await RemoveCallbackAsync(other.Client, target), HttpStatusCode.NotFound);
        }

        Assert.Equal("[]", await other.Client.GetStringAsync("/callbacks"));
        var stored = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.Pending, stored.Status);
        Assert.Equal(0, stored.Challenges);
        Assert.Empty(env.Receiver.Requests);
    }

    [Fact]
    public async Task T17_17_TheSameAddress_AndASixth_AreRefusedBeforeAnyLookup()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        await AddedAsync(owner.Client, "https://dup.receiver.test/hook");
        Assert.Equal(1, env.Resolver.LookupsOf("dup.receiver.test"));

        await AssertErrorAsync(await AddAsync(owner.Client, "https://dup.receiver.test/hook"), HttpStatusCode.Conflict, CallbackEndpoints.AlreadyAdded);
        Assert.Equal(1, env.Resolver.LookupsOf("dup.receiver.test"));

        for (var i = 2; i <= CallbackAddress.MostPerParticipant; i++)
            await AddedAsync(owner.Client, UrlFor($"hook{i}"));
        await AssertErrorAsync(await AddAsync(owner.Client, "https://sixth.receiver.test/hook"), HttpStatusCode.Conflict, CallbackEndpoints.TooMany);
        Assert.Equal(0, env.Resolver.LookupsOf("sixth.receiver.test"));
    }

    [Fact]
    public async Task T17_17_MoreThanTenAddsInAnHour_Are429_RemovedOnesCounted_AndLookNothingUp()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        for (var i = 0; i < CallbackAddress.AddsPerParticipant; i++)
        {
            var id = await AddedAsync(owner.Client, UrlFor($"churn{i}"));
            using var removed = await RemoveCallbackAsync(owner.Client, id);
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        }

        using var refused = await AddAsync(owner.Client, "https://eleventh.receiver.test/hook");

        await AssertRateLimitedAsync(refused);
        var wait = int.Parse(Assert.Single(refused.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(wait, 1, 3600);
        Assert.Equal(0, env.Resolver.LookupsOf("eleventh.receiver.test"));
        Assert.Equal(
            CallbackAddress.AddsPerParticipant,
            await ReadAsync(_factory, db => db.CallbackAddresses.CountAsync(c => c.OwnerSub == owner.Sub)));

        // An hour on, the window has moved: the adds made then no longer count.
        await ReadAsync(_factory, db => db.CallbackChallengeWindows.Where(w => w.OwnerSub == owner.Sub)
            .ExecuteUpdateAsync(x => x.SetProperty(w => w.AddWindowStart, DateTimeOffset.UtcNow.AddMinutes(-61))));
        await AddedAsync(owner.Client, "https://eleventh.receiver.test/hook");
    }

    [Fact]
    public async Task T17_17_AddsTheLookupRefuses_CountToo_TheEleventhIs429_WithNoLookup()
    {
        // Re-check S2: random names under someone else's domain, none resolving, cost one lookup
        // each and then no more.
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        for (var i = 0; i < CallbackAddress.AddsPerParticipant; i++)
        {
            using var refused = await AddAsync(owner.Client, $"https://n{i}.victim.example/hook");
            await AssertErrorAsync(refused, HttpStatusCode.BadRequest, AddressRule.CannotBeUsed);
            Assert.Equal(1, env.Resolver.LookupsOf($"n{i}.victim.example"));
        }

        using var eleventh = await AddAsync(owner.Client, "https://n10.victim.example/hook");

        await AssertRateLimitedAsync(eleventh);
        Assert.InRange(RetryAfterSeconds(eleventh), 1, 3600);
        Assert.Equal(0, env.Resolver.LookupsOf("n10.victim.example"));
        Assert.Equal(CallbackAddress.AddsPerParticipant, (await WindowAsync(_factory, owner.Sub))!.Adds);
        Assert.Equal(0, await ReadAsync(_factory, db => db.CallbackAddresses.CountAsync(c => c.OwnerSub == owner.Sub)));
    }

    [Fact]
    public async Task T17_18_ACodeLongerThan64_IsWrong_AndABodyOver4096Bytes_Is413()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));
        await ChallengedAsync(owner.Client, id);
        var code = CodeSentTo(env.Receiver, id);

        await AssertErrorAsync(
            await ProveAsync(owner.Client, id, code + new string('0', CallbackAddress.MaxCodeLength)),
            (HttpStatusCode)422,
            CallbackEndpoints.WrongCode);

        var big = new string('a', CallbackEndpoints.MaxBodyBytes);
        using (var prove = await owner.Client.PostAsJsonAsync($"/callbacks/{id}/prove", new { code = big }))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, prove.StatusCode);
        using (var add = await owner.Client.PostAsJsonAsync("/callbacks", new { url = UrlFor(big) }))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, add.StatusCode);

        // The right code still proves it: the long one counted one try of five.
        using var proved = await ProveAsync(owner.Client, id, code);
        Assert.Equal(HttpStatusCode.OK, proved.StatusCode);
    }

    [Fact]
    public async Task T17_17_ASuspendedParticipant_CannotAddChallengeOrProve()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));
        await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == owner.Sub)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.IsActive, false)));

        // T24 (task document 3.2): the 401 says why, and here no reason is stored.
        foreach (var refused in new[]
        {
            await AddAsync(owner.Client, UrlFor("another")),
            await ChallengeAsync(owner.Client, id),
            await ProveAsync(owner.Client, id, "00"),
        })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Equal(SuspensionTestSupport.Body(null), await refused.Content.ReadAsStringAsync());
        }
        Assert.Empty(env.Receiver.Requests);
        Assert.Equal(0, (await AddressAsync(_factory, id)).Challenges);
    }

    [Fact]
    public async Task T17_17_TheSameAddressTwice_AndASixth_Are409()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var first = await AddedAsync(owner.Client, UrlFor("hook"));

        await AssertErrorAsync(await AddAsync(owner.Client, UrlFor("hook")), HttpStatusCode.Conflict, CallbackEndpoints.AlreadyAdded);
        await AssertErrorAsync(await AddAsync(owner.Client, "https://RECEIVER.test:443/hook"), HttpStatusCode.Conflict, CallbackEndpoints.AlreadyAdded);

        for (var i = 2; i <= CallbackAddress.MostPerParticipant; i++)
            await AddedAsync(owner.Client, UrlFor($"hook{i}"));
        await AssertErrorAsync(
            await AddAsync(owner.Client, UrlFor("sixth")),
            HttpStatusCode.Conflict,
            "You already have 5 callback addresses. Remove one first.");

        // A removed address no longer counts.
        using var removed = await RemoveCallbackAsync(owner.Client, first);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await AddedAsync(owner.Client, UrlFor("sixth"));
        await AssertErrorAsync(await AddAsync(owner.Client, UrlFor("seventh")), HttpStatusCode.Conflict, CallbackEndpoints.TooMany);

        Assert.Equal(6, await ReadAsync(_factory, db => db.CallbackAddresses.CountAsync(c => c.OwnerSub == owner.Sub)));
    }

    [Fact]
    public async Task T17_17_AnAddressRefusedByTheRule_Is400_WithOneSentenceForEveryRefusalButTheForm()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        env.Resolver.Set("private.receiver.test", IPAddress.Parse("10.0.0.5"));
        env.Resolver.Set("metadata.receiver.test", IPAddress.Parse("169.254.169.254"));

        foreach (var url in new[] { "http://receiver.test/hook", "https://127.0.0.1/hook", "https://receiver.test:8443/hook", "https://intranet/hook" })
            await AssertErrorAsync(await AddAsync(owner.Client, url), HttpStatusCode.BadRequest, AddressRule.BadForm);
        await AssertErrorAsync(await AddAsync(owner.Client, null), HttpStatusCode.BadRequest, AddressRule.BadForm);
        using (var empty = await owner.Client.PostAsync("/callbacks", new StringContent("{}", Encoding.UTF8, "application/json")))
            await AssertErrorAsync(empty, HttpStatusCode.BadRequest, AddressRule.BadForm);

        foreach (var url in new[]
                 {
                     "https://private.receiver.test/hook",
                     "https://metadata.receiver.test/hook",
                     "https://does-not-resolve.example/hook",
                     "https://hooks.dealoware.com/hook",
                     "https://name.localhost/hook"
                 })
        {
            await AssertErrorAsync(await AddAsync(owner.Client, url), HttpStatusCode.BadRequest, AddressRule.CannotBeUsed);
        }

        Assert.Equal(0, await ReadAsync(_factory, db => db.CallbackAddresses.CountAsync(c => c.OwnerSub == owner.Sub)));
    }

    [Fact]
    public async Task T17_18_TheChallenge_SendsOneSignedMessage_AndTheCodeSentProves()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));

        var before = DateTimeOffset.UtcNow;
        using var challenged = await ChallengeAsync(owner.Client, id);
        var answer = JsonDocument.Parse(await challenged.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.OK, challenged.StatusCode);
        Assert.Equal(id, answer.GetProperty("id").GetGuid());
        Assert.True(answer.TryGetProperty("challengeSentAt", out _));

        var request = Assert.Single(env.Receiver.Requests);
        Assert.Equal("/hook", request.Path);
        var message = JsonDocument.Parse(request.Body).RootElement;
        Assert.Equal(
            ["kind", "id", "time", "formatVersion", "callbackId", "recipient", "code"],
            message.EnumerateObject().Select(p => p.Name));
        Assert.Equal("dealoware.challenge", message.GetProperty("kind").GetString());
        Assert.Equal(1, message.GetProperty("formatVersion").GetInt32());
        Assert.Equal(id, message.GetProperty("callbackId").GetGuid());
        Assert.Equal(owner.Sub, message.GetProperty("recipient").GetString());
        var code = message.GetProperty("code").GetString()!;
        Assert.Matches("^[0-9a-f]{32}$", code);

        // The headers, and the signature over the exact bytes sent.
        Assert.Equal(message.GetProperty("id").GetGuid().ToString("D"), request.Headers[EventHeaders.MessageId]);
        Assert.Equal(TestEventSigningKey.KeyId, request.Headers[EventHeaders.KeyId]);
        var signer = env.Host.Services.GetRequiredService<EventSigner>();
        Assert.True(EventSigner.Verify(Encoding.UTF8.GetBytes(request.Body), request.Headers[EventHeaders.Signature], signer.Keys.Published[0].PublicKey));

        // Only the hash is kept, for one hour.
        var stored = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.HashOf(code), stored.CodeHash);
        Assert.InRange(stored.CodeExpiresAt!.Value, before.AddHours(1).AddSeconds(-5), DateTimeOffset.UtcNow.AddHours(1).AddSeconds(5));
        Assert.Equal(1, stored.Challenges);

        using var proved = await ProveAsync(owner.Client, id, code);
        var provedBody = JsonDocument.Parse(await proved.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.OK, proved.StatusCode);
        Assert.Equal(id, provedBody.GetProperty("id").GetGuid());
        Assert.Equal(UrlFor("hook"), provedBody.GetProperty("url").GetString());
        Assert.Equal("proved", provedBody.GetProperty("status").GetString());
        Assert.True(provedBody.TryGetProperty("provedAt", out _));

        var after = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.Proved, after.Status);
        Assert.NotNull(after.ProvedAt);
        Assert.Null(after.CodeHash);
        var listed = Assert.Single(JsonDocument.Parse(await owner.Client.GetStringAsync("/callbacks")).RootElement.EnumerateArray());
        Assert.Equal("proved", listed.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, listed.GetProperty("provedAt").ValueKind);

        // Proved again: 200, nothing changes.
        using var again = await ProveAsync(owner.Client, id, "wrong");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(after.ProvedAt, (await AddressAsync(_factory, id)).ProvedAt);
    }

    [Fact]
    public async Task T17_18_AChallengeOnAProvedAddress_Is409_NothingSentOrCounted()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await ProvedAsync(env, owner.Client, UrlFor("hook"));
        var sent = env.Receiver.Requests.Count;
        var window = (await WindowAsync(_factory, owner.Sub))!.Challenges;

        await AssertErrorAsync(await ChallengeAsync(owner.Client, id), HttpStatusCode.Conflict, CallbackEndpoints.AlreadyProved);

        Assert.Equal(sent, env.Receiver.Requests.Count);
        Assert.Equal(1, (await AddressAsync(_factory, id)).Challenges);
        Assert.Equal(window, (await WindowAsync(_factory, owner.Sub))!.Challenges);
    }

    [Fact]
    public async Task T17_18_AWrongCode_AReplacedCode_AndAnExpiredCode_DoNotProve()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));

        // No challenge yet, or no code sent.
        await AssertErrorAsync(await ProveAsync(owner.Client, id, CallbackAddress.NewCode()), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        await ChallengedAsync(owner.Client, id);
        var first = CodeSentTo(env.Receiver, id);
        await AssertErrorAsync(await ProveAsync(owner.Client, id, null), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        await AssertErrorAsync(await ProveAsync(owner.Client, id, CallbackAddress.NewCode()), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        await AssertErrorAsync(await ProveAsync(owner.Client, id, first.ToUpperInvariant() + "0"), (HttpStatusCode)422, CallbackEndpoints.WrongCode);

        // A new challenge replaces the code.
        await ChallengedAsync(owner.Client, id);
        var second = CodeSentTo(env.Receiver, id);
        Assert.NotEqual(first, second);
        Assert.Equal(0, (await AddressAsync(_factory, id)).WrongCodes);
        await AssertErrorAsync(await ProveAsync(owner.Client, id, first), (HttpStatusCode)422, CallbackEndpoints.WrongCode);

        // An expired code.
        await ReadAsync(_factory, db => db.CallbackAddresses.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CodeExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1))));
        await AssertErrorAsync(await ProveAsync(owner.Client, id, second), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        Assert.Equal(CallbackAddress.Pending, (await AddressAsync(_factory, id)).Status);

        // A third challenge, and its code proves.
        await ChallengedAsync(owner.Client, id);
        using var proved = await ProveAsync(owner.Client, id, CodeSentTo(env.Receiver, id));
        Assert.Equal(HttpStatusCode.OK, proved.StatusCode);
    }

    [Fact]
    public async Task T17_18_FiveWrongCodes_VoidTheCode_UntilANewChallenge()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));
        await ChallengedAsync(owner.Client, id);
        var code = CodeSentTo(env.Receiver, id);

        for (var i = 0; i < CallbackAddress.MostWrongCodes; i++)
            await AssertErrorAsync(await ProveAsync(owner.Client, id, CallbackAddress.NewCode()), (HttpStatusCode)422, CallbackEndpoints.WrongCode);

        await AssertErrorAsync(await ProveAsync(owner.Client, id, code), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        var stored = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.MostWrongCodes, stored.WrongCodes);
        Assert.Equal(CallbackAddress.Pending, stored.Status);

        await ChallengedAsync(owner.Client, id);
        using var proved = await ProveAsync(owner.Client, id, CodeSentTo(env.Receiver, id));
        Assert.Equal(HttpStatusCode.OK, proved.StatusCode);
    }

    [Fact]
    public async Task T17_18_AtChallengeTime_TheRuleRefuses_WithTheAddsSentence_AndTheTryIsCounted()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        env.Resolver.Set("moving.example", IPAddress.Loopback);
        var id = await AddedAsync(owner.Client, "https://moving.example/hook");

        // The name now resolves to a refused address.
        env.Resolver.Set("moving.example", IPAddress.Parse("169.254.169.254"));
        await AssertErrorAsync(await ChallengeAsync(owner.Client, id), (HttpStatusCode)422, AddressRule.CannotBeUsed);

        // The name no longer resolves: the same sentence.
        env.Resolver.Forget("moving.example");
        await AssertErrorAsync(await ChallengeAsync(owner.Client, id), (HttpStatusCode)422, AddressRule.CannotBeUsed);

        Assert.Empty(env.Receiver.Requests);
        var stored = await AddressAsync(_factory, id);
        Assert.Equal(CallbackAddress.Pending, stored.Status);
        Assert.Equal(2, stored.Challenges);
        Assert.Equal(2, (await WindowAsync(_factory, owner.Sub))!.Challenges);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(404)]
    [InlineData(302)]
    public async Task T17_18_AnAddressThatDoesNotAcceptTheChallenge_Is422_AndCounted(int status)
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var id = await AddedAsync(owner.Client, UrlFor("hook"));
        env.Receiver.Answer = _ => new ReceiverAnswer.Status(status, new Dictionary<string, string> { ["Location"] = UrlFor("elsewhere") });

        await AssertErrorAsync(await ChallengeAsync(owner.Client, id), (HttpStatusCode)422, CallbackEndpoints.NotAccepted);

        Assert.Single(env.Receiver.Requests);
        var stored = await AddressAsync(_factory, id);
        Assert.Equal(1, stored.Challenges);
        Assert.Equal(CallbackAddress.Pending, stored.Status);
    }

    [Fact]
    public async Task T17_18_ThePlainCode_IsInNoTableAndNoLog_AndTheLogHoldsTheHostOnly()
    {
        await using var env = CallbackEnvironment.Start(_factory);
        var owner = await RegisterAsync(env.Host, "owner");
        var path = "secret-path-" + TestIds.Letters();
        var id = await AddedAsync(owner.Client, UrlFor(path));
        _factory.LogCollector.Clear();

        await ChallengedAsync(owner.Client, id);
        var code = CodeSentTo(env.Receiver, id);
        await AssertErrorAsync(await ProveAsync(owner.Client, id, code + "0"), (HttpStatusCode)422, CallbackEndpoints.WrongCode);
        using (var proved = await ProveAsync(owner.Client, id, code))
            Assert.Equal(HttpStatusCode.OK, proved.StatusCode);

        Assert.Empty(await TablesHoldingAsync(_factory, code));
        var lines = _factory.LogCollector.Lines;
        Assert.DoesNotContain(lines, l => l.Contains(code, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.Contains(path, StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains(id.ToString(), StringComparison.Ordinal) && l.Contains(TestReceiver.Name, StringComparison.Ordinal));
    }

    /// <summary>The tables (of the engine's model) with a text value holding <paramref name="text"/>.</summary>
    private static Task<List<string>> TablesHoldingAsync(WebApplicationFactory<Program> host, string text)
        => ReadAsync(host, async db =>
        {
            var found = new List<string>();
            var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct().ToList();
            await db.Database.OpenConnectionAsync();
            try
            {
                foreach (var table in tables)
                {
                    await using var command = db.Database.GetDbConnection().CreateCommand();
                    command.CommandText = $"SELECT * FROM \"{table}\"";
                    await using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        for (var i = 0; i < reader.FieldCount; i++)
                        {
                            if (!reader.IsDBNull(i) && reader.GetValue(i) is string value
                                                    && value.Contains(text, StringComparison.OrdinalIgnoreCase))
                            {
                                found.Add(table);
                            }
                        }
                    }
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }

            Assert.Contains(CallbackAddress.TableName, tables);
            Assert.Contains("EventDeliveries", tables);
            return found.Distinct().ToList();
        });
}

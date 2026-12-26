using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Domain.Speed;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.SpeedTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-03 to T24-08 (E6.7, ADM-2, task document 3.2): what a suspended person gets on every caller
/// path. Their own credential, when it works and only the suspension stops it, is answered 401 with
/// the reason; their assistant's with no reason; any other credential with today's empty 401. Two
/// hosts on one database are two copies of the engine. Runs on both databases; in CI's PostgreSQL
/// list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionCallerTests
{
    private const string Route = "/callbacks";

    private static StringContent JsonBody(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage> TokenCallAsync(SpeedWebApplicationFactory host, string apiKey)
    {
        using var client = host.ClientFrom();
        return await client.PostAsJsonAsync("/auth/token", new { apiKey });
    }

    /// <summary>The participant not active with no reason stored, as one deactivated before T24.</summary>
    private static Task DeactivatedBeforeAsync(SpeedWebApplicationFactory host, string sub)
        => host.ReadAsync(db => db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false)));

    // ---- T24-03: the exact answers -------------------------------------------------------------

    [Theory]
    [InlineData(Reason)]
    [InlineData(OddReason)]
    [InlineData(null)]
    public async Task T24_03_AKey_AToken_ATokenRequest_AndAPass_EachGet401_WithTheExactBody(string? reason)
    {
        await using var host = new PlatformTestHost();
        var person = await PlatformPartyAsync(host);
        var token = await TokenAsync(host, person.ApiKey);
        var pass = await IssuePassAsync(host, person.Sub, NewSession());
        using var bearer = Bearer(host, token);
        Assert.Equal(HttpStatusCode.OK, (await person.Client.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithPassAsync(host, pass, HttpMethod.Get, Route)).StatusCode);

        if (reason is null)
        {
            await DeactivatedBeforeAsync(host, person.Sub);
            host.CallerCheck.DropParticipant((await RowAsync(host, person.Sub)).Id);
        }
        else
        {
            await SuspendAsync(host, person.Sub, reason);
        }

        // A read and a change; the same body whatever the call was.
        foreach (var client in new[] { person.Client, bearer })
        {
            await AssertSuspendedAsync(client.GetAsync(Route), reason);
            await AssertSuspendedAsync(client.PostAsync("/artifacts", JsonBody(new { })), reason);
            // The routes that always check the credential in full.
            await AssertSuspendedAsync(client.PostAsync("/auth/rotate-key", null), reason);
        }

        await AssertSuspendedAsync(TokenCallAsync(host, person.ApiKey), reason);
        await AssertSuspendedAsync(WithPassAsync(host, pass, HttpMethod.Get, Route), reason);
        await AssertSuspendedAsync(WithPassAsync(host, pass, HttpMethod.Post, "/artifacts", new { }), reason);
    }

    // ---- T24-04: the empty 401 -----------------------------------------------------------------

    [Fact]
    public async Task T24_04_AWrongRevokedOrExpiredCredential_OfASuspendedPerson_GetsTheEmpty401()
    {
        await using var host = new PlatformTestHost();
        var person = await PlatformPartyAsync(host);
        var id = (await RowAsync(host, person.Sub)).Id;
        var token = await TokenAsync(host, person.ApiKey);
        var keyId = await host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == id).Select(k => k.Id).SingleAsync());

        // A second bot, its key revoked; a token from that key; a token revoked by its ID.
        var gone = await CreateBotAsync(host, person.Sub, name: "Gone");
        var tokenOfGone = await TokenAsync(host, gone.ApiKey);
        var goneKeyId = await host.ReadAsync(db => db.ApiKeyCredentials.Where(k => k.ParticipantId == id && k.Id != keyId).Select(k => k.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.OK, (await SignedAsync(host, HttpMethod.Post, $"/platform/bots/{gone.BotId}/cancel")).StatusCode);
        var revokedToken = await TokenAsync(host, person.ApiKey);
        using (var bearer = Bearer(host, revokedToken))
        using (var revoke = await bearer.PostAsJsonAsync("/auth/revoke", new { tokenJti = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(revokedToken).Id }))
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        var pass = await IssuePassAsync(host, person.Sub, NewSession());
        var ended = NewSession();
        var endedPass = await IssuePassAsync(host, person.Sub, ended);
        using (var end = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session = ended }))
            Assert.True(end.IsSuccessStatusCode, $"{(int)end.StatusCode}");

        await SuspendAsync(host, person.Sub);
        using var ok = Bearer(host, token);
        await AssertSuspendedAsync(ok.GetAsync(Route));

        foreach (var credential in new[]
                 {
                     $"ApiKey {person.ApiKey}x",
                     $"Bearer {person.ApiKey}x",
                     $"ApiKey {gone.ApiKey}",
                     $"Bearer {tokenOfGone}",
                     $"Bearer {TokenWith(host, person.Sub, goneKeyId, DateTimeOffset.UtcNow.AddMinutes(30))}",
                     $"Bearer {revokedToken}",
                     $"Bearer {TokenWith(host, person.Sub, keyId, DateTimeOffset.UtcNow.AddMinutes(-5))}",
                     $"Bearer {token[..^4]}AAAA",
                     "Bearer not-a-token",
                 })
        {
            using var client = host.ClientFrom();
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", credential);
            await AssertEmpty401Async(client.GetAsync(Route));
        }

        using (var none = host.ClientFrom())
            await AssertEmpty401Async(none.GetAsync(Route));
        foreach (var key in new[] { person.ApiKey + "x", gone.ApiKey, "nothing" })
            await AssertEmpty401Async(TokenCallAsync(host, key));

        // A pass whose session ended; one past its life; one with no signature of the Platform.
        await AssertEmpty401Async(WithPassAsync(host, endedPass, HttpMethod.Get, Route));
        using (var unsigned = Bearer(host, pass))
            await AssertEmpty401Async(unsigned.GetAsync(Route));
        host.Clock.Move(TimeSpan.FromMinutes(6));
        await AssertEmpty401Async(WithPassAsync(host, pass, HttpMethod.Get, Route));
    }

    [Fact]
    public async Task T24_04_ADeletedParticipant_GetsTheEmpty401_SuspendedOrNot()
    {
        await using var host = new PlatformTestHost();
        foreach (var suspended in new[] { false, true })
        {
            var person = await PlatformPartyAsync(host);
            var token = await TokenAsync(host, person.ApiKey);
            var pass = await IssuePassAsync(host, person.Sub, NewSession());
            if (suspended)
                await SuspendAsync(host, person.Sub);
            DateTimeOffset? now = DateTimeOffset.UtcNow;
            await host.ReadAsync(db => db.Participants.Where(p => p.Sub == person.Sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.DeletedAt, now)));
            host.CallerCheck.DropParticipant((await RowAsync(host, person.Sub)).Id);

            await AssertEmpty401Async(person.Client.GetAsync(Route));
            using (var bearer = Bearer(host, token))
                await AssertEmpty401Async(bearer.GetAsync(Route));
            await AssertEmpty401Async(TokenCallAsync(host, person.ApiKey));
            await AssertEmpty401Async(WithPassAsync(host, pass, HttpMethod.Get, Route));
        }
    }

    // ---- T24-05: the assistant's credentials ---------------------------------------------------

    [Fact]
    public async Task T24_05_TheAssistantKey_AndItsToken_GetTheErrorWithNoReason_NoToolRuns_AndNoCounterMoves()
    {
        await using var host = new PlatformTestHost();
        var owner = await PartyAsync(host, "owner");
        var buyer = await PartyAsync(host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        var offer = await ListingTestHarness.CreatedIdAsync(ListingTestHarness.PlaceAsync(owner.Client, negotiation, 100m));
        var token = await TokenAsync(host, buyer.AssistantKey);

        // Before: the doorway answers, and its counters move.
        await ReadOkAsync(buyer.Assistant, "get_negotiation", new { negotiationId = negotiation });
        var counters = await DoorwayCountersAsync(host);
        Assert.NotEqual("[]", counters);

        await SuspendAsync(host, buyer.Sub);
        var state = await ListingTestHarness.ReadAsync(host, db => db.Offers.AsNoTracking().Where(o => o.NegotiationId == negotiation).Select(o => new { o.Id, o.Status, o.Version }).ToListAsync());
        using var bearer = Bearer(host, token);
        foreach (var client in new[] { buyer.Assistant, bearer })
        {
            await AssertSuspendedAsync(client.GetAsync("/assistant/capabilities"), reason: null);
            foreach (var (tool, parameters) in new (string, object)[]
                     {
                         ("get_negotiation", new { negotiationId = negotiation }),
                         ("accept_offer", new { offerId = offer }),
                         ("decline_offer", new { offerId = offer }),
                         ("close_negotiation", new { negotiationId = negotiation }),
                         ("list_artifacts", new { }),
                     })
                await AssertSuspendedAsync(InvokeAsync(client, tool, parameters), reason: null);

            // Off the doorway too, where an assistant key is refused anyway.
            await AssertSuspendedAsync(client.GetAsync(Route), reason: null);
        }

        await AssertSuspendedAsync(TokenCallAsync(host, buyer.AssistantKey), reason: null);

        Assert.Equal(counters, await DoorwayCountersAsync(host));
        Assert.Equal(state, await ListingTestHarness.ReadAsync(host, db => db.Offers.AsNoTracking().Where(o => o.NegotiationId == negotiation).Select(o => new { o.Id, o.Status, o.Version }).ToListAsync()));
        Assert.Empty(await ListingTestHarness.ReadAsync(host, db => db.WaitingAccepts.AsNoTracking().Where(w => w.OfferId == offer).ToListAsync()));

        // The person's own full key gets the reason, on the doorway as anywhere.
        await AssertSuspendedAsync(buyer.Client.GetAsync("/assistant/capabilities"));
        await AssertSuspendedAsync(buyer.Client.GetAsync(Route));
    }

    private static Task<string> DoorwayCountersAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(async db =>
        {
            var kinds = SpeedWindow.DoorwayKinds.ToArray();
            var rows = await db.SpeedWindows.AsNoTracking().Where(w => kinds.Contains(w.Kind)).ToListAsync();
            return JsonSerializer.Serialize(rows.Select(w => $"{w.Kind} {w.Subject} {w.WindowStartedAt:O} {w.Count}").Order(StringComparer.Ordinal));
        });

    // ---- T24-06: every signed-in route ---------------------------------------------------------

    /// <summary>The routes that no participant signs in to; every other route of the engine is walked.</summary>
    private static readonly string[] NotSignedIn =
    [
        "GET /events/keys",
        "GET /health",
        "GET /health/ready",
        "POST /auth/register",
        "POST /auth/token",
    ];

    [Fact]
    public async Task T24_06_EverySignedInRoute_TakenFromTheRouteList_Answers401_AndChangesNothing()
    {
        await using var host = new PlatformTestHost();
        var person = await PlatformPartyAsync(host);
        await ListingTestHarness.CreateIdAsync(person.Client);
        var token = await TokenAsync(host, person.ApiKey);
        var pass = await IssuePassAsync(host, person.Sub, NewSession());
        await SuspendAsync(host, person.Sub);
        var before = await RowCountsAsync(host);

        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var walked = new List<string>();
        var outside = new List<string>();
        var failures = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var pattern = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
            // The console has its own session, and the Platform signs its own calls (T24-08).
            if (pattern.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) || pattern.StartsWith("/platform/", StringComparison.Ordinal))
                continue;
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
            {
                var name = $"{method} {pattern}";
                if (NotSignedIn.Contains(name))
                {
                    outside.Add(name);
                    continue;
                }

                walked.Add(name);
                var path = PathOf(endpoint.RoutePattern);
                foreach (var way in new[] { "key", "token", "pass" })
                {
                    using var response = await SendAsync(way, new HttpMethod(method), path);
                    var text = await response.Content.ReadAsStringAsync();
                    if (response.StatusCode != HttpStatusCode.Unauthorized || text != Body())
                        failures.Add($"{name} with a {way}: {(int)response.StatusCode} {text[..Math.Min(text.Length, 120)]}");
                }
            }
        }

        Assert.True(failures.Count == 0, "Not refused to a suspended person:\n" + string.Join("\n", failures));
        Assert.Equal(NotSignedIn, outside.Order(StringComparer.Ordinal));
        foreach (var named in new[] { "POST /artifacts", "POST /negotiations", "POST /offers/{id:guid}/accept", "GET /profile", "POST /assistant/invoke", "POST /waiting-accepts/{id:guid}/approve", "POST /callbacks" })
            Assert.Contains(named, walked);
        Assert.True(walked.Count >= 50, $"{walked.Count} routes walked");
        Assert.Equal(before, await RowCountsAsync(host));

        async Task<HttpResponseMessage> SendAsync(string way, HttpMethod method, string path)
        {
            var body = method == HttpMethod.Post || method == HttpMethod.Put || method == HttpMethod.Patch ? new { } : null;
            if (way == "pass")
                return await WithPassAsync(host, pass, method, path, body);
            using var client = way == "key" ? KeyClient(host, person.ApiKey) : Bearer(host, token);
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
                request.Content = JsonBody(body);
            return await client.SendAsync(request);
        }
    }

    /// <summary>
    /// The rows of every table, and the participants', listings' and keys' versions of change; not the
    /// speed counters, and not the Platform's own record of its signed calls, which a refused call
    /// writes too.
    /// </summary>
    private static Task<string> RowCountsAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(async db =>
        {
            var lines = new List<string>();
            foreach (var table in db.Model.GetEntityTypes().Select(t => t.GetTableName()).Where(t => t is not null).Distinct().Order(StringComparer.Ordinal))
            {
                if (table == SpeedWindow.TableName || table!.StartsWith("PlatformNonce", StringComparison.Ordinal))
                    continue;
                var count = (await db.Database.SqlQueryRaw<long>($"SELECT COUNT(*) AS \"Value\" FROM \"{table}\"").ToListAsync()).Single();
                lines.Add($"{table} {count}");
            }

            lines.Add($"participants {await db.Participants.SumAsync(p => (long)p.Version)}");
            lines.Add($"listings {await db.Artifacts.SumAsync(a => (long)a.Version)}");
            lines.Add($"keys revoked {await db.ApiKeyCredentials.CountAsync(k => k.RevokedAt != null)}");
            return string.Join('\n', lines);
        });

    private static string PathOf(RoutePattern pattern)
        => "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart => Guid.NewGuid().ToString("D"),
            _ => "x"
        }))));

    // ---- T24-07: two copies --------------------------------------------------------------------

    [Fact]
    public async Task T24_07_OnTwoCopies_RefusedAtOnceOnOne_WithinTheKeptTimeOnTheOther_AndAReinstatementActsOnTheNextCall()
    {
        await using var first = new SpeedWebApplicationFactory();
        await using var second = new SpeedWebApplicationFactory(first);
        var person = await RegisterAsync(first);
        var token = await TokenAsync(first, person.ApiKey);
        using var keyOnSecond = second.ClientFrom();
        keyOnSecond.DefaultRequestHeaders.Add("Authorization", $"ApiKey {person.ApiKey}");
        using var tokenOnFirst = Bearer(first, token);
        using var tokenOnSecond = Bearer(second, token);
        foreach (var client in new[] { person.Client, tokenOnFirst, keyOnSecond, tokenOnSecond })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Route)).StatusCode);

        // The operator suspends on the first copy.
        await ConsoleAsync(first, person.Id, active: false);
        await AssertSuspendedAsync(person.Client.GetAsync(Route));
        await AssertSuspendedAsync(tokenOnFirst.GetAsync(Route));

        // The other copy serves the checks it kept for at most 50 seconds; the routes that check in
        // full refuse at once there too.
        Assert.Equal(HttpStatusCode.OK, (await keyOnSecond.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await tokenOnSecond.GetAsync(Route)).StatusCode);
        await AssertSuspendedAsync(keyOnSecond.PostAsync("/auth/rotate-key", null));
        second.Clock.Move(CallerCheck.Keep);
        await AssertSuspendedAsync(keyOnSecond.GetAsync(Route));
        await AssertSuspendedAsync(tokenOnSecond.GetAsync(Route));

        // A refused check is never kept: after the reinstatement on the first copy, the next call on
        // either is served, with no clock moved.
        await ConsoleAsync(first, person.Id, active: true, "Looked into, in order.");
        foreach (var client in new[] { keyOnSecond, tokenOnSecond, person.Client, tokenOnFirst })
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Route)).StatusCode);
        await TokenAsync(second, person.ApiKey);
    }

    // ---- T24-08: the Platform ------------------------------------------------------------------

    [Theory]
    [InlineData(OddReason)]
    [InlineData(null)]
    public async Task T24_08_APassForASuspendedPerson_IsThe409AsBuilt_WithTheReason(string? reason)
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        if (reason is null)
            await DeactivatedBeforeAsync(host, sub);
        else
            await SuspendAsync(host, sub, reason);

        using (var refused = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = sub, session = NewSession() }))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("application/json", refused.Content.Headers.ContentType?.MediaType);
            Assert.Equal(Body("The participant is not active.", reason), await refused.Content.ReadAsStringAsync());
        }

        Assert.Empty(await host.ReadAsync(db => db.PlatformPasses.AsNoTracking().Where(p => db.Participants.Any(q => q.Id == p.ParticipantId && q.Sub == sub)).ToListAsync()));

        if (reason is not null)
        {
            await ReinstateAsync(host, sub);
            await IssuePassAsync(host, sub, NewSession());
        }
    }

    [Fact]
    public async Task T24_08_ThePlatformsOtherPowers_OverASuspendedPerson_AreAsBuilt_AndNoOtherAnswerHoldsTheReason()
    {
        await using var host = new PlatformTestHost();
        var platformRef = NewRef();
        var (sub, id) = await CreateParticipantAsync(host, platformRef);
        var bot = await CreateBotAsync(host, sub);
        var other = await CreateBotAsync(host, sub, name: "Other");
        var session = NewSession();
        await IssuePassAsync(host, sub, session);
        await SuspendAsync(host, sub);

        async Task<JsonElement> CallAsync(HttpMethod method, string path, object? body, HttpStatusCode expected)
        {
            using var response = await SignedAsync(host, method, path, body);
            var answer = await JsonOf(response, expected);
            Assert.DoesNotContain("reason", answer.ValueKind == JsonValueKind.Undefined ? string.Empty : answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
            return answer;
        }

        // No new bot; the contact email can be set; a key replaced, which still cannot sign in; a bot
        // cancelled; a session ended.
        var refused = await CallAsync(HttpMethod.Post, $"/platform/participants/{sub}/bots", new { platformRef = NewRef("bot"), name = "New", scope = "full" }, HttpStatusCode.Conflict);
        Assert.Equal(["error"], refused.EnumerateObject().Select(p => p.Name).ToArray());
        var email = NewEmail();
        await CallAsync(HttpMethod.Put, $"/platform/participants/{sub}/contact", new { contactEmail = email }, HttpStatusCode.OK);
        Assert.Equal(email, (await RowAsync(host, sub)).ContactEmail);
        var replaced = await CallAsync(HttpMethod.Post, $"/platform/bots/{bot.BotId}/key", null, HttpStatusCode.OK);
        using (var renewed = KeyClient(host, replaced.GetProperty("apiKey").GetString()!))
            await AssertSuspendedAsync(renewed.GetAsync(Route));
        using (var old = KeyClient(host, bot.ApiKey))
            await AssertEmpty401Async(old.GetAsync(Route));
        await CallAsync(HttpMethod.Post, $"/platform/bots/{other.BotId}/cancel", null, HttpStatusCode.OK);
        using (var end = await SignedAsync(host, HttpMethod.Post, "/platform/sessions/end", new { session }))
            Assert.True(end.IsSuccessStatusCode, $"{(int)end.StatusCode}");

        // Unchanged by all of it: suspended, with its reason.
        var row = await RowAsync(host, sub);
        Assert.Equal((id, false, Reason), (row.Id, row.IsActive, row.SuspensionReason));
    }
}

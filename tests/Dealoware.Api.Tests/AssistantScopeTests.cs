using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Api.Speed;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-11 to T20-13 (E6.3, task document 2.5, 4.4): the <c>assistant</c> scope. An assistant key
/// and its token work at the two doorway routes as the owner's <c>OwnAgent</c>, and the token
/// exchange keeps the scope; T14's contact reads refuse it; and every endpoint the app maps
/// refuses it unless marked, read from the endpoint data source, so a route added later is closed
/// until someone marks it.
/// </summary>
public class AssistantScopeTests
{
    private static readonly string GateRefusal = $"{{\"error\":\"{CallerScopeGate.AssistantOnlyAtDoorway}\"}}";

    /// <summary>The two doorway routes: the only ones marked <see cref="AllowAssistantScopeMetadata"/>.</summary>
    private static readonly string[] Doorway = ["POST /assistant/invoke", "GET /assistant/capabilities"];

    /// <summary>
    /// The routes outside the gate by name: those exempt from counting (no credential is read).
    /// The admin host's paths (<c>/admin...</c>) are the other kind. Both must stay these.
    /// </summary>
    private static readonly string[] ExemptFromCounting = ["GET /health"];

    private readonly ITestOutputHelper _output;

    public AssistantScopeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task T20_11_AnAssistantKey_AndItsToken_Work_AtTheDoorway_AsOwnAgent()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var assistant = await CreateBotAsync(host, sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);

        // The owner's strategy, made with the owner's full bot, and a stranger's: the assistant uses
        // the owner's (it acts as the owner's OwnAgent) and never the stranger's.
        var full = await CreateBotAsync(host, sub);
        var own = await StrategyAsync(host, full.ApiKey, "Owner's strategy");
        var (strangerSub, _) = await CreateParticipantAsync(host);
        var strangers = await StrategyAsync(host, (await CreateBotAsync(host, strangerSub)).ApiKey, "Stranger's strategy");

        foreach (var client in new[] { KeyClient(host, assistant.ApiKey), SpeedTestSupport.Bearer(host, token) })
        {
            using (client)
            {
                using var capabilities = await client.GetAsync("/assistant/capabilities");
                Assert.Equal(HttpStatusCode.OK, capabilities.StatusCode);
                using var invoke = await client.PostAsync("/assistant/invoke", new StringContent($"{{\"strategyId\":\"{own}\"}}", Encoding.UTF8, "application/json"));
                var text = await invoke.Content.ReadAsStringAsync();
                Assert.True(invoke.StatusCode == HttpStatusCode.OK, $"invoke: {(int)invoke.StatusCode} {text}");
                var used = JsonDocument.Parse(text).RootElement;
                Assert.True(used.GetProperty("success").GetBoolean());
                Assert.Equal(own, used.GetProperty("strategyUsed").GetProperty("strategyId").GetGuid());
                using var stranger = await client.PostAsync("/assistant/invoke", new StringContent($"{{\"strategyId\":\"{strangers}\"}}", Encoding.UTF8, "application/json"));
                Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
            }
        }

        // The token has the key's scope: refused elsewhere, as the key is.
        using var bearer = SpeedTestSupport.Bearer(host, token);
        using var profile = await bearer.GetAsync("/profile");
        Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode);
        Assert.Equal(GateRefusal, await profile.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task T20_12_T14sReads_RefuseAnAssistantKey_AndGiveNoEmail_AFullBotReadsAsItsOwner()
    {
        await using var host = new PlatformTestHost();
        var ownerEmail = NewEmail();
        var owner = await PlatformPartyAsync(host, ownerEmail);
        var buyer = await PlatformPartyAsync(host);
        var listing = await CreateIdAsync(owner.Client);
        var side = await SideAsync(owner, buyer, listing);
        await OkAsync(AcceptAsync(buyer.Client, side.Offer));

        var assistantKey = (await CreateBotAsync(host, buyer.Sub, "assistant")).ApiKey;
        var fullKey = (await CreateBotAsync(host, buyer.Sub, "full")).ApiKey;
        using var assistantClient = KeyClient(host, assistantKey);
        using var fullClient = KeyClient(host, fullKey);

        foreach (var path in new[] { $"/negotiations/{side.Negotiation}", $"/offers/{side.Offer}" })
        {
            using var refused = await assistantClient.GetAsync(path);
            var refusedText = await refused.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(GateRefusal, refusedText);
            Assert.DoesNotContain(ownerEmail, refusedText);

            using var read = await fullClient.GetAsync(path);
            var body = await JsonOf(read, HttpStatusCode.OK);
            Assert.Equal(ownerEmail, body.GetProperty("counterpartyContactEmail").GetString());
            Assert.True(body.GetProperty("counterpartyContactEmailVerified").GetBoolean());
        }
    }

    [Fact]
    public async Task T20_13_EveryMappedEndpoint_RefusesAnAssistantKeyAndItsToken_UnlessMarked()
    {
        await using var host = new PlatformTestHost();
        var (sub, _) = await CreateParticipantAsync(host);
        var assistant = await CreateBotAsync(host, sub, "assistant");
        var token = await SpeedTestSupport.TokenAsync(host, assistant.ApiKey);

        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var marked = new List<string>();
        var outside = new List<string>();
        var walked = new List<string>();
        var failures = new List<string>();

        foreach (var endpoint in endpoints)
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            // A group's root route ("/callbacks" mapped as "/") reads with a trailing slash; named without it.
            var pattern = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
            foreach (var method in methods)
            {
                var name = $"{method} {pattern}";
                if (endpoint.Metadata.GetMetadata<AllowAssistantScopeMetadata>() is not null)
                {
                    marked.Add(name);
                    continue;
                }

                if (endpoint.Metadata.GetMetadata<SpeedExemptMetadata>() is not null || pattern.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
                {
                    outside.Add(name);
                    continue;
                }

                walked.Add(name);
                var path = PathOf(endpoint.RoutePattern);
                foreach (var authorization in new[] { $"ApiKey {assistant.ApiKey}", $"Bearer {token}" })
                {
                    using var client = host.ClientFrom();
                    using var request = new HttpRequestMessage(new HttpMethod(method), path);
                    request.Headers.TryAddWithoutValidation("Authorization", authorization);
                    if (method is "POST" or "PUT" or "PATCH")
                        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                    using var response = await client.SendAsync(request);
                    var text = await response.Content.ReadAsStringAsync();
                    if (response.StatusCode != HttpStatusCode.Forbidden || text != GateRefusal)
                        failures.Add($"{name} ({path}) with {authorization.Split(' ')[0]}: {(int)response.StatusCode} {text[..Math.Min(text.Length, 120)]}");
                }
            }
        }

        _output.WriteLine($"Walked {walked.Count} routes; outside the gate: {string.Join(", ", outside.Where(o => !o.Contains("/admin", StringComparison.Ordinal)))}");
        Assert.True(failures.Count == 0, "Not refused to an assistant key:\n" + string.Join("\n", failures));
        Assert.Equal(Doorway.Order(), marked.Order());
        Assert.Equal(ExemptFromCounting.Order(), outside.Where(o => !o.Split(' ')[1].StartsWith("/admin", StringComparison.OrdinalIgnoreCase)).Order());
        foreach (var named in new[] { "POST /auth/revoke", "POST /callbacks", "POST /platform/participants" })
            Assert.Contains(named, walked);
        Assert.Equal(3, walked.Count(w => w.Contains(" /connectors/", StringComparison.Ordinal)));
        Assert.Contains(walked, w => w.StartsWith("GET /search", StringComparison.Ordinal));
    }

    private static async Task<Guid> StrategyAsync(PlatformTestHost host, string fullKey, string name)
    {
        using var client = KeyClient(host, fullKey);
        using var response = await client.PostAsync("/strategies", new StringContent(
            JsonSerializer.Serialize(new { name, strategyBody = "Accept offers above $100" }), Encoding.UTF8, "application/json"));
        return (await JsonOf(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    /// <summary>A concrete path for a route pattern: a new GUID for a <c>guid</c> parameter, 1 for a number, otherwise a word.</summary>
    private static string PathOf(RoutePattern pattern)
    {
        var segments = pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart parameter => ValueOf(parameter),
            _ => "x"
        })));
        return "/" + string.Join('/', segments);
    }

    private static string ValueOf(RoutePatternParameterPart parameter)
    {
        var constraints = parameter.ParameterPolicies.Select(p => p.Content ?? string.Empty).ToList();
        if (constraints.Any(c => c.StartsWith("guid", StringComparison.OrdinalIgnoreCase)))
            return Guid.NewGuid().ToString("D");
        if (constraints.Any(c => c.StartsWith("int", StringComparison.OrdinalIgnoreCase) || c.StartsWith("long", StringComparison.OrdinalIgnoreCase)))
            return "1";
        return parameter.Name.Contains("id", StringComparison.OrdinalIgnoreCase) ? Guid.NewGuid().ToString("D") : "x";
    }
}

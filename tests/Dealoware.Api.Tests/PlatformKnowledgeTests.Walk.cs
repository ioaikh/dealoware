using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Events;
using Dealoware.Domain.Events;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.DoorwayKnowledgeSupport;
using static Dealoware.Api.Tests.DoorwayMoveSupport;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.KnowledgeTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-18's walk: the Platform's test host with a store that answers a marker, the Platform's address
/// set and a sender that keeps every message; its own PostgreSQL database (the operator is walked too).
/// </summary>
public sealed class KnowledgeWalkHost : PlatformTestHost
{
    public MarkedStore Store { get; } = new();

    public KeptSender Sent { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_knowledge_walk";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting(EventDeliverySettings.PlatformUrlSetting, DeliveryTestSupport.PlatformUrl);
        builder.ConfigureTestServices(services => services
            .AddSingleton<IPlatformKnowledgeReader>(Store)
            .AddSingleton<IOutboundSender>(Sent));
    }
}

/// <summary>T47-18's walk of the events: a test host with a store that answers a marker.</summary>
public sealed class KnowledgeWalkEventsFactory : IsolatedWebApplicationFactory
{
    public MarkedStore Store { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IPlatformKnowledgeReader>(Store));
    }
}

/// <summary>
/// T47-18, the marker walk (KNO-4, E9.7's last rule): with a store that answers a marker for every
/// subject, every route the engine maps and every tool of the doorway, each as every kind of caller,
/// and a message of every event type, hold no marker; and the store was asked nothing.
/// </summary>
public sealed partial class PlatformKnowledgeTests
{
    private delegate Task<HttpResponseMessage> Send(HttpMethod method, string path, string? json);

    private sealed record WalkCaller(string Name, Send SendAsync);

    /// <summary>What a route's parameters name in the walk: things that are there, so a read answers what it holds.</summary>
    private sealed record WalkWorld(Deal Deal, Guid OwnerId, Guid Offer, Guid Strategy, Guid Suggestion);

    /// <summary>The routes that end a caller's credential, walked last.</summary>
    private static readonly string[] EndACredential =
    [
        "POST /auth/revoke", "POST /auth/rotate-key", "POST /platform/bots/{botId}/key", "POST /platform/bots/{botId}/cancel", "POST /platform/sessions/end"
    ];

    /// <summary>A route of the walk: its method and pattern, and the paths it is called at.</summary>
    private sealed record WalkRoute(string Method, string Pattern, IReadOnlyList<string> Paths)
    {
        public string Name => $"{Method} {Pattern}";

        public bool IsRead => Method == "GET";
    }

    [Fact]
    public async Task T47_18_EveryRoute_AndEveryDoorwayTool_AsEveryKindOfCaller_HoldNoPlatformKnowledge()
    {
        await using var host = new KnowledgeWalkHost();
        await DeliveryTestSupport.QuietAsync(host);
        await host.Store.AssertIsTheHostsAsync(host);
        var world = await WorldAsync(host);
        var callers = await CallersAsync(host, world);
        var routes = RoutesOf(host, world);
        var statuses = new Dictionary<(string Route, string Caller), HttpStatusCode>();
        var found = new List<string>();

        async Task<string> CallAsync(string name, WalkCaller caller, HttpMethod method, string path, string? json)
        {
            using var response = await caller.SendAsync(method, path, json);
            var body = await response.Content.ReadAsStringAsync();
            statuses[(name, caller.Name)] = response.StatusCode;
            if ($"{response.Headers}{response.Content.Headers}{body}".Contains(host.Store.Marker, StringComparison.OrdinalIgnoreCase))
                found.Add($"{name} as {caller.Name}");
            return body;
        }

        // Every read first, as every caller, while each of them can still act.
        foreach (var route in routes.Where(r => r.IsRead))
        {
            foreach (var path in route.Paths)
            {
                foreach (var caller in callers)
                    await CallAsync(route.Name, caller, HttpMethod.Get, path, null);
            }
        }

        // The reads were answered: each knowledge read to its owner by every credential of theirs, and
        // to an assistant, a stranger's own files aside, none.
        var knowledge = routes.Where(r => r.IsRead && r.Pattern.Contains("knowledge", StringComparison.Ordinal)).Select(r => r.Name).ToList();
        Assert.Equal(11, knowledge.Count);
        foreach (var name in knowledge)
        {
            foreach (var owner in new[] { ParticipantKey, ItsToken, FullKey, FullToken, PassOfTheirs })
                Assert.True(statuses[(name, owner)] == HttpStatusCode.OK, $"{name} as {owner}: {statuses[(name, owner)]}");
            Assert.Equal(HttpStatusCode.Forbidden, statuses[(name, AssistantKey)]);
        }

        Assert.Equal(HttpStatusCode.OK, statuses[("GET /search/artifacts", ParticipantKey)]);
        Assert.Equal(HttpStatusCode.OK, statuses[("GET /admin/api/participants/{id:guid}", Operator)]);
        Assert.Equal(HttpStatusCode.OK, statuses[("GET /admin/api/artifacts/{id:guid}", Operator)]);

        // Every tool, as every caller; the assistants alone are answered.
        var tools = ToolCalls(world);
        using (var capabilities = await world.Deal.Owner.Assistant.GetAsync("/assistant/capabilities"))
        {
            var names = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync()).RootElement.GetProperty("availableTools");
            Assert.Equal(names.EnumerateArray().Select(t => t.GetString()!).Order(StringComparer.Ordinal), tools.Select(t => t.Tool).Distinct().Order(StringComparer.Ordinal));
        }

        foreach (var (tool, parameters) in tools)
        {
            var json = JsonSerializer.Serialize(new { toolName = tool, toolParameters = parameters });
            foreach (var caller in callers)
            {
                var body = await CallAsync(tool, caller, HttpMethod.Post, "/assistant/invoke", json);
                if (tool == "read_knowledge" && caller.Name == AssistantKey)
                    Assert.Contains(", private.", body, StringComparison.Ordinal);
            }

            if (Reads.Concat(KnowledgeTools).Append("list_negotiations").Contains(tool))
            {
                foreach (var assistant in new[] { AssistantKey, AssistantToken, TheirAssistantKey })
                    Assert.True(statuses[(tool, assistant)] == HttpStatusCode.OK, $"{tool} as {assistant}: {statuses[(tool, assistant)]}");
            }
        }

        // Then every change, the routes that end a credential last; before them, every caller still acts.
        var changes = routes.Where(r => !r.IsRead).OrderBy(r => EndACredential.Contains(r.Name)).ToList();
        Assert.Equal(EndACredential.Length, changes.Count(r => EndACredential.Contains(r.Name)));
        foreach (var route in changes)
        {
            if (route.Name == changes.First(r => EndACredential.Contains(r.Name)).Name)
            {
                foreach (var caller in callers.Where(c => c.Name is not (Nobody or PlatformAlone or Operator)))
                {
                    using var own = await caller.SendAsync(HttpMethod.Get, $"{OwnFiles}/private", null);
                    var expected = caller.Name is AssistantKey or AssistantToken or TheirAssistantKey ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
                    Assert.True(own.StatusCode == expected, $"{caller.Name}: {own.StatusCode} after the changes");
                }
            }

            foreach (var path in route.Paths)
            {
                foreach (var caller in callers)
                    await CallAsync(route.Name, caller, new HttpMethod(route.Method), path, BodyOf(route));
            }
        }

        // Every message of what the walk made; every event type is the next test's.
        await DeliveryTestSupport.PassAsync(host, host.Clock.GetUtcNow());
        await ListingTestHarness.ReadAsync(host, DeliveryTestSupport.FreeLeaseAsync);
        Assert.NotEmpty(host.Sent.Calls);
        found.AddRange(host.Sent.Calls.Where(c => c.Body.Contains(host.Store.Marker, StringComparison.OrdinalIgnoreCase)).Select(_ => "an event message"));

        Assert.True(found.Count == 0, "Platform knowledge was answered by:\n" + string.Join("\n", found.Distinct()));
        Assert.Empty(host.Store.Asked);
        Assert.DoesNotContain(host.LogCollector.Lines, l => l.Contains(host.Store.Marker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task T47_18_AMessageOfEveryEventType_HoldsNoPlatformKnowledge()
    {
        await using var factory = new KnowledgeWalkEventsFactory();
        await using var env = CallbackEnvironment.Start(factory, DeliveryTestSupport.PlatformUrl);
        await factory.Store.AssertIsTheHostsAsync(env.Host);
        var scenario = await EventScenario.RunAsync(env);
        await DeliveryTestSupport.PassAsync(env.Host);

        var events = (await scenario.EventsAsync(env)).Select(e => e.Id).ToHashSet();
        var messages = DeliveryTestSupport.MessagesOf(env.Receiver).Where(m => events.Contains(m.EventId)).ToList();
        Assert.Equal(EngineEvent.Types.Order(), messages.Select(m => m.Type).Distinct().Order());
        Assert.All(messages, m => Assert.DoesNotContain(factory.Store.Marker, m.Request.Body, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(factory.Store.Asked);
        await ListingTestHarness.ReadAsync(factory, DeliveryTestSupport.FreeLeaseAsync);
    }

    // ---- The world, and who walks it -----------------------------------------------------------

    private const string Nobody = "nobody";
    private const string ParticipantKey = "a participant key";
    private const string ItsToken = "its token";
    private const string FullKey = "a full bot key";
    private const string FullToken = "a full bot key's token";
    private const string PassOfTheirs = "the pass";
    private const string AssistantKey = "an assistant key";
    private const string AssistantToken = "an assistant key's token";
    private const string TheirAssistantKey = "the other side's assistant key";
    private const string PlatformAlone = "the Platform alone";
    private const string Operator = "the operator";

    /// <summary>A word of the walk's listing (<see cref="ListingTestHarness.Body"/>), for the search.</summary>
    private const string ListingWord = "listed";

    /// <summary>
    /// A seller and a buyer in an open negotiation with an offer in it, every file of both sides
    /// written, a strategy, and a suggestion that waits for the seller.
    /// </summary>
    private static async Task<WalkWorld> WorldAsync(KnowledgeWalkHost host)
    {
        var deal = await DealAsync(host);
        foreach (var (party, who) in new[] { (deal.Owner, "seller"), (deal.Buyer, "buyer") })
        {
            foreach (var audience in Audiences)
            {
                await WriteOkAsync(party.Client, $"{OwnFiles}/{audience}", $"Of the {who}, {audience}.");
                await WriteOkAsync(party.Client, $"{BotFiles(party.BotId)}/{audience}", $"Of the {who}'s assistant, {audience}.");
            }
        }

        foreach (var audience in Audiences)
            await WriteOkAsync(deal.Owner.Client, $"{ListingFiles(deal.Listing)}/{audience}", $"Of the listing, {audience}.");
        var offer = await PlaceOkAsync(deal.Buyer, deal.Negotiation, 90m);
        var strategy = await StrategyTestSupport.CreateIdAsync(deal.Owner.Client, NeutralOriginal);
        var suggestion = await WaitsAsync(SuggestAsync(deal.Owner.Assistant, "participant", "public", "The shop opens at nine.", null, deal.Negotiation));
        return new WalkWorld(deal, await ParticipantIdAsync(host, deal.Owner.Sub), offer, strategy, suggestion.Id);
    }

    /// <summary>
    /// Every kind of caller (2.12): the seller by each credential a person has, a participant key
    /// among them; the seller's assistant; the other side, its assistant and a stranger; the Platform
    /// alone; the operator, whose calls go to the console's own host; and nobody.
    /// </summary>
    private static async Task<List<WalkCaller>> CallersAsync(KnowledgeWalkHost host, WalkWorld world)
    {
        var (owner, buyer) = (world.Deal.Owner, world.Deal.Buyer);
        // The Platform makes no participant key (its people sign in with it), so the store is given one.
        var (credential, participantKey) = ApiKeyCredential.Create(world.OwnerId);
        await ListingTestHarness.ReadAsync(host, db =>
        {
            db.ApiKeyCredentials.Add(credential);
            return db.SaveChangesAsync();
        });
        var pass = await PlatformTestSupport.IssuePassAsync(host, owner.Sub, PlatformTestSupport.NewSession());
        var stranger = await PartyAsync(host, "stranger");

        static WalkCaller By(string name, HttpClient client) => new(name, async (method, path, json) =>
        {
            using var request = new HttpRequestMessage(method, path);
            if (json is not null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return await client.SendAsync(request);
        });
        async Task<WalkCaller> ByTokenAsync(string name, string key)
            => By(name, SpeedTestSupport.Bearer(host, await SpeedTestSupport.TokenAsync(host, key)));
        WalkCaller Signed(string name, string? authorization) => new(name, (method, path, json) => PlatformTestSupport.SignedAsync(
            host, method, path, json is null ? null : Encoding.UTF8.GetBytes(json), authorization));

        return
        [
            By(Nobody, host.ClientFrom()),
            By(ParticipantKey, PlatformTestSupport.KeyClient(host, participantKey)),
            await ByTokenAsync(ItsToken, participantKey),
            By(FullKey, owner.Client),
            await ByTokenAsync(FullToken, owner.Person.ApiKey),
            Signed(PassOfTheirs, $"Bearer {pass}"),
            By(AssistantKey, owner.Assistant),
            await ByTokenAsync(AssistantToken, owner.AssistantKey),
            By("the other side", buyer.Client),
            By(TheirAssistantKey, buyer.Assistant),
            By("a stranger", stranger.Client),
            Signed(PlatformAlone, null),
            // A session of its own for each call: some routes end it.
            new(Operator, async (method, path, json) => await SpeedTestSupport.AdminSendAsync(host, method, path, await SpeedTestSupport.AdminSessionAsync(host), json))
        ];
    }

    /// <summary>Every tool with parameters that name the walk's own things; the close last.</summary>
    private static List<(string Tool, object? Parameters)> ToolCalls(WalkWorld world)
    {
        var (listing, negotiation) = (world.Deal.Listing, world.Deal.Negotiation);
        return
        [
            ("get_profile", null),
            ("get_listing", new { artifactId = listing }),
            ("get_negotiation", Target(negotiation)),
            ("get_negotiation", new { negotiationId = negotiation, includeContact = true }),
            ("get_strategy", Target(negotiation)),
            ("list_negotiations", null),
            ("start_negotiation", new { artifactId = listing, callerIntent = "buy" }),
            ("list_artifacts", new { q = ListingWord }),
            ("read_knowledge", null),
            ("read_knowledge", new { artifactId = listing }),
            ("read_knowledge", Target(negotiation)),
            ("suggest_knowledge", Suggestion("participant", "public", "Ask for Sam.")),
            ("suggest_knowledge", Suggestion("bot", "private", "Answers in the morning.", null, negotiation)),
            ("create_offer", Place(negotiation, 91m)),
            ("counter_offer", Counter(world.Offer, 95m)),
            ("decline_offer", Offer(world.Offer)),
            ("withdraw_offer", Offer(world.Offer)),
            ("accept_offer", Offer(world.Offer)),
            ("close_negotiation", Target(negotiation))
        ];
    }

    // ---- The routes ----------------------------------------------------------------------------

    /// <summary>Every route of the running engine, one for each method it takes.</summary>
    private static List<WalkRoute> RoutesOf(KnowledgeWalkHost host, WalkWorld world)
    {
        var routes = new List<WalkRoute>();
        foreach (var endpoint in host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
            var paths = PathsOf(endpoint.RoutePattern, world);
            // The search takes words; without them it finds nothing to answer.
            if (pattern == "/search/artifacts")
                paths = [$"{pattern}?q={ListingWord}"];
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                routes.Add(new WalkRoute(method, pattern, paths));
        }

        // The engine's and the console's both, and none of them forgotten by a new way of mapping.
        Assert.Contains(routes, r => r.Name == "PUT /knowledge/bots/{id:guid}/{audience}");
        Assert.Contains(routes, r => r.Name == "POST /assistant/invoke");
        Assert.True(routes.Count(r => r.Pattern.StartsWith("/admin", StringComparison.Ordinal)) > 50);
        Assert.True(routes.Count(r => !r.Pattern.StartsWith("/admin", StringComparison.Ordinal)) > 60);
        return routes;
    }

    /// <summary>The paths of a pattern: each parameter named by the segment before it, and both audiences.</summary>
    private static List<string> PathsOf(RoutePattern pattern, WalkWorld world)
    {
        var admin = pattern.PathSegments is [{ Parts: [RoutePatternLiteralPart { Content: "admin" }] }, ..];
        List<string> paths = [string.Empty];
        var before = string.Empty;
        foreach (var segment in pattern.PathSegments)
        {
            if (segment.Parts is [RoutePatternLiteralPart literal])
            {
                before = literal.Content;
                paths = paths.ConvertAll(p => $"{p}/{literal.Content}");
                continue;
            }

            var parameter = Assert.IsType<RoutePatternParameterPart>(Assert.Single(segment.Parts));
            string[] values = parameter.Name == "audience" ? Audiences : [ValueOf(before, parameter, admin, world)];
            paths = [.. paths.SelectMany(p => values.Select(v => $"{p}/{v}"))];
        }

        return paths.ConvertAll(p => p.Length == 0 ? "/" : p);
    }

    private static string ValueOf(string before, RoutePatternParameterPart parameter, bool admin, WalkWorld world) => before switch
    {
        "artifacts" or "listings" => world.Deal.Listing.ToString("D"),
        "negotiations" => world.Deal.Negotiation.ToString("D"),
        "offers" => world.Offer.ToString("D"),
        "bots" => world.Deal.Owner.BotId.ToString("D"),
        "strategies" => world.Strategy.ToString("D"),
        "suggestions" => world.Suggestion.ToString("D"),
        "participants" => admin ? world.OwnerId.ToString("D") : world.Deal.Owner.Sub,
        "chains" => AdminRouteTable.SomeFieldKind,
        _ => parameter.ParameterPolicies.Any(p => p.Content is "int" or "long") ? "1" : Guid.NewGuid().ToString("D")
    };

    /// <summary>The body of a change: a rewrite's own, so it is read; elsewhere an empty object.</summary>
    private static string BodyOf(WalkRoute route)
        => route.Method == "PUT" && route.Pattern.StartsWith("/knowledge/", StringComparison.Ordinal) ? Rewrite("Written on the walk.", 0) : "{}";
}

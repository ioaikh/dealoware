using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Search;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// T22d's hosts: the Platform's test host (a generated secret, open sign-up off), as every new
/// doorway test runs on (task document, section 6), with the search's time limit and statements
/// under the test's hand, as T11's slow host has them, and each its own PostgreSQL database.
/// </summary>
public abstract class DoorwayHost : PlatformTestHost
{
    public SlowSearchStatements Slow { get; } = new();

    /// <summary>The time limit of the next search; read when each search starts.</summary>
    public TimeSpan TimeLimit { get; set; } = ListingSearchTimeLimit.Default.Value;

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Slow];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddTransient(_ => new ListingSearchTimeLimit(TimeLimit)));
    }
}

public sealed class DoorwayReadHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_reads";
}

public sealed class DoorwayPrivacyHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_privacy";
}

/// <summary>
/// A participant made by the Platform, with a <c>full</c> bot whose key makes its moves by hand
/// (<see cref="Person"/>) and an <c>assistant</c> bot whose key calls the doorway.
/// </summary>
public sealed record DoorwayParty(ListingParty Person, HttpClient Assistant, string AssistantKey, Guid BotId, string DisplayName, string ContactEmail)
{
    public HttpClient Client => Person.Client;

    public string Sub => Person.Sub;
}

/// <summary>T22d's shared steps: the doorway's callers, its calls and its answers.</summary>
internal static class DoorwayTestSupport
{
    public const string OnlyAnAssistantKey = "Only an assistant key works at the assistant doorway.";

    public const string LogCategory = "Dealoware.Api.Assistant.Doorway|";

    /// <summary>The five reads of T22d, in order.</summary>
    public static readonly string[] Reads = ["get_listing", "get_negotiation", "get_profile", "get_strategy", "list_artifacts"];

    /// <summary>T47's two tools: a read and a write that is no move.</summary>
    public static readonly string[] KnowledgeTools = ["read_knowledge", "suggest_knowledge"];

    /// <summary>T67's two tools: the list, a read, and the start, which is no move of a negotiation.</summary>
    public static readonly string[] StartAndList = ["list_negotiations", "start_negotiation"];

    /// <summary>The fifteen tools, in order of name.</summary>
    public static IReadOnlyList<string> AllTools { get; } =
        Reads.Concat(DoorwayMoveSupport.Moves).Concat(KnowledgeTools).Concat(StartAndList).Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// A participant through <c>POST /platform/participants</c>, its full bot and its assistant bot
    /// through <c>POST /platform/participants/{sub}/bots</c>; names and email the test's own.
    /// </summary>
    public static async Task<DoorwayParty> PartyAsync(PlatformTestHost host, string role)
    {
        var displayName = $"{role} {TestIds.Letters(10)}";
        var email = PlatformTestSupport.NewEmail();
        var (sub, _) = await PlatformTestSupport.CreateParticipantAsync(host, email: email, displayName: displayName);
        var full = await PlatformTestSupport.CreateBotAsync(host, sub, "full", name: $"Hand of {displayName}");
        var assistant = await PlatformTestSupport.CreateBotAsync(host, sub, "assistant", name: $"Helper of {displayName}");
        var person = new ListingParty(PlatformTestSupport.KeyClient(host, full.ApiKey), sub, full.ApiKey);
        return new DoorwayParty(person, PlatformTestSupport.KeyClient(host, assistant.ApiKey), assistant.ApiKey, assistant.BotId, displayName, email);
    }

    /// <summary>A doorway call: the tool and its parameters, as JSON.</summary>
    public static Task<HttpResponseMessage> InvokeAsync(HttpClient client, string toolName, object? parameters = null)
        => RawAsync(client, JsonSerializer.Serialize(new { toolName, toolParameters = parameters }));

    public static Task<HttpResponseMessage> RawAsync(HttpClient client, string json)
        => client.PostAsync("/assistant/invoke", new StringContent(json, Encoding.UTF8, "application/json"));

    /// <summary>A doorway call that must answer 200; the answer.</summary>
    public static async Task<JsonElement> ReadOkAsync(HttpClient client, string toolName, object? parameters = null)
    {
        using var response = await InvokeAsync(client, toolName, parameters);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{toolName}: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement.Clone();
        Assert.True(answer.GetProperty("success").GetBoolean());
        // 3.2: a read leaves outcome out; strategyUsed is always null.
        Assert.False(answer.TryGetProperty("outcome", out _), "A read answers no outcome.");
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyUsed").ValueKind);
        Assert.Equal(toolName, answer.GetProperty("toolResult").GetProperty("toolName").GetString());
        return answer;
    }

    /// <summary>The answer's fields, in order: each name with its class and value.</summary>
    public static List<(string Name, string Class, JsonElement Value)> FieldsOf(JsonElement answer)
        => answer.GetProperty("toolResult").GetProperty("allowedFields").EnumerateArray()
            .Select(f => (f.GetProperty("name").GetString()!, f.GetProperty("fieldClass").GetString()!, f.GetProperty("value").Clone()))
            .ToList();

    public static Dictionary<string, (string Class, JsonElement Value)> ByName(JsonElement answer)
        => FieldsOf(answer).ToDictionary(f => f.Name, f => (f.Class, f.Value), StringComparer.Ordinal);

    /// <summary>A 404 with no body.</summary>
    public static async Task AssertNotFoundAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{(int)response.StatusCode} {text}");
        Assert.Equal(string.Empty, text);
    }

    /// <summary>A 400 in the validation shape with exactly these faults.</summary>
    public static async Task AssertFaultsAsync(HttpResponseMessage response, params (string Key, string Text)[] faults)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors");
        Assert.Equal(
            faults.Select(f => f.Key).Order(StringComparer.Ordinal),
            errors.EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal));
        foreach (var (key, fault) in faults)
            Assert.Equal([fault], errors.GetProperty(key).EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    /// <summary>A refusal answered as <c>{"error": text}</c>, its one member.</summary>
    public static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string error)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {text}");
        var only = Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateObject());
        Assert.Equal("error", only.Name);
        Assert.Equal(error, only.Value.GetString());
    }

    /// <summary>A listing body with one entity of each part the table names (3.2), named by <paramref name="word"/>.</summary>
    public static string FullListingBody(string word, string description = "A steel frame, 56 cm")
        => JsonSerializer.Serialize(new
        {
            entities = new[]
            {
                new
                {
                    name = $"{word} road bike",
                    description,
                    properties = new[] { new { name = "color", type = "string", value = "green" } },
                    facts = new[] { "Serviced in May" }
                }
            },
            intent = "sell",
            values = new[] { new { amount = 450.25m, currency = "USD" } },
            locations = new[] { "Austin" },
            timePeriods = new[] { new { start = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), end = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero) } }
        });

    /// <summary>3.2's table: each path of a listing with its class.</summary>
    public static string ClassOfListingPath(string path)
    {
        var parts = path.Split('.');
        return parts switch
        {
            ["id"] => "DoorwayFacts",
            ["entities", _, "name"] => "ArtifactName",
            ["entities", _, "description"] => "ArtifactDescription",
            ["entities", _, "properties", _, _] => "ArtifactDescription",
            ["entities", _, "facts", _] => "ArtifactDescription",
            ["intent"] => "ArtifactDescription",
            ["values", _, "amount"] => "DoorwayFacts",
            ["values", _, "currency"] => "ArtifactDescription",
            ["locations", _] => "ArtifactDescription",
            ["timePeriods", _, _] => "DoorwayFacts",
            ["createdAt"] => "EntityCreatedAt",
            ["status"] => "DoorwayFacts",
            ["nextCursor"] => "DoorwayFacts",
            _ => throw new Xunit.Sdk.XunitException($"No class in the table for {path}.")
        };
    }

    /// <summary>The paths of <see cref="FullListingBody"/>'s listing, in the doorway's order.</summary>
    public static readonly string[] FullListingPaths =
    [
        "id", "entities.0.name", "entities.0.description",
        "entities.0.properties.0.name", "entities.0.properties.0.type", "entities.0.properties.0.value",
        "entities.0.facts.0", "intent", "values.0.amount", "values.0.currency", "locations.0",
        "timePeriods.0.start", "timePeriods.0.end", "createdAt"
    ];

    public static void ResetSearch(DoorwayHost host)
    {
        host.Slow.Reset();
        host.TimeLimit = ListingSearchTimeLimit.Default.Value;
    }
}

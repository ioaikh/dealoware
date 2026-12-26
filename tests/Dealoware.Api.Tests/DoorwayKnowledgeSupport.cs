using System.Globalization;
using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.DoorwayTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>T47: the host of <c>read_knowledge</c>'s tests, a PostgreSQL database of its own (T22's limits change).</summary>
public sealed class DoorwayKnowledgeReadHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_knowledge_reads";
}

/// <summary>
/// T47: the host of <c>suggest_knowledge</c>'s tests, a PostgreSQL database of its own ("private
/// additions wait" and T22's limits change).
/// </summary>
public sealed class DoorwayKnowledgeSuggestHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_knowledge_suggest";
}

/// <summary>
/// T47: the host of the additions' races (<see cref="KnowledgeRacePostgresTests"/>), a PostgreSQL
/// database of its own ("private additions wait" changes).
/// </summary>
public sealed class DoorwayKnowledgeRaceHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_knowledge_races";
}

/// <summary>
/// T47's shared steps at the doorway (its task document 2.5, 3.2): the files of an answer of
/// <c>read_knowledge</c>, a call of <c>suggest_knowledge</c> and its answer, the suggestions as
/// stored, and "private additions wait" changed through the console.
/// </summary>
internal static class DoorwayKnowledgeSupport
{
    public const string WaitsText = "The suggestion waits for your owner.";
    public const string FileFullText = "Your owner's file is full; the suggestion waits for your owner.";
    public const string AddedText = "Added to your owner's private file.";

    /// <summary>
    /// A file of an answer, in one line: whose it is, about what, for whom, the version when there is
    /// one, and the text when there is one.
    /// </summary>
    public static string FileLine(string whose, string subject, string audience, uint? version, string? text)
        => $"{whose} {subject} {audience} v{version?.ToString(CultureInfo.InvariantCulture) ?? "-"} [{text ?? "none"}]";

    public static string Yours(string subject, string audience, uint version, string? text = null) => FileLine("you", subject, audience, version, text);

    public static string Theirs(string subject, string text) => FileLine("other-party", subject, KnowledgeAudience.Public, null, text);

    /// <summary>
    /// The files of an answer of <c>read_knowledge</c>, in its order (<see cref="FileLine"/>), its shape
    /// checked on the way (3.2): numbered from 0 with no gap, each member once and in order, the
    /// facts of the facts' class and text, the text of its audience's class; nothing stripped.
    /// </summary>
    public static List<string> FilesOf(JsonElement answer)
    {
        Assert.Equal(0, answer.GetProperty("toolResult").GetProperty("strippedFieldCount").GetInt32());
        var fields = FieldsOf(answer);
        var files = new List<string>();
        for (var next = 0; next < fields.Count;)
        {
            var at = $"files.{files.Count}.";
            string? Take(string member, string fieldClass)
            {
                if (next >= fields.Count || fields[next].Name != at + member)
                    return null;
                Assert.Equal(fieldClass, fields[next].Class);
                return fields[next++].Value.GetString();
            }

            var whose = Take("whose", "DoorwayFacts");
            var subject = Take("subject", "DoorwayFacts");
            var audience = Take("audience", "DoorwayFacts");
            Assert.True(whose is not null && subject is not null && audience is not null, $"Not a file at {fields[next == fields.Count ? next - 1 : next].Name}.");
            var version = Take("version", "DoorwayFacts");
            var text = Take("text", audience == KnowledgeAudience.Private ? "KnowledgePrivate" : "KnowledgePublic");
            files.Add(FileLine(whose, subject, audience, version is null ? null : uint.Parse(version, CultureInfo.InvariantCulture), text));
        }

        return files;
    }

    /// <summary>A call of <c>read_knowledge</c> that must answer 200; its files.</summary>
    public static async Task<List<string>> ReadFilesAsync(HttpClient assistant, object? parameters = null)
        => FilesOf(await ReadOkAsync(assistant, "read_knowledge", parameters));

    /// <summary>The party's assistant key on another host over the same store.</summary>
    public static HttpClient AssistantOf(WebApplicationFactory<Program> host, DoorwayParty party)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {party.AssistantKey}");
        return client;
    }

    /// <summary>The parameters of a suggestion; what is null is left out.</summary>
    public static Dictionary<string, object> Suggestion(string target, string audience, string text, Guid? artifactId = null, Guid? negotiationId = null)
    {
        var parameters = new Dictionary<string, object> { ["target"] = target, ["audience"] = audience, ["text"] = text };
        if (artifactId is { } artifact)
            parameters["artifactId"] = artifact;
        if (negotiationId is { } negotiation)
            parameters["negotiationId"] = negotiation;
        return parameters;
    }

    public static Task<HttpResponseMessage> SuggestAsync(
        HttpClient assistant, string target, string audience, string text, Guid? artifactId = null, Guid? negotiationId = null)
        => InvokeAsync(assistant, "suggest_knowledge", Suggestion(target, audience, text, artifactId, negotiationId));

    /// <summary>What an answer of <c>suggest_knowledge</c> says: the suggestion's ID and the counts, its outcome and text checked.</summary>
    public sealed record Suggested(Guid Id, int Kept, int Dropped);

    /// <summary>
    /// A suggestion's 200 (2.5, 3.2): the outcome and the fixed text given, and exactly four facts,
    /// each of the facts' class and none of them the suggestion's text.
    /// </summary>
    public static async Task<Suggested> SuggestedAsync(HttpResponseMessage response, string outcome, string responseText)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"suggest_knowledge: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement;
        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal((outcome, responseText), (answer.GetProperty("outcome").GetString(), answer.GetProperty("responseText").GetString()));
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyUsed").ValueKind);
        Assert.Equal("suggest_knowledge", answer.GetProperty("toolResult").GetProperty("toolName").GetString());
        Assert.Equal(0, answer.GetProperty("toolResult").GetProperty("strippedFieldCount").GetInt32());
        var fields = FieldsOf(answer);
        Assert.Equal(["suggestionId", "status", "linesKept", "linesDropped"], fields.Select(f => f.Name));
        Assert.All(fields, f => Assert.Equal("DoorwayFacts", f.Class));
        Assert.Equal(outcome == "done" ? "added" : "waiting", fields[1].Value.GetString());
        return new Suggested(
            fields[0].Value.GetGuid(),
            int.Parse(fields[2].Value.GetString()!, CultureInfo.InvariantCulture),
            int.Parse(fields[3].Value.GetString()!, CultureInfo.InvariantCulture));
    }

    public static async Task<Suggested> WaitsAsync(Task<HttpResponseMessage> sending, string responseText = WaitsText)
    {
        using var response = await sending;
        return await SuggestedAsync(response, "waits", responseText);
    }

    public static async Task<Suggested> AddedAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        return await SuggestedAsync(response, "done", AddedText);
    }

    /// <summary>Every suggestion a participant owns, as stored.</summary>
    public static Task<List<KnowledgeSuggestion>> StoredSuggestionsAsync(PlatformTestHost host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.KnowledgeSuggestions.AsNoTracking()
            .Where(s => db.Participants.Any(p => p.Sub == sub && p.Id == s.ParticipantId)).ToListAsync());

    /// <summary>
    /// Runs <paramref name="steps"/> with "private additions wait" off, and turns it on again. Both
    /// changes are the console's own, with its version check; no clock is moved: the setting is read
    /// at each call (T47-16).
    /// </summary>
    public static async Task WithAdditionsAtOnceAsync(SpeedWebApplicationFactory host, Func<Task> steps)
    {
        await SetAdditionsWaitAsync(host, "off");
        try
        {
            await steps();
        }
        finally
        {
            await SetAdditionsWaitAsync(host, "on");
        }
    }

    public static async Task SetAdditionsWaitAsync(SpeedWebApplicationFactory host, string value)
    {
        var path = AdminEngineSettingsEndpoints.AssistantPaths[AssistantSetting.PrivateAdditionsWaitKey];
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        string etag;
        using (var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session))
        {
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode}: {text}");
            // The console refuses a change to the value it holds.
            if (JsonDocument.Parse(text).RootElement.GetProperty("value").GetString() == value)
                return;
            etag = read.Headers.ETag!.ToString();
        }

        using var saved = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Patch, path, session,
            body: JsonSerializer.Serialize(new { value }), headers: new Dictionary<string, string> { ["If-Match"] = etag });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync()}");
    }
}

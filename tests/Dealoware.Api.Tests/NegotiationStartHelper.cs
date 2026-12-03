using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dealoware.Api.Tests;

/// <summary>
/// T12 (spec §12, rule 1): the one shared start of the tests, with the start's new body: the
/// listing and the caller's own intent, and the optional times. The caller is the participant
/// who is not the listing's owner; the owner becomes party B, with the listing's intent.
/// </summary>
internal static class NegotiationStartHelper
{
    /// <summary>Sends the start; the answer, whatever it is.</summary>
    public static Task<HttpResponseMessage> StartAsync(
        HttpClient caller,
        Guid listing,
        string callerIntent = "buy",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null)
        => caller.PostAsJsonAsync("/negotiations", new
        {
            artifactId = listing,
            callerIntent,
            startsAt,
            endsAt
        });

    /// <summary>Sends the start; 201 or the test fails, with the answer's body in the message. The new negotiation's ID.</summary>
    public static async Task<Guid> StartIdAsync(
        HttpClient caller,
        Guid listing,
        string callerIntent = "buy",
        DateTimeOffset? startsAt = null,
        DateTimeOffset? endsAt = null)
    {
        using var response = await StartAsync(caller, listing, callerIntent, startsAt, endsAt);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"start: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>
    /// A 400 validation answer whose <c>errors</c> map holds exactly the given keys, each with
    /// exactly its messages, in order. The answer's text.
    /// </summary>
    public static async Task<string> AssertValidationAsync(
        HttpResponseMessage response,
        params (string Key, string[] Messages)[] expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var errors = JsonDocument.Parse(text).RootElement.GetProperty("errors");
        Assert.Equal(
            expected.Select(e => e.Key).Order(StringComparer.Ordinal),
            errors.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var (key, messages) in expected)
            Assert.Equal(messages, errors.GetProperty(key).EnumerateArray().Select(m => m.GetString()!));
        return text;
    }

    /// <summary>An answer with the given status and the body <c>{ "error": message }</c> and nothing else. The answer's text.</summary>
    public static async Task<string> AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string message)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(message, body.GetProperty("error").GetString());
        Assert.Single(body.EnumerateObject());
        return text;
    }
}

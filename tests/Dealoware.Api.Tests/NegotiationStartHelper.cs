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
}

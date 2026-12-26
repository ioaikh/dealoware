using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using static Dealoware.Api.Tests.PlatformTestSupport;
using static Dealoware.Api.Tests.SpeedTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-32 (task document 3.10), the logs of a suspension: one Information line for a suspension and one
/// for a reinstatement, with the participant's ID and what was done; and no line of any category, at any
/// level, with the reason, an email or a sub of theirs in the engine's own words, over every path that
/// reads the reason.
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionLogTests
{
    private const string Category = "Dealoware.Infrastructure.Admin.ParticipantSuspension|Information|";

    [Fact]
    public async Task T24_32_EachChange_LogsOneLineWithTheId_AndNoLineHoldsTheReasonOrAnEmail()
    {
        await using var host = new PlatformTestHost();
        var email = NewEmail();
        var person = await PlatformPartyAsync(host, email);
        var id = (await RowAsync(host, person.Sub)).Id;
        var session = await AdminSessionAsync(host);
        var token = await TokenAsync(host, person.ApiKey);
        var pass = await IssuePassAsync(host, person.Sub, NewSession());
        const string why = "SUSPENDED-BECAUSE-ß of «three» copies";
        const string back = "REINSTATED-BECAUSE-ß of a «mistake»";
        host.LogCollector.Clear();

        // Refused first: without a reason, too long, and with a stale token; then saved.
        var etag = await ETagAsync(host, session, id);
        foreach (object body in new object[] { new { isActive = false }, new { isActive = false, reason = why + new string('x', 500) }, new { reason = why } })
            using (var refused = await PatchAsync(host, session, id, body, etag))
                Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        await ConsoleAsync(host, id, active: false, why, session);
        using (var stale = await PatchAsync(host, session, id, new { isActive = true, reason = back }, etag))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal([$"{Category}Participant {id} suspended by the operator||"], OwnLines(host));

        // Every path that reads the reason.
        await AssertSuspendedAsync(person.Client.GetAsync("/profile"), why);
        using (var bearer = Bearer(host, token))
            await AssertSuspendedAsync(bearer.GetAsync("/profile"), why);
        await AssertSuspendedAsync(WithPassAsync(host, pass, HttpMethod.Get, "/profile"), why);
        using (var refusedPass = await SignedAsync(host, HttpMethod.Post, "/platform/passes", new { participant = person.Sub, session = NewSession() }))
            Assert.Equal(HttpStatusCode.Conflict, refusedPass.StatusCode);
        using (var client = host.ClientFrom())
            await AssertSuspendedAsync(client.PostAsync("/auth/token", new ByteArrayContent(Json(new { apiKey = person.ApiKey })) { Headers = { { "Content-Type", "application/json" } } }), why);
        foreach (var path in new[] { $"/admin/api/participants/{id}", $"/admin/participants/{id}", "/admin/participants", $"/admin/audit/{(await AuditAsync(host, id)).Single().Id}" })
            using (var read = await AdminSendAsync(host, HttpMethod.Get, path, session))
                Assert.True(read.StatusCode == HttpStatusCode.OK, $"{path}: {(int)read.StatusCode}");

        await ConsoleAsync(host, id, active: true, back, session);
        Assert.Equal(
            [$"{Category}Participant {id} suspended by the operator||", $"{Category}Participant {id} reinstated by the operator||"],
            OwnLines(host));

        var lines = host.LogCollector.Lines;
        Assert.True(lines.Count > 20, $"{lines.Count} lines were captured");
        foreach (var hidden in new[] { why, back, "BECAUSE", JavaScriptEncoder.Default.Encode(why), email, JsonEncodedText.Encode(email).ToString() })
            Assert.DoesNotContain(lines, l => l.Contains(hidden, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> OwnLines(PlatformTestHost host)
        => host.LogCollector.Lines.Where(l => l.StartsWith("Dealoware.Infrastructure.Admin.ParticipantSuspension|", StringComparison.Ordinal)).ToList();
}

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dealoware.ExitRun;
using Xunit.Abstractions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T19-05 (task document 2.1, 2.8, 4): the record and the printed output hold no key, no token, no
/// challenge code, no receiver secret and no receiver address: a scan of both, after a whole run in
/// process and after a run that fails early. The failed run's record, written as the run went,
/// still holds the IDs it made.
/// </summary>
[Collection("WebAppTests")]
public sealed class ExitRunRecordTests(IsolatedWebApplicationFactory factory, ITestOutputHelper output)
{
    [Fact]
    public async Task AWholeRun_ItsRecordAndOutput_HoldNoKeyCodeSecretOrReceiverAddress()
    {
        var run = await ExitRunInProcess.RunAsync(factory);
        output.WriteLine(run.Output);
        Assert.True(run.ExitCode == 0, run.RecordText + "\n" + run.Output);

        Assert.Equal(3, run.Keys.Count(k => k.StartsWith("dlw_", StringComparison.Ordinal)));
        Assert.Equal(3, run.Codes.Count);
        Assert.NotEmpty(run.Addresses);
        var withheld = run.Keys.Concat(run.Codes).Concat(run.Addresses)
            .Append(run.WriteSecret).Append(run.ReadSecret).Append("https://" + TestReceiver.Name).Append(TestReceiver.Name)
            .ToList();
        foreach (var (name, text) in new[] { ("the record", run.RecordJson), ("the summary", run.RecordText), ("the output", run.Output) })
        {
            foreach (var value in withheld)
                Assert.False(text.Contains(value, StringComparison.OrdinalIgnoreCase), $"{name} holds a value it must not.");
            Assert.DoesNotContain("dlw_", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Bearer", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"code\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("/in/", text, StringComparison.Ordinal);

            // The filter is a second guard only: a passing run writes nothing it has to withhold.
            Assert.DoesNotContain(Withheld.Mark, text, StringComparison.Ordinal);
        }

        // No message body but the deal's: the messages are listed by their IDs and types only.
        string[] listed = ["address", "id", "kind", "eventId", "type", "by", "negotiationId", "listingId", "receivedAt"];
        var messages = run.Record.GetProperty("messages").EnumerateArray().ToList();
        Assert.NotEmpty(messages);
        foreach (var message in messages)
            Assert.All(message.EnumerateObject(), p => Assert.Contains(p.Name, listed));
    }

    [Fact]
    public async Task ARunThatFailsEarly_KeepsItsIds_AndHoldsNoKeyOrSecret()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = signing.ExportParameters(false);
        var keySet = JsonSerializer.Serialize(new { keys = new[] { new { kty = "EC", crv = "P-256", alg = "ES256", use = "sig", kid = "k1", x = EventKeys.Base64Url(p.Q.X!), y = EventKeys.Base64Url(p.Q.Y!) } } });
        var keys = new List<string>();
        var engine = new StubEngine
        {
            Otherwise = request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/health/ready") => StubEngine.Status(200, body: "{\"status\":\"ok\",\"version\":\"dev\"}"),
                ("GET", "/events/keys") => StubEngine.Status(200, body: keySet),
                ("POST", "/auth/register") => Registered(keys),
                ("PATCH", "/profile") => StubEngine.Status(500, body: "{}"),
                ("POST", "/auth/revoke") => StubEngine.Status(204, body: ""),
                ("GET", "/profile") => StubEngine.Status(401, body: ""),
                _ => StubEngine.Status(404, body: ""),
            },
        };
        const string readSecret = "read-secret-0123456789abcdef";
        const string writeSecret = "write-secret-0123456789abcdef";
        var receiver = new StubEngine
        {
            Otherwise = request => request.Headers.Authorization?.Parameter == readSecret
                ? StubEngine.Status(200, body: "{\"messages\":[]}")
                : new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        var folder = Path.Combine(Path.GetTempPath(), "t19-record-" + Guid.NewGuid().ToString("N"));
        var printed = new StringWriter();
        try
        {
            var env = new Dictionary<string, string> { [RunOptions.WriteSecretVariable] = writeSecret, [RunOptions.ReadSecretVariable] = readSecret };
            var code = await ExitRunCommand.RunAsync(
                ["--engine", "http://localhost", "--expect-version", "dev", "--receiver", "https://receiver.example.com", "--record", folder],
                name => env.GetValueOrDefault(name), engine, receiver, printed, new RunSettings(), new FakeClock(), CancellationToken.None, "abcd1234");

            Assert.Equal(ExitRunCommand.Failed, code);
            var json = File.ReadAllText(Path.Combine(folder, "exit-run-abcd1234.json"));
            var text = File.ReadAllText(Path.Combine(folder, "exit-run-abcd1234.txt"));
            var record = JsonDocument.Parse(json).RootElement;

            // The IDs made before the failure, and where it failed.
            foreach (var role in new[] { "seller", "buyer", "buyer2" })
                Assert.StartsWith("participant:", record.GetProperty("ids").GetProperty(role + "Sub").GetString());
            var c02 = record.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "C02");
            Assert.Equal("failed", c02.GetProperty("result").GetString());
            Assert.Equal(2, c02.GetProperty("step").GetInt32());
            Assert.Equal("UpdateProfile", c02.GetProperty("route").GetString());
            Assert.Equal(500, c02.GetProperty("status").GetInt32());

            // Clean-up still revoked the three keys, each with its own key in the body.
            var revokes = engine.Sent.Where(s => s.Path == "/auth/revoke").ToList();
            Assert.Equal(3, revokes.Count);
            Assert.Equal(keys.Order(), revokes.Select(r => JsonDocument.Parse(r.Body!).RootElement.GetProperty("apiKey").GetString()!).Order());

            Assert.Equal(3, keys.Count);
            foreach (var value in keys.Append(readSecret).Append(writeSecret).Append("https://receiver.example.com").Append("receiver.example.com"))
            {
                Assert.DoesNotContain(value, json, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(value, printed.ToString(), StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheScrub_WithholdsEachValue_TheLongestFirst()
    {
        var withheld = new Withheld();
        withheld.Add("https://receiver.example.com");
        withheld.Add("https://receiver.example.com/in/write-secret-0123456789/abcd1234/buyer");
        withheld.Add("write-secret-0123456789");
        var text = withheld.Scrub("posted to https://receiver.example.com/in/write-secret-0123456789/abcd1234/buyer and write-secret-0123456789");
        Assert.Equal($"posted to {Withheld.Mark} and {Withheld.Mark}", text);
    }

    private static HttpResponseMessage Registered(List<string> keys)
    {
        var key = "dlw_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant() + "_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        lock (keys)
            keys.Add(key);
        return StubEngine.Status(201, body: JsonSerializer.Serialize(new { sub = "participant:" + Guid.NewGuid(), displayName = "x", apiKey = key }));
    }
}

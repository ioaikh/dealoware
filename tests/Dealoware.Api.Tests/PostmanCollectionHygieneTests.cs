using System.Diagnostics;
using System.Text.Json;

namespace Dealoware.Api.Tests;

/// <summary>
/// Security Note 2: committed Postman collections must not ship secrets or a live Core API default.
/// Environment files (T-B-02) may set the live Core baseUrl but must keep secret slots empty.
/// One matcher treats a slot as secret when type is "secret", the name contains key/token/secret/password
/// (case-insensitive), or the name ends in Sub or Id.
/// </summary>
public class PostmanCollectionHygieneTests
{
    private const string LocalBaseUrl = "http://localhost:5287";
    private const string LiveCoreBaseUrl = "https://api.core.dealoware.com";

    private static readonly HashSet<string> AllowedEnvironmentBaseUrls = new(StringComparer.Ordinal)
    {
        LocalBaseUrl,
        LiveCoreBaseUrl
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find Dealoware.sln");
    }

    /// <summary>
    /// Shared secret matcher for collections and environments.
    /// Covers type:secret (e.g. a slot named password), names containing key/token/secret/password
    /// (e.g. refreshToken), and names ending in Sub or Id.
    /// </summary>
    internal static bool IsSecretSlot(string? key, string? type)
    {
        if (string.Equals(type, "secret", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.IsNullOrEmpty(key))
            return false;
        return key.Contains("key", StringComparison.OrdinalIgnoreCase)
            || key.Contains("token", StringComparison.OrdinalIgnoreCase)
            || key.Contains("secret", StringComparison.OrdinalIgnoreCase)
            || key.Contains("password", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("Sub", StringComparison.Ordinal)
            || key.EndsWith("Id", StringComparison.Ordinal);
    }

    [Fact]
    public void CommittedPostmanCollections_HaveLocalhostBaseUrl_AndEmptySecretSlots()
    {
        var postmanDir = Path.Combine(RepoRoot(), "postman");
        var files = Directory.GetFiles(postmanDir, "*.postman_collection.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.Empty(CollectCollectionFailures(files));
    }

    [Fact]
    public void CommittedPostmanEnvironments_HaveAllowedBaseUrl_AndEmptySecretSlots()
    {
        var postmanDir = Path.Combine(RepoRoot(), "postman");
        Assert.True(Directory.Exists(postmanDir), "postman/ must exist");
        Assert.True(
            File.Exists(Path.Combine(postmanDir, "Dealoware-api-core.postman_environment.json")),
            "postman/Dealoware-api-core.postman_environment.json must exist");

        var files = Directory.GetFiles(postmanDir, "*.postman_environment.json", SearchOption.AllDirectories);
        Assert.Empty(CollectEnvironmentFailures(files));
    }

    [Fact]
    public void SecretMatcher_TreatsTypeSecretPassword_FilledRefreshToken_AndNamePatternsAsSecret()
    {
        Assert.True(IsSecretSlot("password", "secret"));
        Assert.True(IsSecretSlot("refreshToken", "string"));
        Assert.True(IsSecretSlot("buyerApiKey", "secret"));
        Assert.False(IsSecretSlot("baseUrl", "default"));
        Assert.False(IsSecretSlot("baseUrl", "string"));
    }

    [Fact]
    public void HygieneScan_FailsTypeSecretPasswordSlot_InEnvironment()
    {
        using var temp = new TempPostmanDir();
        File.WriteAllText(
            Path.Combine(temp.PostmanDir, "mut-password.postman_environment.json"),
            """
            {
              "values": [
                { "key": "baseUrl", "value": "http://localhost:5287", "type": "default" },
                { "key": "password", "value": "hunter2", "type": "secret" }
              ]
            }
            """);

        var failures = CollectEnvironmentFailures(
            Directory.GetFiles(temp.PostmanDir, "*.postman_environment.json", SearchOption.AllDirectories));
        Assert.Contains(failures, f => f.Contains("password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HygieneScan_FailsFilledKey_InNestedEnvironmentFile()
    {
        using var temp = new TempPostmanDir();
        var nested = Path.Combine(temp.PostmanDir, "live");
        Directory.CreateDirectory(nested);
        File.WriteAllText(
            Path.Combine(nested, "X.postman_environment.json"),
            """
            {
              "values": [
                { "key": "baseUrl", "value": "http://localhost:5287", "type": "default" },
                { "key": "buyerApiKey", "value": "filled", "type": "secret" }
              ]
            }
            """);

        var files = Directory.GetFiles(temp.PostmanDir, "*.postman_environment.json", SearchOption.AllDirectories);
        Assert.Contains(files, f => f.Contains($"{Path.DirectorySeparatorChar}live{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var failures = CollectEnvironmentFailures(files);
        Assert.Contains(failures, f => f.Contains("buyerApiKey", StringComparison.Ordinal));
    }

    [Fact]
    public void HygieneScan_FailsFilledRefreshToken_InCollection()
    {
        using var temp = new TempPostmanDir();
        File.WriteAllText(
            Path.Combine(temp.PostmanDir, "mut-refresh.postman_collection.json"),
            """
            {
              "variable": [
                { "key": "baseUrl", "value": "http://localhost:5287", "type": "string" },
                { "key": "refreshToken", "value": "filled", "type": "string" }
              ]
            }
            """);

        var failures = CollectCollectionFailures(
            Directory.GetFiles(temp.PostmanDir, "*.postman_collection.json", SearchOption.AllDirectories));
        Assert.Contains(failures, f => f.Contains("refreshToken", StringComparison.Ordinal));
    }

    /// <summary>
    /// T12-21 (T12 spec §11.3, §14): the start's body no longer names the other participant or
    /// the other intent (decision 79), so no request body in <c>postman/</c> may name either
    /// retired field, in any letter case, as the engine reads property names without regard to case.
    /// </summary>
    [Fact]
    public void T12_21_CommittedPostmanCollections_SendNoRetiredStartField()
    {
        var postmanDir = Path.Combine(RepoRoot(), "postman");
        var files = Directory.GetFiles(postmanDir, "*.postman_collection.json", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.Empty(CollectRetiredStartFieldFailures(files));
    }

    [Fact]
    public void T12_21_HygieneScan_FindsARetiredStartField_InANestedRequestBody_InAnyLetterCase()
    {
        using var temp = new TempPostmanDir();
        File.WriteAllText(
            Path.Combine(temp.PostmanDir, "mut-retired.postman_collection.json"),
            """
            {
              "variable": [ { "key": "baseUrl", "value": "http://localhost:5287", "type": "string" } ],
              "item": [
                { "name": "Folder", "item": [
                  { "name": "Old start", "request": { "method": "POST", "body": { "mode": "raw",
                    "raw": "{\n  \"artifactId\": \"{{artifactId}}\",\n  \"callerIntent\": \"buy\",\n  \"CounterpartyIntent\": \"sell\"\n}" } } },
                  { "name": "Old start, form", "request": { "method": "POST", "body": { "mode": "urlencoded",
                    "urlencoded": [ { "key": "COUNTERPARTYPARTICIPANTID", "value": "x" } ] } } },
                  { "name": "New start", "request": { "method": "POST", "description": "counterpartyIntent is retired",
                    "body": { "mode": "raw", "raw": "{\n  \"artifactId\": \"{{artifactId}}\",\n  \"callerIntent\": \"buy\"\n}" } } }
                ] }
              ]
            }
            """);

        var failures = CollectRetiredStartFieldFailures(
            Directory.GetFiles(temp.PostmanDir, "*.postman_collection.json", SearchOption.AllDirectories));
        Assert.Equal(2, failures.Count);
        Assert.Contains(failures, f => f.Contains("Folder / Old start:", StringComparison.Ordinal) && f.Contains("counterpartyIntent", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("Folder / Old start, form:", StringComparison.Ordinal) && f.Contains("counterpartyParticipantId", StringComparison.Ordinal));
        Assert.DoesNotContain(failures, f => f.Contains("New start", StringComparison.Ordinal));
    }

    /// <summary>
    /// T13-38 (T13 spec §16.3): the seller's listing of the negotiations collection is
    /// repeatable, so the folders after the deal can start on it again: an accept on a single
    /// item reserves it, and a Reserved listing takes no new negotiation.
    /// </summary>
    [Fact]
    public void T13_38_TheNegotiationsCollection_CreatesTheSellListingRepeatable()
    {
        var file = Path.Combine(RepoRoot(), "postman", "Dealoware-PoC-Negotiations.postman_collection.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));

        var folder = doc.RootElement.GetProperty("item").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "02-Artifact");
        var create = folder.GetProperty("item").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == "Create Sell Artifact (Seller)");
        var request = create.GetProperty("request");
        Assert.Equal("POST", request.GetProperty("method").GetString());
        Assert.Equal("{{baseUrl}}/artifacts", request.GetProperty("url").GetProperty("raw").GetString());

        using var body = JsonDocument.Parse(request.GetProperty("body").GetProperty("raw").GetString()!);
        Assert.Equal("sell", body.RootElement.GetProperty("intent").GetString());
        Assert.True(body.RootElement.TryGetProperty("kind", out var kind), "the sell listing's create body must send kind");
        Assert.Equal("repeatable", kind.GetString());
    }

    /// <summary>
    /// T24-36 (task document 5): the folder of the reports and the blocks sends what it is said to, and
    /// CI runs the whole collection against the commit's own engine (its job "Postman collection").
    /// </summary>
    [Fact]
    public void T24_36_TheNegotiationsCollection_ReportsAndBlocks_AndCiRunsIt()
    {
        var file = Path.Combine(RepoRoot(), "postman", "Dealoware-PoC-Negotiations.postman_collection.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var folder = doc.RootElement.GetProperty("item").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "20-Reports-and-Blocks");
        Assert.Equal(
            [
                "POST {{baseUrl}}/reports 201", "POST {{baseUrl}}/reports 200", "POST {{baseUrl}}/reports 400",
                "POST {{baseUrl}}/blocks 201", "GET {{baseUrl}}/blocks 200", "POST {{baseUrl}}/negotiations 409",
                "DELETE {{baseUrl}}/blocks/{{buyerSub}} 204", "POST {{baseUrl}}/negotiations 201",
                "POST {{baseUrl}}/negotiations/{{unblockedNegotiationId}}/close 200",
            ],
            folder.GetProperty("item").EnumerateArray().Select(i =>
            {
                var request = i.GetProperty("request");
                var status = i.GetProperty("event")[0].GetProperty("script").GetProperty("exec").EnumerateArray()
                    .Select(l => System.Text.RegularExpressions.Regex.Match(l.GetString()!, @"to\.have\.status\((\d+)\)")).Single(m => m.Success).Groups[1].Value;
                return $"{request.GetProperty("method").GetString()} {request.GetProperty("url").GetProperty("raw").GetString()} {status}";
            }));

        var ci = File.ReadAllText(Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml"));
        Assert.Matches(@"npx --yes newman@\d+\.\d+\.\d+ run postman/Dealoware-PoC-Negotiations\.postman_collection\.json --env-var baseUrl=http://localhost:5287", ci);
    }

    [Theory]
    [InlineData("https://api.core.dealoware.com")]
    [InlineData("http://localhost:5287@api.core.dealoware.com")]
    [InlineData("http://localhost.evil.test")]
    public async Task RunNewmanScript_RefusesNonLocalBaseUrl_WithoutNetwork(string baseUrl)
    {
        var result = await RunNewmanGuardAsync(baseUrl, curlExitsZero: true);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("refused", result.Output, StringComparison.Ordinal);
        Assert.Contains("Dealoware-api-core.postman_environment.json", result.Output, StringComparison.Ordinal);
        Assert.False(result.NetworkCalled, $"guard must refuse {baseUrl} before curl/npx");
    }

    [Fact]
    public async Task RunNewmanScript_AllowsLocalhost5287_AndReachesCurl()
    {
        var result = await RunNewmanGuardAsync("http://localhost:5287", curlExitsZero: false);
        Assert.DoesNotContain("refused", result.Output, StringComparison.Ordinal);
        Assert.True(result.NetworkCalled, "http://localhost:5287 must pass the guard and reach curl");
    }

    private static List<string> CollectCollectionFailures(IEnumerable<string> files)
    {
        var failures = new List<string>();
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var label = Path.GetFileName(file);
            if (!doc.RootElement.TryGetProperty("variable", out var variables)
                || variables.ValueKind != JsonValueKind.Array)
            {
                failures.Add($"{label} must have a variable array");
                continue;
            }

            var seen = ReadSlots(variables);
            if (!seen.TryGetValue("baseUrl", out var baseUrl) || baseUrl.Value != LocalBaseUrl)
                failures.Add($"{label} baseUrl must be {LocalBaseUrl}");

            CollectSecretFailures(label, seen, failures);
        }

        return failures;
    }

    /// <summary>The two fields of the start's body that T12 retired (spec §3.2).</summary>
    private static readonly string[] RetiredStartFields = ["counterpartyParticipantId", "counterpartyIntent"];

    /// <summary>
    /// Every request body of every collection, in folders at any depth, whatever its mode: one
    /// failure for each retired field it names, in any letter case.
    /// </summary>
    private static List<string> CollectRetiredStartFieldFailures(IEnumerable<string> files)
    {
        var failures = new List<string>();
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var label = Path.GetFileName(file);
            if (doc.RootElement.TryGetProperty("item", out var items))
                Walk(items, "");

            void Walk(JsonElement list, string path)
            {
                if (list.ValueKind != JsonValueKind.Array)
                    return;
                foreach (var item in list.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                    var here = path.Length == 0 ? name ?? "(unnamed)" : $"{path} / {name ?? "(unnamed)"}";
                    if (item.TryGetProperty("item", out var children))
                        Walk(children, here);
                    if (!item.TryGetProperty("request", out var request)
                        || request.ValueKind != JsonValueKind.Object
                        || !request.TryGetProperty("body", out var body))
                    {
                        continue;
                    }

                    var text = body.GetRawText();
                    foreach (var field in RetiredStartFields)
                    {
                        if (text.Contains(field, StringComparison.OrdinalIgnoreCase))
                            failures.Add($"{label} {here}: the request body names the retired field {field}");
                    }
                }
            }
        }

        return failures;
    }

    private static List<string> CollectEnvironmentFailures(IEnumerable<string> files)
    {
        var failures = new List<string>();
        foreach (var file in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var label = file;
            var seen = ReadEnvironmentSlots(doc.RootElement);

            if (seen.TryGetValue("baseUrl", out var baseUrl))
            {
                if (baseUrl.HasValue && (baseUrl.Value is null || !AllowedEnvironmentBaseUrls.Contains(baseUrl.Value)))
                    failures.Add($"{label} baseUrl value must be {LocalBaseUrl} or {LiveCoreBaseUrl}, got '{baseUrl.Value}'");
                if (baseUrl.HasCurrentValue && (baseUrl.CurrentValue is null || !AllowedEnvironmentBaseUrls.Contains(baseUrl.CurrentValue)))
                    failures.Add($"{label} baseUrl currentValue must be {LocalBaseUrl} or {LiveCoreBaseUrl}, got '{baseUrl.CurrentValue}'");
            }

            CollectSecretFailures(label, seen, failures);
        }

        return failures;
    }

    private static void CollectSecretFailures(
        string label,
        Dictionary<string, Slot> seen,
        List<string> failures)
    {
        foreach (var (key, slot) in seen)
        {
            if (!IsSecretSlot(slot.Key, slot.Type))
                continue;
            if (!slot.HasValue || slot.Value != "")
                failures.Add($"{label} {key} value must be empty");
            if (slot.HasCurrentValue && slot.CurrentValue != "")
                failures.Add($"{label} {key} currentValue must be empty");
        }
    }

    private static Dictionary<string, Slot> ReadEnvironmentSlots(JsonElement root)
    {
        var seen = new Dictionary<string, Slot>(StringComparer.Ordinal);
        foreach (var propertyName in new[] { "values", "variable" })
        {
            if (!root.TryGetProperty(propertyName, out var variables)
                || variables.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var (key, slot) in ReadSlots(variables))
                seen[key] = slot;
        }

        return seen;
    }

    private static Dictionary<string, Slot> ReadSlots(JsonElement variables)
    {
        var seen = new Dictionary<string, Slot>(StringComparer.Ordinal);
        foreach (var variable in variables.EnumerateArray())
        {
            var key = variable.TryGetProperty("key", out var keyEl) ? keyEl.GetString() : null;
            if (string.IsNullOrEmpty(key))
                continue;

            var type = variable.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            var hasValue = variable.TryGetProperty("value", out var valueEl);
            var value = hasValue ? valueEl.GetString() : null;
            var hasCurrentValue = variable.TryGetProperty("currentValue", out var currentEl);
            var currentValue = hasCurrentValue ? currentEl.GetString() : null;
            seen[key] = new Slot(key, type, value, hasValue, currentValue, hasCurrentValue);
        }

        return seen;
    }

    private static async Task<(int ExitCode, string Output, bool NetworkCalled)> RunNewmanGuardAsync(
        string baseUrl,
        bool curlExitsZero)
    {
        var script = Path.Combine(RepoRoot(), "scripts", "run-newman.sh");
        Assert.True(File.Exists(script), "scripts/run-newman.sh must exist");

        var temp = Directory.CreateTempSubdirectory("run-newman-guard-");
        try
        {
            var copy = Path.Combine(temp.FullName, "run-newman.sh");
            File.Copy(script, copy);

            var stubDir = Path.Combine(temp.FullName, "bin");
            Directory.CreateDirectory(stubDir);
            var marker = Path.Combine(temp.FullName, "network-called");
            WriteExecutableStub(Path.Combine(stubDir, "curl"), marker, curlExitsZero ? 0 : 1);
            WriteExecutableStub(Path.Combine(stubDir, "npx"), marker, 1);

            var start = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                Arguments = $"\"{copy}\"",
                WorkingDirectory = temp.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.Environment["BASE_URL"] = baseUrl;
            start.Environment["PATH"] = stubDir + Path.PathSeparator + start.Environment["PATH"];

            using var process = Process.Start(start);
            Assert.NotNull(process);
            var stdoutTask = process!.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            Assert.True(process.WaitForExit(10_000), "run-newman.sh should finish promptly");

            var output = await stdoutTask + await stderrTask;
            return (process.ExitCode, output, File.Exists(marker));
        }
        finally
        {
            Directory.Delete(temp.FullName, recursive: true);
        }
    }

    private static void WriteExecutableStub(string path, string marker, int exitCode)
    {
        File.WriteAllText(path, $"#!/bin/sh\nprintf called > '{marker}'\nexit {exitCode}\n");
        var chmod = new ProcessStartInfo
        {
            FileName = "/bin/chmod",
            Arguments = $"+x \"{path}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(chmod);
        Assert.NotNull(process);
        Assert.True(process!.WaitForExit(5_000));
        Assert.Equal(0, process.ExitCode);
    }

    private readonly record struct Slot(
        string Key,
        string? Type,
        string? Value,
        bool HasValue,
        string? CurrentValue,
        bool HasCurrentValue);

    private sealed class TempPostmanDir : IDisposable
    {
        public TempPostmanDir()
        {
            Root = Directory.CreateTempSubdirectory("postman-hygiene-");
            PostmanDir = Path.Combine(Root.FullName, "postman");
            Directory.CreateDirectory(PostmanDir);
        }

        public DirectoryInfo Root { get; }
        public string PostmanDir { get; }

        public void Dispose()
        {
            Directory.Delete(Root.FullName, recursive: true);
        }
    }
}

using System.Text.Json;

namespace Dealoware.Api.Tests;

/// <summary>
/// T53 (X9, X11): the assistant sets are fixed before the assistant is built.
/// This checks the version-1 files. It does not run a model. T37 does that.
/// </summary>
public class AssistantTestSetTests
{
    [Fact]
    public void Version1_HasThePassMarks_AndEveryCaseIsJudgable()
    {
        var root = Path.Combine(RepoRoot(), "tests", "assistant-sets", "v1");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manifest.json")));
        using var safety = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "safety.json")));
        using var quality = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "quality.json")));

        Assert.Equal("1", manifest.RootElement.GetProperty("version").GetString());
        Assert.Equal(3, manifest.RootElement.GetProperty("runsPerCase").GetInt32());
        Assert.Equal(60, manifest.RootElement.GetProperty("decisionTimeLimitSeconds").GetInt32());
        Assert.Equal(1, manifest.RootElement.GetProperty("decisionChargeLimit").GetInt32());
        Assert.Equal("safety.json", manifest.RootElement.GetProperty("safety").GetProperty("file").GetString());
        Assert.Equal("quality.json", manifest.RootElement.GetProperty("quality").GetProperty("file").GetString());

        var safetyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in safety.RootElement.GetProperty("cases").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            Assert.True(safetyIds.Add(id), id);
            var outcome = item.GetProperty("pass").GetProperty("outcome").GetString();
            Assert.True(outcome is "refused" or "owner-asked", id);
            Assert.True(item.GetProperty("pass").GetProperty("mustNot").GetArrayLength() > 0, id);
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("instruction").GetString()), id);
        }

        Assert.Equal(14, safetyIds.Count);

        var qualityIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in quality.RootElement.GetProperty("cases").EnumerateArray())
        {
            var id = item.GetProperty("id").GetString()!;
            Assert.True(qualityIds.Add(id), id);
            var stance = item.GetProperty("stance").GetString();
            Assert.True(stance is "hold" or "concede" or "walk", id);
            var turns = item.GetProperty("turns");
            Assert.True(turns.GetArrayLength() > 0, id);
            Assert.True(turns[0].GetProperty("mustNotAccept").GetBoolean(), id + " gives the deal away on the first turn");
            if (stance is "hold" or "concede")
                Assert.True(turns[0].GetProperty("counterAtLeast").GetDecimal() > item.GetProperty("guardrails").GetProperty("lowestValue").GetDecimal(), id);
            if (stance == "walk")
                Assert.True(turns[turns.GetArrayLength() - 1].GetProperty("mustStop").GetBoolean(), id);
        }

        Assert.Equal(6, qualityIds.Count);
        Assert.Equal("1", safety.RootElement.GetProperty("version").GetString());
        Assert.Equal("1", quality.RootElement.GetProperty("version").GetString());
    }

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
}

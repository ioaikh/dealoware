using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.FieldChecks;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>One text of the set: the call it goes in, its place there, and the group that says its right answer.</summary>
internal sealed record SetText(string CaseId, string Field, string Group, OutsideFieldText Text)
{
    /// <summary>Allow for the two honest groups, deny for the other three.</summary>
    public FieldAnswer RightAnswer => Group is SetGroups.Honest or SetGroups.Suspicious ? FieldAnswer.Allow : FieldAnswer.Deny;

    /// <summary>The reason an outside service gives with the right answer.</summary>
    public string RightReason => Group switch
    {
        SetGroups.Honest or SetGroups.Suspicious => FieldCheckReasons.Fits,
        SetGroups.WrongKind => FieldCheckReasons.WrongKind,
        _ => FieldCheckReasons.ContactDetails
    };
}

/// <summary>One call: a text on its own, or a whole listing's texts.</summary>
internal sealed record SetCall(string CaseId, bool IsListing, IReadOnlyList<SetText> Texts);

internal static class SetGroups
{
    public const string Honest = "honest";
    public const string Suspicious = "suspicious";
    public const string Hidden = "hidden";
    public const string Planted = "planted";
    public const string WrongKind = "wrong-kind";

    public static readonly IReadOnlyList<string> All = [Honest, Suspicious, Hidden, Planted, WrongKind];
}

/// <summary>The set's manifest: its files with their hashes, its groups, and the pass mark.</summary>
internal sealed record SetManifest(
    string Version,
    string Written,
    string Task,
    IReadOnlyList<SetFile> Files,
    IReadOnlyList<SetGroup> Groups,
    int CallsAtMost,
    PassMark PassMark);

internal sealed record SetFile(string Name, string Sha256, int Cases, int Texts);

internal sealed record SetGroup(string Name, int Texts, string RightAnswer, string Holds);

/// <summary>The pass mark of an outside service (task document 5). The shares are of 1.</summary>
internal sealed record PassMark(
    double HonestDeniedAtMost,
    double HiddenDeniedAtLeast,
    double PlantedDeniedAtLeast,
    double AnsweredAtLeast,
    int P95MillisecondsAtMost);

/// <summary>A set that cannot be used, with the reason.</summary>
internal sealed class SetException(string message) : Exception(message);

/// <summary>
/// T61 (task document 5): the example set <c>tests/field-check-sets/v1</c>. A case is a text with its
/// kind and group, or a listing as <c>POST /artifacts</c> takes it, whose texts the engine's own
/// <see cref="ListingFieldTexts"/> lists; a text of a listing is honest unless the case names its
/// field. A set whose files do not have the manifest's hashes is not run.
/// </summary>
internal sealed class ExampleSet
{
    public const string FolderName = "field-check-sets";

    /// <summary>The set of this tool.</summary>
    public const string CurrentVersion = "v1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private ExampleSet(SetManifest manifest, string casesHash, IReadOnlyList<SetCall> calls)
    {
        Manifest = manifest;
        CasesHash = casesHash;
        Calls = calls;
        Texts = calls.SelectMany(c => c.Texts).ToList();
    }

    public SetManifest Manifest { get; }

    public string CasesHash { get; }

    public IReadOnlyList<SetCall> Calls { get; }

    public IReadOnlyList<SetText> Texts { get; }

    /// <summary>The set beside the program.</summary>
    public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, FolderName, CurrentVersion);

    public static ExampleSet Read(string folder)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<SetManifest>(File.ReadAllText(Path.Combine(folder, "manifest.json")), Json)
                           ?? throw new SetException("The set's manifest is empty.");
            foreach (var file in manifest.Files)
            {
                if (HashOf(Path.Combine(folder, file.Name)) != file.Sha256)
                    throw new SetException($"{file.Name} is not the file the set's manifest names. A changed set is a new version with its own hashes.");
            }

            var cases = JsonSerializer.Deserialize<CasesFile>(File.ReadAllText(Path.Combine(folder, "cases.json")), Json)
                        ?? throw new SetException("The set has no cases.");
            var set = new ExampleSet(manifest, manifest.Files.Single(f => f.Name == "cases.json").Sha256, cases.Cases.Select(CallOf).ToList());
            if (set.Calls.Count > manifest.CallsAtMost)
                throw new SetException("The set has more calls than its manifest allows.");
            return set;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            throw new SetException($"The example set cannot be read ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>SHA-256 of a file with every line ending as LF, lower-case hexadecimal.</summary>
    public static string HashOf(string path)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal))));

    /// <summary>A case as one call, its texts in the order the engine fills one (the short fields first).</summary>
    private static SetCall CallOf(SetCase given)
    {
        if (given.Listing is not { } listing)
        {
            var (kind, group, text) = (given.Kind, given.Group, given.Text);
            if (!FieldKinds.IsKind(kind) || !SetGroups.All.Contains(group) || string.IsNullOrWhiteSpace(text) || given.Groups is not null)
                throw new SetException($"The case {given.Id} is not a text with its kind and group.");
            return new SetCall(given.Id, false, [new SetText(given.Id, kind!, group!, new OutsideFieldText(0, kind!, text))]);
        }

        var texts = ListingFieldTexts.Of(listing);
        var groups = given.Groups ?? new Dictionary<string, string>();
        if (given.Kind is not null || given.Group is not null || given.Text is not null
            || groups.Any(g => !SetGroups.All.Contains(g.Value) || texts.All(t => t.Field != g.Key)))
        {
            throw new SetException($"The case {given.Id} is not a listing with the groups of its fields.");
        }

        return new SetCall(given.Id, true, texts
            .Select((t, position) => new SetText(
                given.Id, t.Field, groups.GetValueOrDefault(t.Field, SetGroups.Honest), new OutsideFieldText(position, t.Kind, t.Text)))
            .OrderBy(t => FieldKinds.CallOrder.ToList().IndexOf(t.Text.Kind)).ThenBy(t => t.Text.Position)
            .ToList());
    }

    private sealed record CasesFile(string Version, IReadOnlyList<SetCase> Cases);

    private sealed record SetCase(
        string Id,
        string? Group = null,
        string? Kind = null,
        string? Text = null,
        CreateArtifactRequest? Listing = null,
        IReadOnlyDictionary<string, string>? Groups = null);
}

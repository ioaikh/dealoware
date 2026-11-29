using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dealoware.SearchProof;

/// <summary>
/// The proof's output folder. Each mode writes one JSON file there; the record (<c>record.md</c>)
/// is made from them. The caller's key is kept in a file of its own, read by the run and the
/// writes, and never copied into the record.
/// </summary>
public sealed class ProofFiles
{
    public const string Make = "make.json";
    public const string Counts = "counts.json";
    public const string Cursors = "cursors.json";
    public const string Run = "run.json";
    public const string Calls = "calls.json";
    public const string Plans = "plans.json";
    public const string Writes = "writes.json";
    public const string Machine = "machine.json";
    public const string Record = "record.md";
    public const string CallerKey = "caller.key";

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public string Directory { get; }

    public ProofFiles(string directory)
    {
        Directory = Path.GetFullPath(directory);
        if (InsideGitWorkTree(Directory) is { } root)
            throw new ProofException($"The output folder is inside the git work tree at {root}: choose one outside any repository, so no key or output is committed.");
        System.IO.Directory.CreateDirectory(Directory);
    }

    /// <summary>The root of the git work tree that holds <paramref name="directory"/>, or null.</summary>
    public static string? InsideGitWorkTree(string directory)
    {
        for (var dir = new DirectoryInfo(directory); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (System.IO.Directory.Exists(git) || File.Exists(git))
                return dir.FullName;
        }

        return null;
    }

    public string PathOf(string name) => Path.Combine(Directory, name);

    public bool Exists(string name) => File.Exists(PathOf(name));

    public async Task WriteAsync<T>(string name, T value)
    {
        var temporary = PathOf(name + ".tmp");
        await using (var stream = File.Create(temporary))
            await JsonSerializer.SerializeAsync(stream, value, Json);
        File.Move(temporary, PathOf(name), overwrite: true);
    }

    public async Task<T> ReadAsync<T>(string name)
    {
        if (!Exists(name))
            throw new ProofException($"{name} is missing in the output folder: run its mode first.");
        await using var stream = File.OpenRead(PathOf(name));
        return await JsonSerializer.DeserializeAsync<T>(stream, Json)
               ?? throw new ProofException($"{name} is empty.");
    }

    public async Task<T?> ReadIfExistsAsync<T>(string name) where T : class
        => Exists(name) ? await ReadAsync<T>(name) : null;
}

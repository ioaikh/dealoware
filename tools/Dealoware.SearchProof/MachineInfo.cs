using System.Runtime.InteropServices;
using System.Text.Json;

namespace Dealoware.SearchProof;

/// <summary>The machine, the container and PostgreSQL, as the record names them (spec §13.4, §13.8 item 2).</summary>
public sealed record MachineResult
{
    public required string Processor { get; init; }
    public required int LogicalProcessors { get; init; }
    public required long MemoryBytes { get; init; }
    public required string OperatingSystem { get; init; }
    public required string Disk { get; init; }
    public required string DiskRead { get; init; }
    public required string CacheEmptied { get; init; }
    public required string ToolCommit { get; init; }
    public required string EngineCommit { get; init; }

    /// <summary>The search settings the script gave the engine it started (spec §10.2): places and work_mem.</summary>
    public required string EngineSearchSettings { get; init; }
    public required Dictionary<string, string> Container { get; init; }
    public required string SharedMemory { get; init; }
    public required string PostgresVersion { get; init; }
    public required Dictionary<string, string> PostgresSettings { get; init; }
}

/// <summary>
/// <c>machine</c>: the facts the record names about where the proof ran. The processor, the
/// memory and the operating system are read here; the disk, how the cache was emptied, the
/// commits and the container's limits are given by the script that ran the proof, which reads
/// them from the machine and from <c>docker inspect</c>. No host name, account or address is kept.
/// </summary>
public static class MachineInfo
{
    /// <summary>The settings named in the record whatever their source, besides every one not at its default.</summary>
    public static readonly IReadOnlyList<string> NamedSettings =
    [
        "shared_buffers", "shared_memory_size", "dynamic_shared_memory_type", "huge_pages", "work_mem", "maintenance_work_mem",
        "effective_cache_size", "max_connections", "max_parallel_workers_per_gather", "max_worker_processes", "random_page_cost",
        "jit", "ssl", "default_statistics_target", "autovacuum"
    ];

    /// <summary>Settings whose values name files or places on the machine: shown as set, not by value.</summary>
    private static readonly HashSet<string> PathSettings = new(StringComparer.Ordinal)
    {
        "ssl_cert_file", "ssl_key_file", "ssl_ca_file", "data_directory", "config_file", "hba_file", "ident_file",
        "listen_addresses", "unix_socket_directories", "log_directory", "external_pid_file"
    };

    public static async Task<MachineResult> ReadAsync(
        ProofDatabase database, IReadOnlyDictionary<string, string> options, ProofFiles files, CancellationToken cancellationToken)
    {
        string Option(string name) => options.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v : "(not given)";

        await using var connection = await database.OpenAsync(cancellationToken);
        var version = await ProofDatabase.ScalarAsync<string>(connection, "SELECT version()", cancellationToken);
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in await ProofDatabase.RowsAsync(connection,
                     "SELECT name, setting, coalesce(unit, ''), source FROM pg_settings WHERE source NOT IN ('default', 'override') OR name = ANY(@n) ORDER BY name",
                     cancellationToken, ("n", NamedSettings.ToArray())))
        {
            var name = (string)row[0]!;
            var value = PathSettings.Contains(name) ? "(set)" : $"{row[1]}{(((string)row[2]!).Length > 0 ? " × " + row[2] : "")}";
            settings[name] = $"{value} (source: {row[3]})";
        }

        var result = new MachineResult
        {
            Processor = Processor(),
            LogicalProcessors = Environment.ProcessorCount,
            MemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            OperatingSystem = RuntimeInformation.OSDescription,
            Disk = Option("disk"),
            DiskRead = Option("disk-read"),
            CacheEmptied = Option("cache"),
            ToolCommit = Option("tool-commit"),
            EngineCommit = Option("engine-commit"),
            EngineSearchSettings = Option("engine-search"),
            Container = options.TryGetValue("container", out var inspect) && File.Exists(inspect) ? Container(await File.ReadAllTextAsync(inspect, cancellationToken)) : [],
            SharedMemory = Option("shm"),
            PostgresVersion = version,
            PostgresSettings = settings
        };
        await files.WriteAsync(ProofFiles.Machine, result);
        return result;
    }

    private static string Processor()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                if (key?.GetValue("ProcessorNameString") is string name)
                    return name.Trim();
            }

            if (File.Exists("/proc/cpuinfo"))
            {
                var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                if (line is not null)
                    return line[(line.IndexOf(':') + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }

        return RuntimeInformation.ProcessArchitecture.ToString();
    }

    /// <summary>The container's limits from <c>docker inspect</c>: processors, memory, swap, shared memory, the image and the data's mount.</summary>
    public static Dictionary<string, string> Container(string inspectJson)
    {
        using var json = JsonDocument.Parse(inspectJson);
        var root = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement[0] : json.RootElement;
        var host = root.GetProperty("HostConfig");
        var result = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["image"] = root.GetProperty("Config").GetProperty("Image").GetString() ?? "",
            ["processors"] = (host.GetProperty("NanoCpus").GetInt64() / 1e9).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["memory bytes"] = host.GetProperty("Memory").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["memory and swap bytes"] = host.GetProperty("MemorySwap").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["shared memory bytes"] = host.GetProperty("ShmSize").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        foreach (var mount in root.GetProperty("Mounts").EnumerateArray())
        {
            if (mount.GetProperty("Destination").GetString() == "/var/lib/postgresql/data")
                result["data"] = $"{mount.GetProperty("Type").GetString()} {(mount.TryGetProperty("Name", out var n) ? n.GetString() : "")}".Trim();
        }

        return result;
    }
}

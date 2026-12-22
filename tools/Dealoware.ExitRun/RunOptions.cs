using System.Net;
using System.Text.RegularExpressions;

namespace Dealoware.ExitRun;

/// <summary>
/// T19 (task document 2.1): the tool's arguments. The receiver's two secrets come from
/// environment variables only, never from arguments or files in the repository.
/// </summary>
internal sealed partial record RunOptions(
    Uri Engine,
    string ExpectVersion,
    Uri Receiver,
    string? OwnerOk,
    string RecordFolder,
    string WriteSecret,
    string ReadSecret)
{
    public const string WriteSecretVariable = "DEALOWARE_EXIT_RUN_WRITE_SECRET";
    public const string ReadSecretVariable = "DEALOWARE_EXIT_RUN_READ_SECRET";

    public const string Usage =
        "Usage: Dealoware.ExitRun --engine <base URL> --expect-version <short hash> --receiver <base URL> "
        + "--owner-ok \"<where and when the owner gave the OK>\" --record <folder>\n"
        + "The receiver's secrets are read from " + WriteSecretVariable + " and " + ReadSecretVariable + ".";

    /// <summary>The options the arguments and the environment give, or why they give none.</summary>
    public static (RunOptions? Options, string? Error) Parse(IReadOnlyList<string> args, Func<string, string?> environment)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] known = ["--engine", "--expect-version", "--receiver", "--owner-ok", "--record"];
        for (var i = 0; i < args.Count; i++)
        {
            var name = args[i];
            if (!known.Contains(name, StringComparer.Ordinal))
                return (null, "An unknown argument was given; the known ones are " + string.Join(", ", known) + ".");
            if (i + 1 >= args.Count)
                return (null, $"{name} needs a value.");
            if (!values.TryAdd(name, args[++i]))
                return (null, $"{name} is given twice.");
        }

        foreach (var required in new[] { "--engine", "--expect-version", "--receiver", "--record" })
        {
            if (!values.TryGetValue(required, out var given) || string.IsNullOrWhiteSpace(given))
                return (null, $"{required} is required.");
        }

        if (!Uri.TryCreate(values["--engine"], UriKind.Absolute, out var engine)
            || (engine.Scheme != Uri.UriSchemeHttps && engine.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(engine.Query) || !string.IsNullOrEmpty(engine.Fragment)
            || !string.IsNullOrEmpty(engine.UserInfo))
        {
            return (null, "--engine must be an http or https base address, with no query.");
        }

        if (!Uri.TryCreate(values["--receiver"], UriKind.Absolute, out var receiver)
            || receiver.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(receiver.Query) || !string.IsNullOrEmpty(receiver.Fragment)
            || !string.IsNullOrEmpty(receiver.UserInfo))
        {
            return (null, "--receiver must be an https base address, with no query.");
        }

        var writeSecret = environment(WriteSecretVariable);
        var readSecret = environment(ReadSecretVariable);
        if (!IsSecret(writeSecret))
            return (null, $"{WriteSecretVariable} must hold at least 16 characters, each a letter, a digit, '-' or '_'.");
        if (!IsSecret(readSecret))
            return (null, $"{ReadSecretVariable} must hold at least 16 characters, each a letter, a digit, '-' or '_'.");
        if (string.Equals(writeSecret, readSecret, StringComparison.Ordinal))
            return (null, "The receiver's write and read secrets must differ.");

        values.TryGetValue("--owner-ok", out var ownerOk);
        return (new RunOptions(
            Trimmed(engine),
            values["--expect-version"].Trim(),
            Trimmed(receiver),
            string.IsNullOrWhiteSpace(ownerOk) ? null : ownerOk.Trim(),
            values["--record"],
            writeSecret!,
            readSecret!), null);
    }

    /// <summary>A base address without its trailing slash, so paths join with one.</summary>
    private static Uri Trimmed(Uri uri) => new(uri.GetLeftPart(UriPartial.Path).TrimEnd('/'));

    private static bool IsSecret(string? value) => value is not null && SecretForm().IsMatch(value);

    [GeneratedRegex("^[A-Za-z0-9_-]{16,200}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretForm();
}

/// <summary>
/// T19 (task document 2.1): the live guard. For an engine that is not a local one, the tool does
/// not start without the owner's OK, nor without a short commit hash to expect; for any engine it
/// stops before its first write unless <c>GET /health/ready</c> answers 200 with that version.
/// </summary>
internal static partial class LiveGuard
{
    /// <summary>A loopback name or address: a developer's own engine, or the test's.</summary>
    public static bool IsLocal(Uri engine)
    {
        var host = engine.IdnHost.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>Why the run may not start at all (nothing is sent), or null.</summary>
    public static string? StartRefusal(RunOptions options)
    {
        // The receiver is never the engine itself nor under Dealoware's own names (task document
        // 2.3: the engine refuses such an address anyway, and its secrets must not reach them).
        var receiverHost = options.Receiver.IdnHost.TrimEnd('.');
        if (string.Equals(receiverHost, options.Engine.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
            return "The receiver's host is the engine's: the receiver must be an address of its own. Nothing was sent.";
        if (string.Equals(receiverHost, "dealoware.com", StringComparison.OrdinalIgnoreCase)
            || receiverHost.EndsWith(".dealoware.com", StringComparison.OrdinalIgnoreCase))
        {
            return "The receiver's host is under dealoware.com, which the engine never delivers to. Nothing was sent.";
        }

        if (IsLocal(options.Engine))
        {
            return VersionToken().IsMatch(options.ExpectVersion)
                ? null
                : "--expect-version must be the version the engine's /health/ready answers.";
        }

        if (options.OwnerOk is null)
            return "The engine is not a local one: the run writes to its database, so it needs the owner's recorded OK (--owner-ok). Nothing was sent.";
        if (options.Engine.Scheme != Uri.UriSchemeHttps)
            return "The engine is not a local one: its address must be https. Nothing was sent.";
        if (!ShortHash().IsMatch(options.ExpectVersion))
            return "--expect-version must be the released engine's short commit hash (7 hex characters). Nothing was sent.";
        return null;
    }

    /// <summary>Whether a version is a released engine's: a short commit hash.</summary>
    public static bool IsShortHash(string? version) => version is not null && ShortHash().IsMatch(version);

    /// <summary>Why the health answer stops the run before its first write, or null.</summary>
    public static string? VersionRefusal(int status, string? version, string expected)
    {
        if (status != 200)
            return $"GET /health/ready answered {status}, not 200.";
        if (!string.Equals(version, expected, StringComparison.Ordinal))
            return $"The engine answers version {Shown(version)}, not the expected {expected}.";
        return null;
    }

    private static string Shown(string? version)
        => version is null ? "(none)" : VersionToken().IsMatch(version) ? version : "(not a version)";

    [GeneratedRegex("^[0-9a-f]{7}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortHash();

    [GeneratedRegex("^[A-Za-z0-9]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionToken();
}

using System.Globalization;
using System.Net;
using Dealoware.Domain.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>The tool's arguments.</summary>
internal sealed record TestOptions
{
    /// <summary>The participant's key of <c>--timing</c>, for the throwaway engine it measures.</summary>
    public const string TimingKeyVariable = "DEALOWARE_FIELD_CHECK_TIMING_KEY";

    public const string Usage = """
        The accuracy test, offline (the answers are the set's own; it proves the tool, not a service):
          dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter terms|jev|model
        The accuracy test, live: it sends the made-up texts of the set to the company, once, and costs money:
          dotnet run --project tools/Dealoware.FieldCheckTest -- --adapter jev|model --live
        The time of a listing's create and edit, on a throwaway engine on this computer:
          dotnet run -c Release --project tools/Dealoware.FieldCheckTest -- --timing --engine http://127.0.0.1:8080 [--pairs 200]
        Each takes --record <folder> for its record; without it: dealoware-field-check-test in your home folder.
        """;

    /// <summary><c>terms</c>, <c>jev</c> or <c>model</c>; null with <see cref="Timing"/>.</summary>
    public string? Adapter { get; private init; }

    public bool Live { get; private init; }

    public bool Timing { get; private init; }

    public Uri? Engine { get; private init; }

    /// <summary>How many usual listings <c>--timing</c> creates and edits; a tenth of it of the largest one.</summary>
    public int Pairs { get; private init; } = 200;

    public string RecordFolder { get; private init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "dealoware-field-check-test");

    public static (TestOptions? Options, string? Error) Parse(IReadOnlyList<string> args)
    {
        string? adapter = null, engine = null, record = null, pairs = null;
        var (live, timing) = (false, false);
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--live" when !live:
                    live = true;
                    break;
                case "--timing" when !timing:
                    timing = true;
                    break;
                case "--adapter" when adapter is null && i + 1 < args.Count:
                    adapter = args[++i];
                    break;
                case "--engine" when engine is null && i + 1 < args.Count:
                    engine = args[++i];
                    break;
                case "--record" when record is null && i + 1 < args.Count:
                    record = args[++i];
                    break;
                case "--pairs" when pairs is null && i + 1 < args.Count:
                    pairs = args[++i];
                    break;
                default:
                    return (null, $"Not understood: {args[i]}");
            }
        }

        var options = new TestOptions();
        if (record is not null)
            options = options with { RecordFolder = record };

        if (timing)
        {
            if (adapter is not null || live)
                return (null, "--timing measures an engine; it takes neither --adapter nor --live.");
            // The measurement creates, edits and removes listings: never on an engine people use.
            if (!Uri.TryCreate(engine, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https")
                || !IPAddress.TryParse(address.Host, out var ip) || !IPAddress.IsLoopback(ip))
            {
                return (null, "--timing needs --engine with the address of an engine on this computer, such as http://127.0.0.1:8080.");
            }

            if (pairs is not null)
            {
                if (!int.TryParse(pairs, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 10 or > 10_000)
                    return (null, "--pairs is a whole number from 10 to 10000.");
                options = options with { Pairs = count };
            }

            return (options with { Timing = true, Engine = address }, null);
        }

        if (engine is not null || pairs is not null)
            return (null, "--engine and --pairs are for --timing.");
        if (adapter is not (FieldCheckAdapters.Terms or FieldCheckAdapters.Jev or FieldCheckAdapters.Model))
            return (null, "--adapter is terms, jev or model.");
        if (live && adapter == FieldCheckAdapters.Terms)
            return (null, "The term list is the engine's own; there is nothing to send, so it takes no --live.");
        return (options with { Adapter = adapter, Live = live }, null);
    }
}

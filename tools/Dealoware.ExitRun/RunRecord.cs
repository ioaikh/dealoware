using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Dealoware.ExitRun;

/// <summary>
/// T19 (task document 2.1, 2.8): what must never be printed or recorded: each key, each challenge
/// code, the receiver's secrets and its full address. Every line of output and every write of the
/// record passes through <see cref="Scrub"/> as a last guard; the run itself never hands any of
/// these to the record or the output (T19-05 checks both).
/// </summary>
internal sealed class Withheld
{
    public const string Mark = "[withheld]";

    private readonly object _gate = new();
    private readonly List<string> _values = [];

    public void Add(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 6)
            return;
        lock (_gate)
        {
            if (!_values.Contains(value, StringComparer.Ordinal))
                _values.Add(value);
        }
    }

    public string Scrub(string text)
    {
        lock (_gate)
        {
            // The longest first, so an address is withheld whole before the secret inside it.
            foreach (var value in _values.OrderByDescending(v => v.Length))
                text = text.Replace(value, Mark, StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }
}

/// <summary>The tool's printed lines, each scrubbed.</summary>
internal sealed class RunOutput(TextWriter writer, Withheld withheld)
{
    private readonly object _gate = new();

    public void Line(string text)
    {
        lock (_gate)
        {
            try
            {
                writer.WriteLine(withheld.Scrub(text));
                writer.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The console is gone: the record holds what it would have said.
            }
        }
    }
}

/// <summary>
/// T19 (task document 2.8): the run's record, one JSON file and one short text summary, written
/// as the run goes: each ID as soon as it is made, so a run that stops early still leaves its IDs
/// for the owner. It never holds a key, a token, a challenge code, a receiver secret, the
/// receiver's address or a message body other than the deal's.
/// </summary>
internal sealed class RunRecord
{
    public static readonly string[] CheckIds = Enumerable.Range(1, 21).Select(i => "C" + i.ToString("00", CultureInfo.InvariantCulture)).ToArray();

    private readonly object _gate = new();
    private readonly string? _folder;
    private readonly Withheld _withheld;
    private readonly Dictionary<string, CheckResult> _checks = new(StringComparer.Ordinal);
    private readonly List<RequestLine> _requests = [];
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly List<MessageLine> _messages = [];
    private readonly List<string> _cleanup = [];
    private readonly List<string> _notes = [];

    public RunRecord(string? folder, string runId, Withheld withheld, DateTimeOffset startedAt)
    {
        _folder = folder;
        _withheld = withheld;
        RunId = runId;
        StartedAt = startedAt;
        foreach (var id in CheckIds)
            _checks[id] = new CheckResult(id, CheckState.NotRun, null, null, null, null);
        if (_folder is not null)
            Directory.CreateDirectory(_folder);
    }

    public string RunId { get; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset? EndedAt { get; private set; }

    public string? Engine { get; set; }

    public string? OwnerOk { get; set; }

    public string? EngineVersion { get; private set; }

    public string? EngineVersionAfter { get; private set; }

    public string? DealKeyId { get; private set; }

    public string? DealText { get; private set; }

    public string? Outcome { get; private set; }

    /// <summary>The commit the tool was built from (the SDK writes it after a '+'), or "unknown".</summary>
    public static string ToolCommit
    {
        get
        {
            var informational = typeof(RunRecord).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var plus = informational?.IndexOf('+') ?? -1;
            return plus >= 0 && informational!.Length > plus + 1 ? informational[(plus + 1)..] : "unknown";
        }
    }

    public string JsonPath => Path.Combine(_folder ?? ".", $"exit-run-{RunId}.json");

    public string TextPath => Path.Combine(_folder ?? ".", $"exit-run-{RunId}.txt");

    public IReadOnlyDictionary<string, CheckResult> Checks
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, CheckResult>(_checks, StringComparer.Ordinal);
        }
    }

    public IReadOnlyList<RequestLine> Requests
    {
        get
        {
            lock (_gate)
                return _requests.ToList();
        }
    }

    public IReadOnlyList<string> Notes
    {
        get
        {
            lock (_gate)
                return _notes.ToList();
        }
    }

    public IReadOnlyDictionary<string, string> Ids
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, string>(_ids, StringComparer.Ordinal);
        }
    }

    public bool Passed => Checks.Values.All(c => c.State == CheckState.Passed);

    public void Request(RequestLine line) => Change(() => _requests.Add(line));

    public void Id(string name, string value) => Change(() => _ids[name] = value);

    /// <summary>A message received; saved only when it is new (the receiver is read again and again).</summary>
    public void Message(MessageLine line) => Change(() =>
    {
        if (_messages.Any(m => m.Address == line.Address && m.Id == line.Id))
            return false;
        _messages.Add(line);
        return true;
    });

    public void Cleanup(string line) => Change(() => _cleanup.Add(line));

    public void Note(string line) => Change(() => _notes.Add(line));

    public void Version(string version, bool after) => Change(() =>
    {
        if (after)
            EngineVersionAfter = version;
        else
            EngineVersion = version;
    });

    public void Deal(string keyId, string text) => Change(() =>
    {
        DealKeyId = keyId;
        DealText = text;
    });

    /// <summary>A part of a check held. The check passes when it is marked passed and no part failed.</summary>
    public void Pass(string check) => Change(() =>
    {
        var now = _checks[check];
        if (now.State == CheckState.NotRun)
            _checks[check] = now with { State = CheckState.Passed };
    });

    /// <summary>A part of a check failed: the check fails, with the first failure's step, route, status and reason.</summary>
    public void Fail(string check, int step, string reason, string? route = null, int? status = null) => Change(() =>
    {
        var now = _checks[check];
        if (now.State != CheckState.Failed)
            _checks[check] = new CheckResult(check, CheckState.Failed, step, route, status, reason);
        else
            _checks[check] = now with { More = now.More + 1 };
    });

    public void End(DateTimeOffset at, string outcome) => Change(() =>
    {
        EndedAt = at;
        Outcome = outcome;
    });

    private void Change(Action change) => Change(() =>
    {
        change();
        return true;
    });

    private void Change(Func<bool> change)
    {
        lock (_gate)
        {
            if (change())
                Save();
        }
    }

    /// <summary>Writes one file of the record (replaced in the tests).</summary>
    internal Action<string, string> Writer { get; set; } = WriteFile;

    /// <summary>Told once when the record cannot be written, so the run's output says so.</summary>
    public Action<string>? Warn { get; set; }

    /// <summary>How many times one save is tried before it is given up until the next change.</summary>
    internal const int SaveTries = 3;

    private bool _warned;

    /// <summary>
    /// Best effort: a full or locked folder never stops the run, nor makes a request look
    /// unanswered (2.6). The next change tries again; the console is told once.
    /// </summary>
    private void Save()
    {
        if (_folder is null)
            return;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Writer(JsonPath, _withheld.Scrub(JsonText()));
                Writer(TextPath, _withheld.Scrub(SummaryText()));
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < SaveTries)
                {
                    Thread.Sleep(20 * attempt);
                    continue;
                }

                if (!_warned)
                {
                    _warned = true;
                    try
                    {
                        Warn?.Invoke($"The record could not be written to its folder ({ex.GetType().Name}); the run goes on, and each later change tries again.");
                    }
                    catch (Exception)
                    {
                        // The console is gone too: the run goes on.
                    }
                }

                return;
            }
        }
    }

    private static void WriteFile(string path, string text)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The record as JSON (also what the tests scan).</summary>
    public string JsonText()
    {
        lock (_gate)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteString("runId", RunId);
                json.WriteString("startedAt", Time(StartedAt));
                if (EndedAt is { } ended)
                    json.WriteString("endedAt", Time(ended));
                json.WriteString("outcome", Outcome ?? "running");
                json.WriteString("toolCommit", ToolCommit);
                json.WriteString("engine", Engine);
                json.WriteString("engineVersion", EngineVersion);
                json.WriteString("engineVersionAfterStep15", EngineVersionAfter);
                json.WriteString("ownerOk", OwnerOk);
                json.WriteString("dealKeyId", DealKeyId);

                json.WriteStartArray("checks");
                foreach (var id in CheckIds)
                {
                    var check = _checks[id];
                    json.WriteStartObject();
                    json.WriteString("id", id);
                    json.WriteString("result", check.Word);
                    if (check.Step is { } step)
                        json.WriteNumber("step", step);
                    if (check.Route is not null)
                        json.WriteString("route", check.Route);
                    if (check.Status is { } status)
                        json.WriteNumber("status", status);
                    if (check.Reason is not null)
                        json.WriteString("reason", check.Reason);
                    if (check.More > 0)
                        json.WriteNumber("moreFailures", check.More);
                    json.WriteEndObject();
                }

                json.WriteEndArray();

                json.WriteStartObject("ids");
                foreach (var (name, value) in _ids)
                    json.WriteString(name, value);
                json.WriteEndObject();

                json.WriteStartArray("requests");
                foreach (var r in _requests)
                {
                    json.WriteStartObject();
                    json.WriteNumber("step", r.Step);
                    json.WriteString("by", r.Actor);
                    json.WriteString("route", r.Route);
                    if (r.Status is { } status)
                        json.WriteNumber("status", status);
                    else
                        json.WriteNull("status");
                    json.WriteString("at", Time(r.At));
                    if (r.Note is not null)
                        json.WriteString("note", r.Note);
                    json.WriteEndObject();
                }

                json.WriteEndArray();

                json.WriteStartArray("messages");
                foreach (var m in _messages)
                {
                    json.WriteStartObject();
                    json.WriteString("address", m.Address);
                    json.WriteString("id", m.Id);
                    json.WriteString("kind", m.Kind);
                    if (m.EventId is not null)
                        json.WriteString("eventId", m.EventId);
                    if (m.Type is not null)
                        json.WriteString("type", m.Type);
                    if (m.By is not null)
                        json.WriteString("by", m.By);
                    if (m.NegotiationId is not null)
                        json.WriteString("negotiationId", m.NegotiationId);
                    if (m.ListingId is not null)
                        json.WriteString("listingId", m.ListingId);
                    json.WriteString("receivedAt", Time(m.ReceivedAt));
                    json.WriteEndObject();
                }

                json.WriteEndArray();

                if (DealText is not null)
                    json.WriteString("deal", DealText);

                json.WriteStartArray("cleanup");
                foreach (var line in _cleanup)
                    json.WriteStringValue(line);
                json.WriteEndArray();

                json.WriteStartArray("notes");
                foreach (var line in _notes)
                    json.WriteStringValue(line);
                json.WriteEndArray();

                json.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    /// <summary>The short text summary.</summary>
    public string SummaryText()
    {
        lock (_gate)
        {
            var text = new StringBuilder();
            text.AppendLine($"Stage 1 exit run {RunId}");
            text.AppendLine($"Started {Time(StartedAt)}" + (EndedAt is { } e ? $", ended {Time(e)}" : ", still running"));
            text.AppendLine($"Outcome: {Outcome ?? "running"}");
            text.AppendLine($"Tool commit: {ToolCommit}");
            text.AppendLine($"Engine version: {EngineVersion ?? "-"} (after step 15: {EngineVersionAfter ?? "-"})");
            text.AppendLine($"Owner's OK: {OwnerOk ?? "-"}");
            text.AppendLine($"Deal signed with key: {DealKeyId ?? "-"}");
            text.AppendLine();
            foreach (var id in CheckIds)
            {
                var c = _checks[id];
                text.Append(id).Append(' ').Append(c.Word);
                if (c.State == CheckState.Failed)
                    text.Append($" (step {c.Step}{(c.Route is null ? "" : ", " + c.Route)}{(c.Status is { } s ? ", " + s.ToString(CultureInfo.InvariantCulture) : "")}): {c.Reason}");
                text.AppendLine();
            }

            text.AppendLine();
            text.AppendLine($"Requests: {_requests.Count}. Messages received: {_messages.Count}.");
            foreach (var line in _cleanup)
                text.AppendLine("Clean-up: " + line);
            foreach (var line in _notes)
                text.AppendLine("Note: " + line);
            return text.ToString();
        }
    }

    public static string Time(DateTimeOffset at)
        => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

internal enum CheckState
{
    NotRun,
    Passed,
    Failed,
}

internal sealed record CheckResult(string Id, CheckState State, int? Step, string? Route, int? Status, string? Reason, int More = 0)
{
    public string Word => State switch
    {
        CheckState.Passed => "passed",
        CheckState.Failed => "failed",
        _ => "not run",
    };
}

/// <summary>One request: its step, the participant who sent it, its route name, its status (null: no answer) and time.</summary>
internal sealed record RequestLine(int Step, string Actor, string Route, int? Status, DateTimeOffset At, string? Note = null);

/// <summary>One message a receiver address got, as the record keeps it (never its body).</summary>
internal sealed record MessageLine(
    string Address,
    string Id,
    string Kind,
    string? EventId,
    string? Type,
    string? By,
    string? NegotiationId,
    string? ListingId,
    DateTimeOffset ReceivedAt);

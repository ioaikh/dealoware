using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Dealoware.Application.FieldChecks;

/// <summary>
/// T61 (task document 2.2, 2.8): what the field checks warn of, each subject at most once a minute on
/// a copy: a setting or a chain that cannot be read, an outside adapter that fails. A warning never
/// holds a text, an entry, a key or a participant.
/// </summary>
public sealed class FieldCheckWarnings
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _last = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly ILogger<FieldCheckWarnings> _logger;

    public FieldCheckWarnings(TimeProvider clock, ILogger<FieldCheckWarnings> logger)
    {
        _clock = clock;
        _logger = logger;
    }

    public void BadSetting(string key, string readAs)
    {
        if (IsDue(key))
            _logger.LogWarning("[FieldCheck] The engine setting {Setting} holds a value it does not allow; read as {ReadAs}.", key, readAs);
    }

    public void BadChain(string kind)
    {
        if (IsDue("chain:" + kind))
            _logger.LogWarning("[FieldCheck] The stored chain of {Kind} cannot be read; the starting setup is used.", kind);
    }

    /// <summary>Only the kind of failure is written: an exception's message could hold what was sent.</summary>
    public void AdapterFailed(string adapter, string failure)
    {
        if (IsDue("adapter:" + adapter))
            _logger.LogWarning("[FieldCheck] The adapter {Adapter} failed ({Failure}); its texts are not sure.", adapter, failure);
    }

    /// <summary>A word proposed for the operator's queue could not be stored; the write it came from is not touched.</summary>
    public void ProposalNotKept(string failure)
    {
        if (IsDue("proposal"))
            _logger.LogWarning("[FieldCheck] A proposed word could not be stored ({Failure}).", failure);
    }

    private bool IsDue(string subject)
    {
        var now = _clock.GetUtcNow();
        if (_last.TryAdd(subject, now))
            return true;
        return _last.TryGetValue(subject, out var last) && now - last >= Every && _last.TryUpdate(subject, now, last);
    }
}

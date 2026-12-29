using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Dealoware.Api.Platform;

/// <summary>What <see cref="PlatformNonces.Use"/> says of a signed call.</summary>
public enum PlatformNonceUse
{
    /// <summary>The call's first use on this copy: it goes on.</summary>
    First,

    /// <summary>An accepted call already used this nonce: 401.</summary>
    Used,

    /// <summary>The call's time left the window while it was being counted: 401.</summary>
    TooLate,

    /// <summary>This copy holds as many nonces as it may, so it cannot say later whether the call was sent again.</summary>
    Full,
}

/// <summary>
/// T28 (P1.2): the nonces of the signed calls this copy of the engine accepted, of both versions, so
/// that a copied call is refused here the second time. Each is kept, under its key ID, while the
/// call's time would still be accepted (<see cref="PlatformSignature.IsInWindow"/>), and never let go
/// earlier: when <see cref="Capacity"/> are held, no other is taken until one of them is too old. In
/// this copy's memory only, as 16-byte hashes; nothing is written to the database. A power's nonce is
/// kept there too (<c>PlatformUses</c>), for every copy and for good.
/// </summary>
public sealed class PlatformNonces
{
    /// <summary>Two minutes, the longest a nonce is kept, at the limit of 30,000 Platform calls a minute.</summary>
    public const int DefaultCapacity = 60_000;

    private readonly Lock _gate = new();
    private readonly HashSet<UInt128> _held = [];

    /// <summary>The held nonces by the second their call was signed at: at most 121 seconds are in the window.</summary>
    private readonly Dictionary<long, List<UInt128>> _bySecond = [];

    private readonly TimeProvider _clock;
    private long _cleanedAt = long.MinValue;
    private DateTimeOffset _lastLine = DateTimeOffset.MinValue;

    public PlatformNonces(TimeProvider clock)
        : this(clock, DefaultCapacity)
    {
    }

    public PlatformNonces(TimeProvider clock, int capacity)
    {
        _clock = clock;
        Capacity = capacity;
    }

    public int Capacity { get; }

    /// <summary>Nonces held now (tests).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
                return _held.Count;
        }
    }

    /// <summary>Whether an accepted call used the call's nonce. It takes nothing: <see cref="Use"/> decides.</summary>
    public bool IsUsed(PlatformCall call)
    {
        var hash = HashOf(call);
        lock (_gate)
            return _held.Contains(hash);
    }

    /// <summary>
    /// Takes the call's nonce, once its call is let through every limit. Of two calls with one nonce
    /// at the same time, one is <see cref="PlatformNonceUse.First"/>. The time is looked at again here,
    /// under the lock, so a call checked just inside the window cannot take a nonce let go since.
    /// </summary>
    public PlatformNonceUse Use(PlatformCall call)
    {
        var hash = HashOf(call);
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            LetGo(now);
            if (_held.Contains(hash))
                return PlatformNonceUse.Used;
            if (!PlatformSignature.IsInWindow(call.Seconds, now))
                return PlatformNonceUse.TooLate;
            if (_held.Count >= Capacity)
                return PlatformNonceUse.Full;

            _held.Add(hash);
            if (!_bySecond.TryGetValue(call.Seconds, out var ofSecond))
                _bySecond[call.Seconds] = ofSecond = [];
            ofSecond.Add(hash);
            return PlatformNonceUse.First;
        }
    }

    /// <summary>One Warning line at most a minute while full, naming no call.</summary>
    public void WarnFull(ILogger logger)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            if (now - _lastLine < TimeSpan.FromMinutes(1))
                return;
            _lastLine = now;
        }

        logger.LogWarning(
            "[Platform] This copy holds the most nonces it may ({Capacity}); signed calls of version 2 are answered 503 until older ones are out of the time window.",
            Capacity);
    }

    /// <summary>Lets go of the nonces whose calls are now older than the window; once a second at most.</summary>
    private void LetGo(DateTimeOffset now)
    {
        var second = now.ToUnixTimeSeconds();
        if (second <= _cleanedAt)
            return;
        _cleanedAt = second;
        foreach (var (signedAt, hashes) in _bySecond.Where(s => second - s.Key > (long)PlatformSignature.Window.TotalSeconds).ToList())
        {
            foreach (var hash in hashes)
                _held.Remove(hash);
            _bySecond.Remove(signedAt);
        }
    }

    private static UInt128 HashOf(PlatformCall call)
    {
        // Neither a key ID nor a nonce holds a line feed.
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{call.KeyId}\n{call.Nonce}"), hash);
        return BinaryPrimitives.ReadUInt128BigEndian(hash);
    }
}

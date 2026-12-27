namespace Dealoware.Infrastructure.Knowledge;

/// <summary>
/// T47 (E9.7, task document 2.8): the connection to the secure store of platform knowledge, a
/// deployment's settings, read and checked once at start. No message names a value, and the start
/// never calls the store, so a store that is down does not stop the engine.
/// </summary>
public sealed class PlatformKnowledgeOptions
{
    /// <summary><see cref="None"/> (also when unset) or <see cref="Https"/>.</summary>
    public const string AdapterSetting = "DEALOWARE_PLATFORM_KNOWLEDGE_ADAPTER";

    /// <summary>The store's address, needed by <see cref="Https"/>.</summary>
    public const string AddressSetting = "DEALOWARE_PLATFORM_KNOWLEDGE_ADDRESS";

    /// <summary>The key the store asks for, needed by <see cref="Https"/>.</summary>
    public const string KeySetting = "DEALOWARE_PLATFORM_KNOWLEDGE_KEY";

    public const string None = "none";
    public const string Https = "https";

    private PlatformKnowledgeOptions(string adapter, string? address, string? key)
    {
        Adapter = adapter;
        Address = address;
        Key = key;
    }

    /// <summary>No store: every subject has no notes.</summary>
    public static readonly PlatformKnowledgeOptions NoStore = new(None, null, null);

    /// <summary><see cref="None"/> or <see cref="Https"/>.</summary>
    public string Adapter { get; }

    /// <summary>With <see cref="Https"/>, the store's address with no slash at its end.</summary>
    internal string? Address { get; }

    /// <summary>With <see cref="Https"/>, the store's key.</summary>
    internal string? Key { get; }

    /// <summary>Never the address or the key.</summary>
    public override string ToString() => $"{nameof(PlatformKnowledgeOptions)} ({Adapter})";

    /// <summary>
    /// Reads and checks the three settings. <paramref name="isDevelopment"/> also takes a plain
    /// http address, so the engine can be run against a store on the same machine.
    /// </summary>
    /// <exception cref="InvalidOperationException">A setting is missing or wrong; the message names it, never its value.</exception>
    public static PlatformKnowledgeOptions Read(Func<string, string?> setting, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var adapter = setting(AdapterSetting)?.Trim();
        if (string.IsNullOrEmpty(adapter) || adapter == None)
            return NoStore;
        if (adapter != Https)
            throw new InvalidOperationException($"{AdapterSetting} must be {None} or {Https}.");

        var address = setting(AddressSetting)?.Trim();
        if (string.IsNullOrEmpty(address))
            throw new InvalidOperationException($"{AddressSetting} must be set when {AdapterSetting} is {Https}.");
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (isDevelopment && uri.Scheme == Uri.UriSchemeHttp))
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0
            || address.AsSpan().ContainsAny('?', '#'))
        {
            throw new InvalidOperationException($"{AddressSetting} must be an https:// address with no user name, query or fragment.");
        }

        var key = setting(KeySetting)?.Trim();
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException($"{KeySetting} must be set when {AdapterSetting} is {Https}.");
        // It goes into a request header as it is.
        if (key.AsSpan().ContainsAnyExceptInRange('!', '~'))
            throw new InvalidOperationException($"{KeySetting} must be visible ASCII characters with no space.");

        return new PlatformKnowledgeOptions(Https, uri.AbsoluteUri.TrimEnd('/'), key);
    }
}

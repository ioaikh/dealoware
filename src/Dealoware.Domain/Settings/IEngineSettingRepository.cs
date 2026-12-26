namespace Dealoware.Domain.Settings;

/// <summary>The engine's read of its settings (T10 spec §8.1).</summary>
public interface IEngineSettingRepository
{
    /// <summary>A setting's stored value, or null when its row is missing.</summary>
    Task<string?> GetValueAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>T61: the stored values of several settings, by one read; a missing row is not in the answer.</summary>
    Task<IReadOnlyDictionary<string, string>> GetValuesAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default);
}

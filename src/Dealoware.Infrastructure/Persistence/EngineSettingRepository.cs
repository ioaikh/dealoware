using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>The engine's read of its settings (T10 spec §8.1). Only the admin console writes them.</summary>
public class EngineSettingRepository : IEngineSettingRepository
{
    private readonly DealowareDbContext _context;

    public EngineSettingRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public Task<string?> GetValueAsync(string key, CancellationToken cancellationToken = default)
        => _context.EngineSettings
            .AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => (string?)s.Value)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<string, string>> GetValuesAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
        => await _context.EngineSettings
            .AsNoTracking()
            .Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
}

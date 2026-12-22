using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

public class RevokedTokenRepository : IRevokedTokenRepository
{
    private readonly DealowareDbContext _context;

    public RevokedTokenRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task<bool> IsRevokedAsync(string jti, CancellationToken cancellationToken = default)
    {
        return await _context.RevokedTokens
            .AnyAsync(t => t.Jti == jti, cancellationToken);
    }

    public async Task AddAsync(RevokedToken revokedToken, CancellationToken cancellationToken = default)
    {
        await _context.RevokedTokens.AddAsync(revokedToken, cancellationToken);
    }

    public async Task<bool> AddIfAbsentAsync(string jti, string sub, DateTimeOffset expiresAt, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jti);
        ArgumentException.ThrowIfNullOrWhiteSpace(sub);
        // SQLite stores a time as the sortable text the model's converter writes; a raw statement
        // does not pass through the converter, so the text is made here.
        object revokedAt = now.ToUniversalTime();
        object expires = expiresAt.ToUniversalTime();
        if (_context.Database.IsSqlite())
        {
            revokedAt = now.ToUniversalTime().ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, System.Globalization.CultureInfo.InvariantCulture);
            expires = expiresAt.ToUniversalTime().ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, System.Globalization.CultureInfo.InvariantCulture);
        }

        var rows = await _context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"RevokedTokens\" (\"Jti\", \"Sub\", \"RevokedAt\", \"ExpiresAt\") VALUES ({0}, {1}, {2}, {3}) ON CONFLICT (\"Jti\") DO NOTHING",
            new[] { jti, sub, revokedAt, expires },
            cancellationToken);
        return rows == 1;
    }

    public async Task CleanupExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = await _context.RevokedTokens
            .Where(t => t.ExpiresAt < now)
            .ToListAsync(cancellationToken);
        
        _context.RevokedTokens.RemoveRange(expired);
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }
}

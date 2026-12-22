using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T18 (task document §2.8): the issued-token records.</summary>
public sealed class IssuedTokenRepository : IIssuedTokenRepository
{
    private readonly DealowareDbContext _context;

    public IssuedTokenRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(IssuedToken token, CancellationToken cancellationToken = default)
    {
        await _context.IssuedTokens.AddAsync(token, cancellationToken);
    }

    public Task<bool> IsIssuedToAsync(string jti, Guid participantId, CancellationToken cancellationToken = default)
        => _context.IssuedTokens.AnyAsync(t => t.Jti == jti && t.ParticipantId == participantId, cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
        => _context.SaveChangesAsync(cancellationToken);
}

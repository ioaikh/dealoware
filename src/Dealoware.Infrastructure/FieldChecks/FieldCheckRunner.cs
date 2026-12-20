using Dealoware.Domain.FieldChecks;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.FieldChecks;

public sealed class FieldCheckRunner : IFieldCheck
{
    private readonly DealowareDbContext _db;

    public FieldCheckRunner(DealowareDbContext db) => _db = db;

    public async Task<FieldCheck.Result> JudgeAsync(string fieldKind, string? text, CancellationToken cancellationToken = default)
    {
        var terms = await _db.FieldTerms.AsNoTracking()
            .Where(term => term.FieldKind == fieldKind)
            .ToListAsync(cancellationToken);
        var chain = await _db.FieldCheckChains.AsNoTracking()
            .FirstOrDefaultAsync(row => row.FieldKind == fieldKind, cancellationToken);
        return FieldCheck.Judge(text, terms, chain?.UnsureOutcome, chain?.JevEnabled == true, chain?.LlmEnabled == true);
    }
}

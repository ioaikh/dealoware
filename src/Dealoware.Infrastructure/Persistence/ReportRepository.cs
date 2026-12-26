using Dealoware.Domain.Reports;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T24 (E8.1, task document 3.7): the reporter's side of the reports. The unique index on the open
/// reports by reporter and target serves both reads.
/// </summary>
public sealed class ReportRepository : IReportRepository
{
    private readonly DealowareDbContext _context;

    public ReportRepository(DealowareDbContext context)
    {
        _context = context;
    }

    public Task<Report?> FindOpenAsync(string reporterSub, string subjectKind, string subjectId, CancellationToken cancellationToken = default)
        => _context.Reports
            .AsNoTracking()
            .FirstOrDefaultAsync(
                r => r.ReporterSub == reporterSub && r.SubjectKind == subjectKind && r.SubjectId == subjectId && r.Status == Report.Open,
                cancellationToken);

    public Task<int> CountOpenAsync(string reporterSub, CancellationToken cancellationToken = default)
        => _context.Reports
            .AsNoTracking()
            .CountAsync(r => r.ReporterSub == reporterSub && r.Status == Report.Open, cancellationToken);

    public async Task AddAsync(Report report, CancellationToken cancellationToken = default)
        => await _context.Reports.AddAsync(report, cancellationToken);
}

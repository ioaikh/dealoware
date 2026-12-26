using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Dealoware.Infrastructure.Admin;

/// <summary>
/// T24 (A3, task document 3.8, "What an action settles"): decides open reports, inside the
/// transaction of the operator's action: every one about a target (a suspension, a removal) or one
/// alone (a dismissal). Reports are last in the lock order (3.5): the caller holds the participant,
/// the listing and what belongs to it first.
/// <para>
/// The caller owns the transaction, the audit row of each report settled, the commit and, after it,
/// <see cref="Committed"/>.
/// </para>
/// </summary>
public sealed class ReportSettlement
{
    private readonly DealowareDbContext _db;
    private readonly ILogger<ReportSettlement> _logger;

    public ReportSettlement(DealowareDbContext db, ILogger<ReportSettlement> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>One report decided: what its audit row holds, and nothing of its text or its reporter.</summary>
    public sealed record Settled(Guid ReportId, string StatusBefore, uint VersionBefore, string StatusAfter, uint VersionAfter);

    /// <summary>Settles as <paramref name="outcome"/> every open report about the target, in ID order.</summary>
    public Task<IReadOnlyList<Settled>> SettleTargetAsync(
        string subjectKind, string subjectId, string outcome, DateTimeOffset now, CancellationToken cancellationToken)
        => SettleAsync(
            _db.Reports.Where(r => r.SubjectKind == subjectKind && r.SubjectId == subjectId && r.Status == Report.Open),
            outcome,
            now,
            cancellationToken);

    /// <summary>Settles one report, while it is open and at the version read; null when it is not.</summary>
    public async Task<Settled?> SettleOneAsync(Guid reportId, uint version, string outcome, DateTimeOffset now, CancellationToken cancellationToken)
        => (await SettleAsync(
                _db.Reports.Where(r => r.Id == reportId && r.Version == version && r.Status == Report.Open),
                outcome,
                now,
                cancellationToken).ConfigureAwait(false))
            .SingleOrDefault();

    /// <summary>
    /// The rows are held first (a claim: <c>Version</c> set to itself), then read and decided. On
    /// PostgreSQL the claim waits for a writer already on a row and then skips one it has decided.
    /// </summary>
    private async Task<IReadOnlyList<Settled>> SettleAsync(
        IQueryable<Report> open, string outcome, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Reports are settled inside their caller's transaction.");
        if (await open.ExecuteUpdateAsync(s => s.SetProperty(r => r.Version, r => r.Version), cancellationToken).ConfigureAwait(false) == 0)
            return [];

        var settled = new List<Settled>();
        foreach (var report in await open.OrderBy(r => r.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            var (status, version) = (report.Status, report.Version);
            if (report.Decide(outcome, now))
                settled.Add(new Settled(report.Id, status, version, report.Status, report.Version));
        }

        return settled;
    }

    /// <summary>
    /// After the commit: one line for each report decided, with its ID and the outcome, never its
    /// text nor who reported (task document 3.10).
    /// </summary>
    public void Committed(IEnumerable<Settled> settled)
    {
        ArgumentNullException.ThrowIfNull(settled);
        foreach (var report in settled)
            _logger.LogInformation("Report {ReportId} decided by the operator: {Outcome}", report.ReportId, report.StatusAfter);
    }
}

namespace Dealoware.Domain.Reports;

/// <summary>
/// T24 (E8.1, task document 3.7): the reporter's side of the reports, all that
/// <c>POST /reports</c> needs. Nobody reads a report through it outside that route; the operator's
/// queue reads its own.
/// </summary>
public interface IReportRepository
{
    /// <summary>The person's own open report about the target, or null: the one a repeat is answered with.</summary>
    Task<Report?> FindOpenAsync(string reporterSub, string subjectKind, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>How many of the person's reports are open, for <see cref="Report.MostOpenPerReporter"/>.</summary>
    Task<int> CountOpenAsync(string reporterSub, CancellationToken cancellationToken = default);

    /// <summary>Adds the report; the caller's unit of work saves it.</summary>
    Task AddAsync(Report report, CancellationToken cancellationToken = default);
}

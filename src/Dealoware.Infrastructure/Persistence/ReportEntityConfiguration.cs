using Dealoware.Domain.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T24 (E8.1, A3, task document 3.7, 3.8, 3.10): the reports, keyed by their ID. At most one open
/// report per reporter and target (a unique index filtered on the status, the same text on both
/// databases), which also serves the count of a person's open reports; the queue, by status and
/// time; a target's reports by status. The kind and the status are checked by the database in the
/// table's own create, so they narrow nothing. No foreign key. The API may change the table (a
/// decision moves a row's status).
/// </summary>
public class ReportEntityConfiguration : IEntityTypeConfiguration<Report>
{
    public const string OpenPerReporterIndex = "IX_Reports_Open_Reporter_Subject";

    public const string QueueIndex = "IX_Reports_Status_CreatedAt_Id";

    public const string SubjectIndex = "IX_Reports_Subject_Status";

    /// <summary>The filter of the one-open-per-reporter index, the same text on both databases.</summary>
    public const string OpenFilter = "\"Status\" = 'open'";

    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.ToTable(Report.TableName, t =>
        {
            t.HasCheckConstraint(Report.SubjectKindCheck, Report.SubjectKindCheckSql);
            t.HasCheckConstraint(Report.StatusCheck, Report.StatusCheckSql);
        });
        builder.HasKey(r => r.Id);
        builder.Property(r => r.ReporterSub).IsRequired().HasMaxLength(Report.SubMax);
        builder.Property(r => r.SubjectKind).IsRequired().HasMaxLength(Report.SubjectKindMax);
        builder.Property(r => r.SubjectId).IsRequired().HasMaxLength(Report.SubMax);
        builder.Property(r => r.SubjectOwnerSub).HasMaxLength(Report.SubMax);
        builder.Property(r => r.Reason).HasMaxLength(Report.ReasonMax);
        builder.Property(r => r.Status).IsRequired().HasMaxLength(Report.StatusMax);
        builder.Property(r => r.CreatedAt).IsRequired();
        builder.Property(r => r.DecidedAt);
        builder.Property(r => r.Version).IsConcurrencyToken().HasDefaultValue(0u);

        builder.HasIndex(r => new { r.ReporterSub, r.SubjectKind, r.SubjectId })
            .IsUnique()
            .HasFilter(OpenFilter)
            .HasDatabaseName(OpenPerReporterIndex);

        builder.HasIndex(r => new { r.Status, r.CreatedAt, r.Id })
            .HasDatabaseName(QueueIndex);

        builder.HasIndex(r => new { r.SubjectKind, r.SubjectId, r.Status })
            .HasDatabaseName(SubjectIndex);
    }
}

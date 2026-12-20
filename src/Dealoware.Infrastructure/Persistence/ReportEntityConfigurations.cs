using Dealoware.Domain.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class ReportEntityConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.ToTable(Report.TableName);
        builder.HasKey(report => report.Id);
        builder.Property(report => report.ReporterSub).IsRequired().HasMaxLength(256);
        builder.Property(report => report.SubjectKind).IsRequired().HasMaxLength(20);
        builder.Property(report => report.SubjectId).IsRequired().HasMaxLength(64);
        builder.Property(report => report.Reason).IsRequired().HasMaxLength(Report.ReasonMax);
        builder.Property(report => report.Status).IsRequired().HasMaxLength(20);
        builder.Property(report => report.CreatedAt).IsRequired();
        builder.Property(report => report.DecidedAt);
    }
}

public class BlockEntityConfiguration : IEntityTypeConfiguration<Block>
{
    public void Configure(EntityTypeBuilder<Block> builder)
    {
        builder.ToTable(Block.TableName);
        builder.HasKey(block => block.Id);
        builder.Property(block => block.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(block => block.BlockedSub).IsRequired().HasMaxLength(256);
        builder.Property(block => block.CreatedAt).IsRequired();
        builder.HasIndex(block => new { block.OwnerSub, block.BlockedSub }).IsUnique();
    }
}

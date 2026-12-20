using Dealoware.Domain.Ratings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class StandingEntityConfiguration : IEntityTypeConfiguration<Standing>
{
    public void Configure(EntityTypeBuilder<Standing> builder)
    {
        builder.ToTable(Standing.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.SubjectKind).IsRequired().HasMaxLength(20);
        builder.Property(row => row.SubjectId).IsRequired().HasMaxLength(64);
        builder.Property(row => row.Score).HasPrecision(18, 2);
        builder.Property(row => row.Level).IsRequired().HasMaxLength(20);
        builder.Property(row => row.Reasons).HasMaxLength(2000);
        builder.Property(row => row.CreatedAt).IsRequired();
        builder.Property(row => row.UpdatedAt).IsRequired();
        builder.HasIndex(row => new { row.SubjectKind, row.SubjectId }).IsUnique();
    }
}

public class StandingChangeEntityConfiguration : IEntityTypeConfiguration<StandingChange>
{
    public void Configure(EntityTypeBuilder<StandingChange> builder)
    {
        builder.ToTable(StandingChange.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.StandingId).IsRequired();
        builder.Property(row => row.Score).HasPrecision(18, 2);
        builder.Property(row => row.Level).IsRequired().HasMaxLength(20);
        builder.Property(row => row.Reasons).HasMaxLength(2000);
        builder.Property(row => row.At).IsRequired();
    }
}

public class DealFeedbackEntityConfiguration : IEntityTypeConfiguration<DealFeedback>
{
    public void Configure(EntityTypeBuilder<DealFeedback> builder)
    {
        builder.ToTable(DealFeedback.TableName);
        builder.HasKey(row => row.Id);
        builder.Property(row => row.NegotiationId).IsRequired();
        builder.Property(row => row.OfferId).IsRequired();
        builder.Property(row => row.FromParticipantId).IsRequired().HasMaxLength(256);
        builder.Property(row => row.WentThrough).IsRequired();
        builder.Property(row => row.Thumb).IsRequired().HasMaxLength(8);
        builder.Property(row => row.CreatedAt).IsRequired();
        builder.HasIndex(row => new { row.NegotiationId, row.FromParticipantId }).IsUnique();
    }
}

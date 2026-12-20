using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// EF Core configuration for Strategy entity.
/// Indexes on OwnerParticipantId for owner-scoped queries.
/// </summary>
public class StrategyEntityConfiguration : IEntityTypeConfiguration<Strategy>
{
    public void Configure(EntityTypeBuilder<Strategy> builder)
    {
        builder.ToTable("Strategies");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.OwnerParticipantId)
            .IsRequired()
            .HasMaxLength(256);

        builder.Property(s => s.Name)
            .HasMaxLength(500);

        builder.Property(s => s.StrategyBody)
            .HasMaxLength(10000);

        builder.Property(s => s.CreatedAt)
            .IsRequired();

        builder.Property(s => s.UpdatedAt)
            .IsRequired();

        builder.Property(s => s.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        builder.Property(s => s.LowestValue).HasPrecision(18, 2);
        builder.Property(s => s.HighestValue).HasPrecision(18, 2);
        builder.Property(s => s.ValueCurrency).HasMaxLength(8);
        builder.Property(s => s.MaxRounds);
        builder.Property(s => s.LatestEndAt);
        builder.Property(s => s.AcceptNeedsOwner);
        builder.Property(s => s.AcceptedTerms).HasMaxLength(Strategy.AcceptedTermsMax);
        builder.Property(s => s.StricterAfterDeal);

        builder.HasIndex(s => s.OwnerParticipantId)
            .HasDatabaseName("IX_Strategies_OwnerParticipantId");

        builder.HasIndex(s => new { s.OwnerParticipantId, s.IsActive })
            .HasDatabaseName("IX_Strategies_OwnerParticipantId_IsActive");
    }
}

public class StrategyAttachmentEntityConfiguration : IEntityTypeConfiguration<StrategyAttachment>
{
    public void Configure(EntityTypeBuilder<StrategyAttachment> builder)
    {
        builder.ToTable(StrategyAttachment.TableName);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.StrategyId).IsRequired();
        builder.Property(a => a.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.DetachedAt);
        builder.HasIndex(a => new { a.OwnerSub, a.ArtifactId })
            .HasDatabaseName(StrategyAttachment.ListingIndex)
            .IsUnique()
            .HasFilter("\"DetachedAt\" IS NULL AND \"ArtifactId\" IS NOT NULL");
        builder.HasIndex(a => new { a.OwnerSub, a.NegotiationId })
            .HasDatabaseName(StrategyAttachment.NegotiationIndex)
            .IsUnique()
            .HasFilter("\"DetachedAt\" IS NULL AND \"NegotiationId\" IS NOT NULL");
    }
}

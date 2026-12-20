using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class OfferHistoryEntityConfiguration : IEntityTypeConfiguration<OfferHistoryEntry>
{
    public void Configure(EntityTypeBuilder<OfferHistoryEntry> builder)
    {
        builder.ToTable(OfferHistoryEntry.TableName);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.NegotiationId).IsRequired();
        builder.Property(e => e.OfferId).IsRequired();
        builder.Property(e => e.Action).IsRequired().HasMaxLength(40);
        builder.Property(e => e.Actor).IsRequired().HasMaxLength(200);
        builder.Property(e => e.Amount).HasColumnType("decimal(18,2)");
        builder.Property(e => e.Currency).HasMaxLength(3);
        builder.Property(e => e.Terms).HasMaxLength(2000);
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.HasIndex(e => e.NegotiationId);
        builder.HasIndex(e => e.OfferId);
    }
}

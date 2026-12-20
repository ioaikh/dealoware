using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T15 (E3.8): the open-offer slot. The filtered unique index is the one-open-offer
/// rule. Released rows stay, so a party can hold the place again later.
/// </summary>
public class OfferOpenSlotEntityConfiguration : IEntityTypeConfiguration<OfferOpenSlot>
{
    public const string HoldingFilter = "\"ReleasedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<OfferOpenSlot> builder)
    {
        builder.ToTable(OfferOpenSlot.TableName);

        builder.HasKey(s => s.Id);

        builder.Property(s => s.NegotiationId).IsRequired();
        builder.Property(s => s.FromParticipantId).IsRequired().HasMaxLength(100);
        builder.Property(s => s.OfferId).IsRequired();
        builder.Property(s => s.CreatedAt).IsRequired();
        builder.Property(s => s.ReleasedAt);

        builder.HasIndex(s => new { s.NegotiationId, s.FromParticipantId })
            .HasDatabaseName(OfferOpenSlot.HoldingIndexName)
            .IsUnique()
            .HasFilter(HoldingFilter);

        builder.HasIndex(s => s.OfferId);
    }
}

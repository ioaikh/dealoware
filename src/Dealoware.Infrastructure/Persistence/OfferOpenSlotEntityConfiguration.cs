using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T15 (E3.8): the open-offer slot. A new table, the new code's alone, so its unique index
/// narrows nothing the previous release writes (T13 spec §15.2, rule 1). The filtered unique
/// index, <see cref="OfferOpenSlot.HoldingIndexName"/>, is the one-open-offer rule. Released
/// rows stay, so a party can hold the place again later. No foreign keys: a slot is written
/// only beside its offer, in the offer's transaction.
/// </summary>
public class OfferOpenSlotEntityConfiguration : IEntityTypeConfiguration<OfferOpenSlot>
{
    /// <summary>The filter of the holding index, the same text on SQLite and PostgreSQL.</summary>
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

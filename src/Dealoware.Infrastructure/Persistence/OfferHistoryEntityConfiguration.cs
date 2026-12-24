using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T16 (E3.7): the offer history. A new table, the new code's alone. Read and add only for the
/// API's login (<see cref="DatabaseTableGrants.ReadAndAddOnly"/>); on PostgreSQL the migration's
/// trigger refuses an update, a delete and an emptying for every login. No foreign keys: an entry
/// is written only beside its offer's move, in the move's transaction.
/// </summary>
public class OfferHistoryEntityConfiguration : IEntityTypeConfiguration<OfferHistoryEntry>
{
    public void Configure(EntityTypeBuilder<OfferHistoryEntry> builder)
    {
        builder.ToTable(OfferHistoryEntry.TableName);

        builder.HasKey(e => e.Id);

        builder.Property(e => e.NegotiationId).IsRequired();
        builder.Property(e => e.OfferId).IsRequired();
        builder.Property(e => e.Action).IsRequired().HasMaxLength(OfferHistoryEntry.MaxActionLength);
        builder.Property(e => e.Actor).IsRequired().HasMaxLength(OfferHistoryEntry.MaxActorLength);
        builder.Property(e => e.Amount).HasColumnType("decimal(18,2)");
        builder.Property(e => e.Currency).HasMaxLength(3);
        builder.Property(e => e.Terms).HasMaxLength(2000);
        builder.Property(e => e.CreatedAt).IsRequired();
        // T22 (task document 3.6): the assistant bot of a doorway move; nullable, no foreign key,
        // no index (a side's rounds are read through the index on NegotiationId).
        builder.Property(e => e.DoorwayBotId);

        builder.HasIndex(e => e.NegotiationId);
        builder.HasIndex(e => e.OfferId);
    }
}

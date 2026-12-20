using Dealoware.Domain.Assistant;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class WaitingAcceptEntityConfiguration : IEntityTypeConfiguration<WaitingAccept>
{
    public void Configure(EntityTypeBuilder<WaitingAccept> builder)
    {
        builder.ToTable(WaitingAccept.TableName);
        builder.HasKey(w => w.Id);
        builder.Property(w => w.OfferId).IsRequired();
        builder.Property(w => w.NegotiationId).IsRequired();
        builder.Property(w => w.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(w => w.Status).IsRequired().HasMaxLength(20);
        builder.Property(w => w.CreatedAt).IsRequired();
        builder.Property(w => w.DecidedAt);
        builder.HasIndex(w => w.OfferId)
            .HasDatabaseName(WaitingAccept.PendingIndex)
            .IsUnique()
            .HasFilter("\"Status\" = 'pending'");
    }
}

public class DoorwayMoveEntityConfiguration : IEntityTypeConfiguration<DoorwayMove>
{
    public void Configure(EntityTypeBuilder<DoorwayMove> builder)
    {
        builder.ToTable(DoorwayMove.TableName);
        builder.HasKey(m => m.Id);
        builder.Property(m => m.NegotiationId).IsRequired();
        builder.Property(m => m.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(m => m.Amount).HasPrecision(18, 2);
        builder.Property(m => m.Currency).HasMaxLength(8);
        builder.Property(m => m.CreatedAt).IsRequired();
        builder.HasIndex(m => m.NegotiationId);
    }
}

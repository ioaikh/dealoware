using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class EngineEventEntityConfiguration : IEntityTypeConfiguration<EngineEvent>
{
    public void Configure(EntityTypeBuilder<EngineEvent> builder)
    {
        builder.ToTable(EngineEvent.TableName);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Type).IsRequired().HasMaxLength(40);
        builder.Property(e => e.Version).IsRequired();
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.Actor).IsRequired().HasMaxLength(200);
        builder.HasIndex(e => e.NegotiationId);
        builder.HasIndex(e => e.NextAttemptAt);
    }
}

public class CallbackAddressEntityConfiguration : IEntityTypeConfiguration<CallbackAddress>
{
    public void Configure(EntityTypeBuilder<CallbackAddress> builder)
    {
        builder.ToTable(CallbackAddress.TableName);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.OwnerSub).IsRequired().HasMaxLength(200);
        builder.Property(a => a.Url).IsRequired().HasMaxLength(500);
        builder.Property(a => a.Host).IsRequired().HasMaxLength(255);
        builder.Property(a => a.Status).IsRequired().HasMaxLength(20);
        builder.Property(a => a.ChallengeHash).IsRequired().HasMaxLength(64);
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.HasIndex(a => a.OwnerSub);
    }
}

public class DealRecordEntityConfiguration : IEntityTypeConfiguration<DealRecord>
{
    public void Configure(EntityTypeBuilder<DealRecord> builder)
    {
        builder.ToTable(DealRecord.TableName);
        builder.HasKey(d => d.Id);
        builder.Property(d => d.NegotiationId).IsRequired();
        builder.Property(d => d.OfferId).IsRequired();
        builder.Property(d => d.Body).IsRequired();
        builder.Property(d => d.Signature).IsRequired().HasMaxLength(128);
        builder.Property(d => d.KeyId).IsRequired().HasMaxLength(40);
        builder.Property(d => d.CreatedAt).IsRequired();
        builder.HasIndex(d => d.NegotiationId).IsUnique();
    }
}

public class DeliveryAttemptEntityConfiguration : IEntityTypeConfiguration<DeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<DeliveryAttempt> builder)
    {
        builder.ToTable(DeliveryAttempt.TableName);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.EventId).IsRequired();
        builder.Property(a => a.CallbackId).IsRequired();
        builder.Property(a => a.At).IsRequired();
        builder.Property(a => a.Outcome).IsRequired().HasMaxLength(20);
        builder.HasIndex(a => a.EventId);
    }
}

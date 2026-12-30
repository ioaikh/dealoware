using Dealoware.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T17 (E7.1, E7.2, E4.2, E4.4, S3): the eight tables of migration <c>20261213154258_T17Events</c>.
/// New tables, the new code's alone. No foreign keys: each row is written beside the change or
/// the delivery step that needs it, in that step's transaction. <c>DeliveryAttempts</c> and
/// <c>DealRecords</c> are read and add only for the API's login
/// (<see cref="DatabaseTableGrants.ReadAndAddOnly"/>); the other six may change.
/// </summary>
public class EngineEventEntityConfiguration : IEntityTypeConfiguration<EngineEvent>
{
    public void Configure(EntityTypeBuilder<EngineEvent> builder)
    {
        builder.ToTable(EngineEvent.TableName);

        // The database assigns the number on insert: identity on PostgreSQL, the row ID on SQLite.
        builder.HasKey(e => e.Sequence);
        builder.Property(e => e.Sequence).ValueGeneratedOnAdd();

        builder.Property(e => e.Id).IsRequired();
        builder.Property(e => e.Type).IsRequired().HasMaxLength(EngineEvent.MaxTypeLength);
        builder.Property(e => e.FormatVersion).IsRequired();
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.Reason).HasMaxLength(EngineEvent.MaxReasonLength);
        builder.Property(e => e.Amount).HasColumnType("decimal(18,2)");
        builder.Property(e => e.Currency).HasMaxLength(3);
        builder.Property(e => e.ActorKind).IsRequired().HasMaxLength(EngineEvent.MaxActorKindLength);
        builder.Property(e => e.ActorSub).HasMaxLength(EngineEvent.MaxActorSubLength);
        // T24 (task document 3.6): participant-suspended's one recipient; null on every other event.
        builder.Property(e => e.ParticipantSub).HasMaxLength(EngineEvent.MaxActorSubLength);
        builder.Property(e => e.DedupeKey).HasMaxLength(EngineEvent.MaxDedupeKeyLength);

        // T64: the assistant bot of a doorway move; no foreign key and no index, as the history's.
        builder.Property(e => e.DoorwayBotId);

        // T30: the full bot through which a participant did it, on the same terms.
        builder.Property(e => e.FullBotId);

        builder.Property(e => e.OrderGroup).IsRequired().HasMaxLength(EventDelivery.MaxOrderGroupLength);
        builder.Ignore(e => e.IsListingEvent);
        builder.Ignore(e => e.NamesOnlyItsParticipant);
        builder.Ignore(e => e.IsToItsActorOnly);
        builder.Ignore(e => e.IsToldWhileSuspended);

        builder.HasIndex(e => e.Id).IsUnique().HasDatabaseName("IX_EngineEvents_Id");
        builder.HasIndex(e => e.DedupeKey).IsUnique().HasDatabaseName(EngineEvent.DedupeIndexName);

        // The events not yet expanded: the expansion's batches, and the round's check for an
        // earlier one of a delivery's group (review B2).
        builder.HasIndex(e => e.Sequence)
            .HasDatabaseName("IX_EngineEvents_Unexpanded_Sequence")
            .HasFilter(EngineEvent.UnexpandedFilter);
        builder.HasIndex(e => new { e.OrderGroup, e.Sequence })
            .HasDatabaseName("IX_EngineEvents_Unexpanded_OrderGroup_Sequence")
            .HasFilter(EngineEvent.UnexpandedFilter);
    }
}

public class EventDeliveryEntityConfiguration : IEntityTypeConfiguration<EventDelivery>
{
    public void Configure(EntityTypeBuilder<EventDelivery> builder)
    {
        builder.ToTable(EventDelivery.TableName);

        builder.HasKey(d => d.Id);

        builder.Property(d => d.MessageId).IsRequired();
        builder.Property(d => d.EventId).IsRequired();
        builder.Property(d => d.EventSequence).IsRequired();
        builder.Property(d => d.OrderGroup).IsRequired().HasMaxLength(EventDelivery.MaxOrderGroupLength);
        builder.Property(d => d.RecipientSub).IsRequired().HasMaxLength(EventDelivery.MaxRecipientLength);
        builder.Property(d => d.Destination).IsRequired().HasMaxLength(EventDelivery.MaxDestinationLength);
        builder.Property(d => d.Body).IsRequired();
        builder.Property(d => d.Signature).IsRequired().HasMaxLength(EventDelivery.MaxSignatureLength);
        builder.Property(d => d.KeyId).IsRequired().HasMaxLength(EventDelivery.MaxKeyIdLength);
        builder.Property(d => d.AttemptCount).IsRequired();
        builder.Property(d => d.NextAttemptAt).IsRequired();
        builder.Property(d => d.CreatedAt).IsRequired();
        builder.Property(d => d.EventCreatedAt).IsRequired();

        builder.Ignore(d => d.IsPending);

        builder.HasIndex(d => new { d.EventId, d.RecipientSub, d.Destination })
            .IsUnique()
            .HasDatabaseName(EventDelivery.UniqueIndexName);

        // Review B5: partial indexes on the pending deliveries alone. The round's head of each
        // destination and the check for an earlier pending one of its group; what is due at a
        // destination; and the 24-hour give-up. The operator's list reads the given-up ones.
        builder.HasIndex(d => new { d.Destination, d.OrderGroup, d.EventSequence })
            .HasDatabaseName("IX_EventDeliveries_Pending_Destination_OrderGroup_EventSequence")
            .HasFilter(EventDelivery.PendingFilter);
        builder.HasIndex(d => new { d.Destination, d.NextAttemptAt })
            .HasDatabaseName("IX_EventDeliveries_Pending_Destination_NextAttemptAt")
            .HasFilter(EventDelivery.PendingFilter);
        builder.HasIndex(d => d.EventCreatedAt)
            .HasDatabaseName("IX_EventDeliveries_Pending_EventCreatedAt")
            .HasFilter(EventDelivery.PendingFilter);
        builder.HasIndex(d => d.GaveUpAt).HasDatabaseName("IX_EventDeliveries_GaveUpAt");
    }
}

public class DeliveryAttemptEntityConfiguration : IEntityTypeConfiguration<DeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<DeliveryAttempt> builder)
    {
        builder.ToTable(DeliveryAttempt.TableName);

        builder.HasKey(a => a.Id);

        builder.Property(a => a.DeliveryId).IsRequired();
        builder.Property(a => a.At).IsRequired();
        builder.Property(a => a.Outcome).IsRequired().HasMaxLength(DeliveryAttempt.MaxOutcomeLength);

        builder.HasIndex(a => a.DeliveryId).HasDatabaseName("IX_DeliveryAttempts_DeliveryId");
    }
}

public class CallbackAddressEntityConfiguration : IEntityTypeConfiguration<CallbackAddress>
{
    public void Configure(EntityTypeBuilder<CallbackAddress> builder)
    {
        builder.ToTable(CallbackAddress.TableName);

        builder.HasKey(a => a.Id);

        builder.Property(a => a.OwnerSub).IsRequired().HasMaxLength(CallbackAddress.MaxOwnerLength);
        builder.Property(a => a.Url).IsRequired().HasMaxLength(CallbackAddress.MaxUrlLength);
        builder.Property(a => a.Host).IsRequired().HasMaxLength(CallbackAddress.MaxHostLength);
        builder.Property(a => a.Status).IsRequired().HasMaxLength(CallbackAddress.MaxStatusLength);
        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.CodeHash).HasMaxLength(CallbackAddress.CodeHashLength);
        builder.Property(a => a.WrongCodes).IsRequired();
        builder.Property(a => a.Challenges).IsRequired();

        builder.HasIndex(a => a.OwnerSub).HasDatabaseName("IX_CallbackAddresses_OwnerSub");
    }
}

public class CallbackChallengeWindowEntityConfiguration : IEntityTypeConfiguration<CallbackChallengeWindow>
{
    public void Configure(EntityTypeBuilder<CallbackChallengeWindow> builder)
    {
        builder.ToTable(CallbackChallengeWindow.TableName);

        builder.HasKey(w => w.OwnerSub);
        builder.Property(w => w.OwnerSub).HasMaxLength(CallbackAddress.MaxOwnerLength).ValueGeneratedNever();
        builder.Property(w => w.Challenges).IsRequired();
        builder.Property(w => w.WindowStart).IsRequired();
        builder.Property(w => w.Adds).IsRequired();
        builder.Property(w => w.AddWindowStart).IsRequired();
    }
}

public class DeliveryDestinationEntityConfiguration : IEntityTypeConfiguration<DeliveryDestination>
{
    public void Configure(EntityTypeBuilder<DeliveryDestination> builder)
    {
        builder.ToTable(DeliveryDestination.TableName);

        builder.HasKey(d => d.Destination);
        builder.Property(d => d.Destination).HasMaxLength(EventDelivery.MaxDestinationLength).ValueGeneratedNever();
        builder.Property(d => d.Failures).IsRequired();
        builder.Property(d => d.FastInARow).IsRequired();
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
        builder.Property(d => d.Signature).IsRequired().HasMaxLength(EventDelivery.MaxSignatureLength);
        builder.Property(d => d.KeyId).IsRequired().HasMaxLength(EventDelivery.MaxKeyIdLength);
        builder.Property(d => d.CreatedAt).IsRequired();

        builder.HasIndex(d => d.NegotiationId).IsUnique().HasDatabaseName("IX_DealRecords_NegotiationId");
    }
}

public class EventDeliveryLeaseEntityConfiguration : IEntityTypeConfiguration<EventDeliveryLease>
{
    public void Configure(EntityTypeBuilder<EventDeliveryLease> builder)
    {
        builder.ToTable(EventDeliveryLease.TableName);

        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.Holder).HasMaxLength(EventDeliveryLease.MaxHolderLength);

        // The one row, free: inserted by the migration (and by the development schema's create).
        builder.HasData(new { Id = EventDeliveryLease.RowId });
    }
}

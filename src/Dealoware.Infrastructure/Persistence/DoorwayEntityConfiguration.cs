using Dealoware.Domain.Doorway;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T22 (E5.5, task document 2.6, 3.6): the waiting accepts, keyed by their ID. At most one row
/// per offer is waiting (a unique index filtered on the status, the same text on both databases);
/// a participant's waiting accepts by time; an offer's rows by status, for the rejection's check.
/// The status is checked by the database in the table's own create, so it narrows nothing. No
/// foreign key, as <c>EngineEvents</c>. The API may change the table (the approval and the
/// rejection update a row's status).
/// </summary>
public class WaitingAcceptEntityConfiguration : IEntityTypeConfiguration<WaitingAccept>
{
    public const string OfferWaitingIndex = "IX_WaitingAccepts_Offer_Waiting";

    public const string ParticipantIndex = "IX_WaitingAccepts_Participant";

    public const string OfferIndex = "IX_WaitingAccepts_Offer";

    /// <summary>The filter of the one-waiting-per-offer index, the same text on both databases.</summary>
    public const string WaitingFilter = "\"Status\" = 'waiting'";

    public void Configure(EntityTypeBuilder<WaitingAccept> builder)
    {
        builder.ToTable(WaitingAccept.TableName, t => t.HasCheckConstraint(WaitingAccept.StatusCheck, WaitingAccept.StatusCheckSql));
        builder.HasKey(w => w.Id);
        builder.Property(w => w.OfferId).IsRequired();
        builder.Property(w => w.NegotiationId).IsRequired();
        builder.Property(w => w.ParticipantId).IsRequired();
        builder.Property(w => w.BotId).IsRequired();
        builder.Property(w => w.Reasons).IsRequired().HasConversion<int>();
        builder.Property(w => w.Status).IsRequired().HasMaxLength(WaitingAccept.StatusMax);
        builder.Property(w => w.CreatedAt).IsRequired();
        builder.Property(w => w.DecidedAt);
        builder.Property(w => w.DecidedVia).HasMaxLength(WaitingAccept.DecidedViaMax);
        builder.Property(w => w.DecidedByBotId);
        builder.Property(w => w.Version).IsConcurrencyToken().HasDefaultValue(0u);

        builder.HasIndex(w => w.OfferId)
            .IsUnique()
            .HasFilter(WaitingFilter)
            .HasDatabaseName(OfferWaitingIndex);

        builder.HasIndex(w => new { w.ParticipantId, w.CreatedAt })
            .HasDatabaseName(ParticipantIndex);

        builder.HasIndex(w => new { w.OfferId, w.Status })
            .HasDatabaseName(OfferIndex);
    }
}

/// <summary>
/// T22 (E5.7, task document 2.5, 2.8, 3.6): the stop rows, one per negotiation and side (the
/// key). No foreign key. Read and add only for the API's login.
/// </summary>
public class DoorwayStopEntityConfiguration : IEntityTypeConfiguration<DoorwayStop>
{
    public void Configure(EntityTypeBuilder<DoorwayStop> builder)
    {
        builder.ToTable(DoorwayStop.TableName);
        builder.HasKey(s => new { s.NegotiationId, s.Side });
        builder.Property(s => s.Side).HasMaxLength(DoorwayStop.SideMax);
        builder.Property(s => s.Reason).IsRequired().HasMaxLength(DoorwayStop.ReasonMax);
        builder.Property(s => s.CreatedAt).IsRequired();
    }
}

/// <summary>
/// T22 (E5.7 as changed by question 6, task document 2.12, 3.6): the final moves, one per
/// negotiation and side (the key), which refuses a second one, also two at once. No foreign key.
/// Read and add only for the API's login.
/// </summary>
public class DoorwayFinalMoveEntityConfiguration : IEntityTypeConfiguration<DoorwayFinalMove>
{
    public void Configure(EntityTypeBuilder<DoorwayFinalMove> builder)
    {
        builder.ToTable(DoorwayFinalMove.TableName);
        builder.HasKey(m => new { m.NegotiationId, m.Side });
        builder.Property(m => m.Side).HasMaxLength(DoorwayFinalMove.SideMax);
        builder.Property(m => m.Move).IsRequired().HasMaxLength(DoorwayFinalMove.MoveMax);
        builder.Property(m => m.OfferId);
        builder.Property(m => m.BotId).IsRequired();
        builder.Property(m => m.CreatedAt).IsRequired();
    }
}

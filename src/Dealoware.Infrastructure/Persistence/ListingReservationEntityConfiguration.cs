using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T13 (spec §5): the reservations of listings by agreed deals. A new table, the new code's
/// alone, so its unique index and foreign keys narrow nothing the previous release writes
/// (spec §15.2, rule 1). The rule of one agreed deal at a time is the filtered unique index on
/// the listing for rows not released, <see cref="ListingReservation.HoldingIndexName"/>; any
/// number of released rows. Each foreign key restricts a delete: no row is ever deleted, and
/// nothing deletes a listing, a negotiation or an offer row (every delete is soft).
/// </summary>
public class ListingReservationEntityConfiguration : IEntityTypeConfiguration<ListingReservation>
{
    /// <summary>The filter of the holding index, the same text on SQLite and PostgreSQL.</summary>
    public const string HoldingFilter = "\"ReleasedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<ListingReservation> builder)
    {
        builder.ToTable(ListingReservation.TableName);

        builder.HasKey(r => r.Id);

        builder.Property(r => r.ArtifactId).IsRequired();
        builder.Property(r => r.NegotiationId).IsRequired();
        builder.Property(r => r.OfferId).IsRequired();

        builder.Property(r => r.Reason)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(r => r.ReservedAt).IsRequired();
        builder.Property(r => r.ReleasedAt);

        builder.HasOne<Artifact>()
            .WithMany()
            .HasForeignKey(r => r.ArtifactId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Negotiation>()
            .WithMany()
            .HasForeignKey(r => r.NegotiationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Offer>()
            .WithMany()
            .HasForeignKey(r => r.OfferId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => r.ArtifactId)
            .HasDatabaseName(ListingReservation.HoldingIndexName)
            .IsUnique()
            .HasFilter(HoldingFilter);

        builder.HasIndex(r => r.NegotiationId);
        builder.HasIndex(r => r.OfferId);
    }
}

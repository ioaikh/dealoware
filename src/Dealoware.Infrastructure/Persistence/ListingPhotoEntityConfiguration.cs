using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T23 (E1.5, task document 3.2): the photos of listings. A listing's photos in the order of their
/// slots, a person's slots for the daily limit, and the photos whose files the clean-up still has to
/// remove. A listing whose photos have rows cannot be deleted from the database (no listing is
/// today): the rows are how the clean-up finds the files. The API may change the table.
/// </summary>
public class ListingPhotoEntityConfiguration : IEntityTypeConfiguration<ListingPhoto>
{
    public const string ListingIndex = "IX_ListingPhotos_ArtifactId_CreatedAt";

    public const string RequestedByIndex = "IX_ListingPhotos_RequestedBySub_CreatedAt";

    public const string UnsweptIndex = "IX_ListingPhotos_Unswept";

    public const string UnsweptFilter = "\"SweptAt\" IS NULL";

    public void Configure(EntityTypeBuilder<ListingPhoto> builder)
    {
        builder.ToTable(ListingPhoto.TableName);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.ArtifactId).IsRequired();
        builder.Property(p => p.RequestedBySub).IsRequired().HasMaxLength(ListingPhoto.MaxRequestedByLength);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.ShownAt);
        builder.Property(p => p.Width);
        builder.Property(p => p.Height);
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Property(p => p.DeletedAt);
        builder.Property(p => p.SweptAt);
        builder.Property(p => p.Version).IsConcurrencyToken().HasDefaultValue(0u);

        builder.HasOne<Artifact>()
            .WithMany()
            .HasForeignKey(p => p.ArtifactId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.ArtifactId, p.CreatedAt })
            .HasDatabaseName(ListingIndex);

        builder.HasIndex(p => new { p.RequestedBySub, p.CreatedAt })
            .HasDatabaseName(RequestedByIndex);

        builder.HasIndex(p => p.Id)
            .HasFilter(UnsweptFilter)
            .HasDatabaseName(UnsweptIndex);
    }
}

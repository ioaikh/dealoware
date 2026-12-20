using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class ListingPhotoEntityConfiguration : IEntityTypeConfiguration<ListingPhoto>
{
    public void Configure(EntityTypeBuilder<ListingPhoto> builder)
    {
        builder.ToTable(ListingPhoto.TableName);
        builder.HasKey(photo => photo.Id);
        builder.Property(photo => photo.ArtifactId).IsRequired();
        builder.Property(photo => photo.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(photo => photo.Status).IsRequired().HasMaxLength(20);
        builder.Property(photo => photo.TokenHash).HasMaxLength(128);
        builder.Property(photo => photo.ExpiresAt).IsRequired();
        builder.Property(photo => photo.Content);
        builder.Property(photo => photo.ContentType).HasMaxLength(40);
        builder.Property(photo => photo.CreatedAt).IsRequired();
        builder.Property(photo => photo.CheckedAt);
    }
}

public class ProhibitedEntryEntityConfiguration : IEntityTypeConfiguration<ProhibitedEntry>
{
    public void Configure(EntityTypeBuilder<ProhibitedEntry> builder)
    {
        builder.ToTable(ProhibitedEntry.TableName);
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Kind).IsRequired().HasMaxLength(20);
        builder.Property(entry => entry.Text).IsRequired().HasMaxLength(200);
        builder.Property(entry => entry.Outcome).IsRequired().HasMaxLength(20);
        builder.Property(entry => entry.CreatedAt).IsRequired();
    }
}

using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class ArtifactEntityConfiguration : IEntityTypeConfiguration<Artifact>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public void Configure(EntityTypeBuilder<Artifact> builder)
    {
        builder.ToTable("Artifacts");
        builder.HasKey(e => e.Id);
        
        builder.Property(e => e.OwnerParticipantId)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(e => e.Intent)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(e => e.CreatedAt)
            .IsRequired();

        builder.Property(e => e.UpdatedAt);

        builder.HasMany(e => e.Entities)
            .WithOne()
            .HasForeignKey("ArtifactId")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.Values)
            .WithOne()
            .HasForeignKey("ArtifactId")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(e => e.TimePeriods)
            .WithOne()
            .HasForeignKey("ArtifactId")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property<List<string>>("_locations")
            .HasColumnName("Locations")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<List<string>>(v, JsonOptions) ?? new List<string>(),
                new ValueComparer<List<string>>(
                    (c1, c2) => c1 != null && c2 != null && c1.SequenceEqual(c2),
                    c => c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c.ToList()));

        builder.HasIndex(e => e.OwnerParticipantId);
        
        builder.Property(e => e.DeletedAt);
        
        builder.Property(e => e.Version)
            .IsConcurrencyToken()
            .HasDefaultValue(0u);

        // T10a (spec §10): status, kind, category and the US location in three
        // plain columns. Each required one has a database default, the same as
        // the domain's, so an insert of the previous release, which does not
        // name them, gets Active, single and "other". Removed is never stored:
        // the Status column keeps the status a removed listing had.
        builder.Property(e => e.StoredStatus)
            .HasColumnName("Status")
            .HasConversion<int>()
            .HasDefaultValue(ListingStatus.Active);

        builder.Ignore(e => e.Status);

        builder.Property(e => e.Kind)
            .HasConversion<int>()
            .HasDefaultValue(ListingKind.Single);

        builder.Property(e => e.Category)
            .IsRequired()
            .HasMaxLength(ListingCategories.MaxLength)
            .HasDefaultValue(ListingCategories.Default);

        builder.Property(e => e.LocationState)
            .HasMaxLength(Artifact.LocationStateLength);

        builder.Property(e => e.LocationCity)
            .HasMaxLength(Artifact.LocationCityMaxLength);

        builder.Property(e => e.LocationZip)
            .HasMaxLength(Artifact.LocationZipLength);

        // T10b (spec §10): the content version, the type of Version, with a
        // database default of 0, so an insert of the previous release gets 0.
        // Not a concurrency token: Version already is, and moves with it.
        builder.Property(e => e.ContentVersion)
            .HasDefaultValue(0u);

        builder.Ignore(e => e.CanBeEdited);
    }
}

public class SubjectEntityConfiguration : IEntityTypeConfiguration<SubjectEntity>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public void Configure(EntityTypeBuilder<SubjectEntity> builder)
    {
        builder.ToTable("SubjectEntities");
        builder.HasKey(e => e.Id);
        
        builder.Property(e => e.Name)
            .IsRequired()
            .HasMaxLength(4096);
        
        builder.Property(e => e.Description)
            .HasMaxLength(4096);

        builder.HasMany(e => e.Properties)
            .WithOne()
            .HasForeignKey("SubjectEntityId")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Property<List<string>>("_facts")
            .HasColumnName("Facts")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonOptions),
                v => JsonSerializer.Deserialize<List<string>>(v, JsonOptions) ?? new List<string>(),
                new ValueComparer<List<string>>(
                    (c1, c2) => c1 != null && c2 != null && c1.SequenceEqual(c2),
                    c => c.Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                    c => c.ToList()));
    }
}

public class EntityPropertyConfiguration : IEntityTypeConfiguration<EntityProperty>
{
    public void Configure(EntityTypeBuilder<EntityProperty> builder)
    {
        builder.ToTable("EntityProperties");
        builder.HasKey(e => e.Id);
        
        builder.Property(e => e.Name)
            .IsRequired()
            .HasMaxLength(1024);
        
        builder.Property(e => e.Type)
            .IsRequired()
            .HasMaxLength(1024);
        
        builder.Property(e => e.Value)
            .HasMaxLength(1024);
    }
}

public class ArtifactValueConfiguration : IEntityTypeConfiguration<ArtifactValue>
{
    public void Configure(EntityTypeBuilder<ArtifactValue> builder)
    {
        builder.ToTable("ArtifactValues");
        builder.HasKey(e => e.Id);
        
        builder.Property(e => e.Amount)
            .HasPrecision(18, 4);
        
        builder.Property(e => e.Currency)
            .IsRequired()
            .HasMaxLength(16);
    }
}

public class TimePeriodConfiguration : IEntityTypeConfiguration<TimePeriod>
{
    public void Configure(EntityTypeBuilder<TimePeriod> builder)
    {
        builder.ToTable("TimePeriods");
        builder.HasKey(e => e.Id);
        
        builder.Property(e => e.Start).IsRequired();
        builder.Property(e => e.End).IsRequired();
    }
}

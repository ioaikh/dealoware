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

        // T11 (spec §9.6): indexes 2, 3 and 4, the ones declared in the model, so both
        // databases get them. Each holds only Active listings that are not removed, with
        // the condition taken from the one class (spec §9.7). Indexes 1, 5, 6 and 7 are
        // raw SQL on PostgreSQL only (ListingSearchRules.PostgresStatements).
        builder.HasIndex(e => new { e.CreatedAt, e.Id }, ListingSearchRules.NewestIndex)
            .IsDescending(true, true)
            .HasFilter(ListingSearchRules.ActiveCondition);

        builder.HasIndex(e => new { e.LocationState, e.Category, e.CreatedAt, e.Id }, ListingSearchRules.StateCategoryIndex)
            .IsDescending(false, false, true, true)
            .HasFilter(ListingSearchRules.ActiveCondition);

        builder.HasIndex(e => new { e.LocationZip, e.CreatedAt, e.Id }, ListingSearchRules.ZipIndex)
            .IsDescending(false, true, true)
            .HasFilter(ListingSearchRules.ActiveCondition);
        
        builder.Property(e => e.DeletedAt);

        // T24 (ADM-2, task document 3.8): the operator's reason for a removal from a report,
        // nullable with no default: null on every other listing.
        builder.Property(e => e.RemovalReason)
            .HasMaxLength(Artifact.RemovalReasonMax);
        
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

        // T11 (spec §9.3, §12.1): the mark, the type of Version, nullable with no
        // default, so an insert of the previous release, which does not name it, is
        // stale. Not a concurrency token.
        builder.Property(e => e.SearchTextVersion)
            .HasColumnName(ListingSearchRules.MarkColumn);

        // T18 (task document §2.11, §2.13): the two stored sizes and their mark (the type of
        // Version), each nullable with no default, so an insert of the previous release leaves
        // them empty and the listing stale for its sizes. Written by the create, the owner's
        // edit and the refill pass; read by the search's page budget.
        builder.Property(e => e.StoredBytes)
            .HasColumnName(ListingSearchRules.StoredBytesColumn);
        builder.Property(e => e.StoredParts)
            .HasColumnName(ListingSearchRules.StoredPartsColumn);
        builder.Property(e => e.StoredSizeVersion)
            .HasColumnName(ListingSearchRules.StoredSizeVersionColumn);
        builder.Ignore(e => e.SizesInStep);

        // T11 (spec §9.1): the three texts on the listing's own row, as a second entity
        // type of the same table (table splitting). Required, so EF Core keeps no hidden
        // row of nulls; not owned and not included by default, so a read of a listing
        // never selects them (spec §9.5).
        builder.HasOne(e => e.SearchText)
            .WithOne()
            .HasForeignKey<ArtifactSearchText>(s => s.Id);
        builder.Navigation(e => e.SearchText).IsRequired();
    }
}

/// <summary>T11 (spec §9.1): the three text columns of the listing row. Each is text with no length limit, nullable, no default.</summary>
public class ArtifactSearchTextConfiguration : IEntityTypeConfiguration<ArtifactSearchText>
{
    public void Configure(EntityTypeBuilder<ArtifactSearchText> builder)
    {
        builder.ToTable(ListingSearchRules.Table);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.SearchNames).HasColumnName(ListingSearchRules.NamesColumn);
        builder.Property(e => e.SearchDescriptions).HasColumnName(ListingSearchRules.DescriptionsColumn);
        builder.Property(e => e.SearchProperties).HasColumnName(ListingSearchRules.PropertiesColumn);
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

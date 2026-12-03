using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T10 (spec §8.1, §8.2): the EngineSettings table, one row per setting, its
/// key unique, its version the concurrency token as on the other records,
/// and the listing-limit row as seed data, so a migrated database and a test
/// database both have it. T13 (spec §9.1, §15.1) adds the pause-limit row the
/// same way.
/// </summary>
public class EngineSettingEntityConfiguration : IEntityTypeConfiguration<EngineSetting>
{
    public void Configure(EntityTypeBuilder<EngineSetting> builder)
    {
        builder.ToTable("EngineSettings");

        builder.HasKey(s => s.Id);

        builder.Property(s => s.Key)
            .IsRequired()
            .HasMaxLength(EngineSetting.MaxKeyLength);

        builder.HasIndex(s => s.Key)
            .IsUnique();

        builder.Property(s => s.Value)
            .IsRequired()
            .HasMaxLength(EngineSetting.MaxValueLength);

        builder.Property(s => s.Version)
            .IsConcurrencyToken()
            .HasDefaultValue(0u);

        builder.Property(s => s.UpdatedAt);

        // The seeded value is written once, by the migration, and never changed here
        // afterwards: a changed seed would make a later migration write it over the
        // operator's value. A new default is EngineSetting.ListingLimitDefault.
        builder.HasData(
            new
            {
                Id = EngineSetting.ListingLimitId,
                Key = EngineSetting.ListingLimitKey,
                Value = "100",
                Version = 0u
            },
            new
            {
                Id = EngineSetting.PauseLimitId,
                Key = EngineSetting.PauseLimitKey,
                Value = "7",
                Version = 0u
            });
    }
}

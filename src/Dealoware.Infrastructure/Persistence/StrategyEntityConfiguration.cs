using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// EF Core configuration for Strategy entity.
/// Indexes on OwnerParticipantId for owner-scoped queries.
/// T21 (task document 3.6): the eight guardrail columns (<see cref="StrategyGuardrailColumns"/>)
/// and <c>Version</c>, a concurrency token with a database default, as <c>Artifacts.Version</c>.
/// </summary>
public class StrategyEntityConfiguration : IEntityTypeConfiguration<Strategy>
{
    public void Configure(EntityTypeBuilder<Strategy> builder)
    {
        builder.ToTable(Strategy.TableName);

        builder.HasKey(s => s.Id);

        builder.Property(s => s.OwnerParticipantId)
            .IsRequired()
            .HasMaxLength(256);

        builder.Property(s => s.Name)
            .HasMaxLength(StrategyRules.NameMax);

        builder.Property(s => s.StrategyBody)
            .HasMaxLength(StrategyRules.BodyMax);

        builder.Property(s => s.CreatedAt)
            .IsRequired();

        builder.Property(s => s.UpdatedAt)
            .IsRequired();

        builder.Property(s => s.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        StrategyGuardrailColumns.Configure(builder);

        builder.Property(s => s.Version)
            .IsConcurrencyToken()
            .HasDefaultValue(0u);

        // T62 (task document 3.6): the end time's default as a duration, and the "no limit"
        // defaults (not null, database default 0, so the previous release's insert stays valid).
        builder.Property(s => s.EndsAfterMinutes);
        builder.Property(s => s.NoLimitDefaults)
            .IsRequired()
            .HasDefaultValue(0)
            .ValueGeneratedNever();

        builder.Ignore(s => s.Guardrails);

        builder.HasIndex(s => s.OwnerParticipantId)
            .HasDatabaseName("IX_Strategies_OwnerParticipantId");

        builder.HasIndex(s => new { s.OwnerParticipantId, s.IsActive })
            .HasDatabaseName("IX_Strategies_OwnerParticipantId_IsActive");
    }
}

/// <summary>
/// T21 (task document 3.6): a copy per row. One live copy per side and target (a unique index
/// filtered on <c>DetachedAt</c> null), the side's copies by version (a new copy's version), and
/// the live copies of an original (its <c>copies</c>). <c>SourceStrategyId</c> has no foreign key:
/// the copy stands alone. The API may change the table (an edit and a detach update a row); the
/// engine never deletes a copy.
/// </summary>
public class AttachedStrategyEntityConfiguration : IEntityTypeConfiguration<AttachedStrategy>
{
    public const string LiveIndex = "IX_AttachedStrategies_Live";

    public const string SideIndex = "IX_AttachedStrategies_Side";

    public const string SourceLiveIndex = "IX_AttachedStrategies_Source_Live";

    /// <summary>The filter of the two live indexes, the same text on both databases.</summary>
    public const string LiveFilter = "\"DetachedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<AttachedStrategy> builder)
    {
        builder.ToTable(AttachedStrategy.TableName);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.OwnerParticipantId).IsRequired().HasMaxLength(256);
        builder.Property(a => a.TargetKind).IsRequired().HasConversion<int>();
        builder.Property(a => a.TargetId).IsRequired();
        builder.Property(a => a.SourceStrategyId).IsRequired();
        builder.Property(a => a.SourceVersion).IsRequired();
        builder.Property(a => a.Name).HasMaxLength(StrategyRules.NameMax);
        builder.Property(a => a.StrategyBody).HasMaxLength(StrategyRules.BodyMax);

        StrategyGuardrailColumns.Configure(builder);

        builder.Property(a => a.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Property(a => a.AttachedAt).IsRequired();
        builder.Property(a => a.UpdatedAt);
        builder.Property(a => a.DetachedAt);
        builder.Property(a => a.DetachReason).HasMaxLength(AttachedStrategy.DetachReasonMax);
        // T62 (task document 3.6): the listing copy a start copy was made from (no foreign key),
        // and a listing copy's end time as a duration. Both nullable.
        builder.Property(a => a.SourceCopyId);
        builder.Property(a => a.EndsAfterMinutes);
        // T63 (task document 2.8, 2.11, 3.6): which default a copy came from, the type a platform
        // default was chosen for, and the parameters not set. The kind and the bits are not null
        // with a database default 0, so the previous release's insert stays valid and reads "not a
        // default copy" with nothing "not set"; the engine always sends its own value.
        builder.Property(a => a.DefaultKind)
            .IsRequired()
            .HasConversion<int>()
            .HasDefaultValue(StrategyDefaultKind.None)
            .ValueGeneratedNever();
        builder.Property(a => a.DefaultType).HasMaxLength(Dealoware.Domain.Negotiations.NegotiationTypes.CodeMax);
        builder.Property(a => a.NotSet)
            .IsRequired()
            .HasDefaultValue(0)
            .ValueGeneratedNever();
        builder.Ignore(a => a.Guardrails);

        builder.HasIndex(a => new { a.OwnerParticipantId, a.TargetKind, a.TargetId })
            .IsUnique()
            .HasFilter(LiveFilter)
            .HasDatabaseName(LiveIndex);

        builder.HasIndex(a => new { a.OwnerParticipantId, a.TargetKind, a.TargetId, a.Version })
            .HasDatabaseName(SideIndex);

        builder.HasIndex(a => a.SourceStrategyId)
            .HasFilter(LiveFilter)
            .HasDatabaseName(SourceLiveIndex);
    }
}

/// <summary>
/// T62 (task document 2.15, 3.6): a person's default parameters, one row per participant, keyed
/// by the participant's row and removed with it (cascade). The values and the currency are mapped
/// as on <c>Strategies</c>; <c>NoLimit</c> not null with a database default 0; <c>Version</c> the
/// engine's concurrency version. The API may change the table (an insert-or-update per save).
/// </summary>
public class ParticipantStrategyDefaultsEntityConfiguration : IEntityTypeConfiguration<ParticipantStrategyDefaults>
{
    public void Configure(EntityTypeBuilder<ParticipantStrategyDefaults> builder)
    {
        builder.ToTable(ParticipantStrategyDefaults.TableName, t => t.HasCheckConstraint(
            ParticipantStrategyDefaults.EndsAfterMinutesCheck, ParticipantStrategyDefaults.EndsAfterMinutesCheckSql));
        builder.HasKey(d => d.ParticipantId);
        builder.Property(d => d.ParticipantId).ValueGeneratedNever();
        builder.HasOne<Dealoware.Domain.Participants.Participant>()
            .WithMany()
            .HasForeignKey(d => d.ParticipantId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(d => d.EndsAfterMinutes);
        builder.Property(d => d.LowestValue).HasColumnType(StrategyGuardrailColumns.ValueType);
        builder.Property(d => d.HighestValue).HasColumnType(StrategyGuardrailColumns.ValueType);
        builder.Property(d => d.Currency).HasMaxLength(StrategyRules.CurrencyLength);
        builder.Property(d => d.NoLimit).IsRequired().HasDefaultValue(0).ValueGeneratedNever();
        builder.Property(d => d.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Property(d => d.CreatedAt).IsRequired();
        builder.Property(d => d.UpdatedAt).IsRequired();
    }
}

/// <summary>
/// T21 (task document 2.2, 3.6): the eight guardrail columns, the same on <c>Strategies</c> and
/// <c>AttachedStrategies</c>. The two flags are not null with database defaults (true and false),
/// so an insert of the previous release, which does not name them, gets the defaults; the engine
/// always sends its own value (never generated), so a flag set against its default is stored as
/// set. The terms are a JSON array of strings in a text column, null when none.
/// </summary>
internal static class StrategyGuardrailColumns
{
    public const string ValueType = "decimal(18,2)";

    public const string AcceptedTermsColumn = "AcceptedTerms";

    public static void Configure<T>(EntityTypeBuilder<T> builder)
        where T : class
    {
        builder.Property<decimal?>("LowestValue").HasColumnType(ValueType);
        builder.Property<decimal?>("HighestValue").HasColumnType(ValueType);
        builder.Property<string?>("Currency").HasMaxLength(StrategyRules.CurrencyLength);
        builder.Property<int?>("MaxRounds");
        builder.Property<DateTimeOffset?>("LatestEndAt");
        builder.Property<bool>("AcceptNeedsOwner").IsRequired().HasDefaultValue(true).ValueGeneratedNever();
        builder.Property<string?>("AcceptedTermsJson").HasColumnName(AcceptedTermsColumn);
        builder.Property<bool>("StricterAfterDeal").IsRequired().HasDefaultValue(false).ValueGeneratedNever();
    }
}

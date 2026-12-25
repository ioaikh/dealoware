using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T63 (E5.9, task document 2.5, 3.6): the platform's default strategies, keyed by their ID. One
/// row in use for each type: a unique index on the type, filtered on in use and not deleted (one
/// text valid on both databases). The type and the end time are checked by the database in the
/// table's own create, so they narrow nothing. The name and the guidance sized as an original's.
/// <c>Version</c> the engine's concurrency token with a database default, as on <c>Strategies</c>.
/// The API may change the table (the console's create, change, in-use choice and soft delete).
/// </summary>
public class PlatformDefaultStrategyEntityConfiguration : IEntityTypeConfiguration<PlatformDefaultStrategy>
{
    public const string InUseIndex = "IX_PlatformDefaultStrategies_InUse";

    /// <summary>The filter of <see cref="InUseIndex"/>, the same text on SQLite (3.23 and later) and PostgreSQL.</summary>
    public const string InUseFilter = "\"InUse\" = TRUE AND \"DeletedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<PlatformDefaultStrategy> builder)
    {
        builder.ToTable(PlatformDefaultStrategy.TableName, t =>
        {
            t.HasCheckConstraint(PlatformDefaultStrategy.NegotiationTypeCheck, PlatformDefaultStrategy.NegotiationTypeCheckSql);
            t.HasCheckConstraint(PlatformDefaultStrategy.EndsAfterMinutesCheck, PlatformDefaultStrategy.EndsAfterMinutesCheckSql);
        });
        builder.HasKey(p => p.Id);
        builder.Property(p => p.NegotiationType).IsRequired().HasMaxLength(NegotiationTypes.CodeMax);
        builder.Property(p => p.Name).HasMaxLength(StrategyRules.NameMax);
        builder.Property(p => p.StrategyBody).HasMaxLength(StrategyRules.BodyMax);
        builder.Property(p => p.MaxRounds);
        builder.Property(p => p.AcceptedTermsJson);
        builder.Property(p => p.StricterAfterDeal).IsRequired();
        builder.Property(p => p.EndsAfterMinutes).IsRequired();
        builder.Property(p => p.InUse).IsRequired();
        builder.Property(p => p.IsBuiltIn).IsRequired();
        builder.Property(p => p.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.UpdatedAt).IsRequired();
        builder.Property(p => p.DeletedAt);

        builder.HasIndex(p => p.NegotiationType)
            .IsUnique()
            .HasFilter(InUseFilter)
            .HasDatabaseName(InUseIndex);
    }
}

/// <summary>
/// T63 (E5.8, task document 2.6, 2.7, 3.6): a person's own default choices, one row per
/// participant, keyed by the participant's row and removed with it (cascade). The marked original
/// has no foreign key (its delete clears it). The goal is checked by the database in the table's
/// own create. The API may change the table (an insert-or-update per choice).
/// </summary>
public class ParticipantDefaultChoicesEntityConfiguration : IEntityTypeConfiguration<ParticipantDefaultChoices>
{
    public void Configure(EntityTypeBuilder<ParticipantDefaultChoices> builder)
    {
        builder.ToTable(ParticipantDefaultChoices.TableName, t => t.HasCheckConstraint(
            ParticipantDefaultChoices.GoalCheck, ParticipantDefaultChoices.GoalCheckSql));
        builder.HasKey(c => c.ParticipantId);
        builder.Property(c => c.ParticipantId).ValueGeneratedNever();
        builder.HasOne<Dealoware.Domain.Participants.Participant>()
            .WithMany()
            .HasForeignKey(c => c.ParticipantId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Property(c => c.DefaultStrategyId);
        builder.Property(c => c.Goal).HasMaxLength(NegotiationGoals.CodeMax);
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();
    }
}

/// <summary>
/// T63 (task document 2.7, 3.6): each side's goal in a negotiation, one row per negotiation and
/// side (the key). No foreign key, as T22's doorway rows. Read and add only for the API's login.
/// </summary>
public class NegotiationSideGoalEntityConfiguration : IEntityTypeConfiguration<NegotiationSideGoal>
{
    public void Configure(EntityTypeBuilder<NegotiationSideGoal> builder)
    {
        builder.ToTable(NegotiationSideGoal.TableName);
        builder.HasKey(g => new { g.NegotiationId, g.Side });
        builder.Property(g => g.Side).HasMaxLength(NegotiationSideGoal.SideMax);
        builder.Property(g => g.Goal).IsRequired().HasMaxLength(NegotiationGoals.CodeMax);
        builder.Property(g => g.Picked).IsRequired();
        builder.Property(g => g.CreatedAt).IsRequired();
    }
}

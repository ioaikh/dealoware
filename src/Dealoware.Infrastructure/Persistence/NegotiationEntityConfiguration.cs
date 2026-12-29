using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class NegotiationEntityConfiguration : IEntityTypeConfiguration<Negotiation>
{
    /// <summary>T18 (NEG-9): the initiating party and the creation time, for the daily start limit.</summary>
    public const string StartsIndex = "IX_Negotiations_PartyAParticipantId_CreatedAt";

    /// <summary>
    /// T62 (task document 3.6): the negotiations whose start did not run the copy step, by status,
    /// for the fill (2.9). Filtered on the marker false, one text valid on both databases.
    /// </summary>
    public const string StrategyNotCopiedIndex = "IX_Negotiations_StrategyNotCopied";

    /// <summary>
    /// The filter of <see cref="StrategyNotCopiedIndex"/>, the same text on SQLite (3.23 and later)
    /// and PostgreSQL. The fill's query reads <c>NOT "StrategyCopiedAtStart"</c>: PostgreSQL holds
    /// the index's predicate in that same form, so it uses the index; SQLite matches a partial
    /// index's terms by their text and scans instead, which matters only on a development store.
    /// </summary>
    public const string StrategyNotCopiedFilter = "\"StrategyCopiedAtStart\" = FALSE";

    /// <summary>
    /// T63 (task document 2.13, 3.6): the negotiations whose sides have not been given their
    /// defaults, by status, for the fill. Filtered on the new marker false, one text valid on both
    /// databases, as <see cref="StrategyNotCopiedIndex"/>.
    /// </summary>
    public const string DefaultsNotGivenIndex = "IX_Negotiations_DefaultsNotGiven";

    /// <summary>The filter of <see cref="DefaultsNotGivenIndex"/>, the same text on SQLite and PostgreSQL.</summary>
    public const string DefaultsNotGivenFilter = "\"StrategyDefaultsGiven\" = FALSE";

    public void Configure(EntityTypeBuilder<Negotiation> builder)
    {
        builder.ToTable("Negotiations");

        builder.HasKey(n => n.Id);

        builder.Property(n => n.ArtifactId)
            .IsRequired();

        builder.Property(n => n.PartyAParticipantId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(n => n.PartyBParticipantId)
            .IsRequired()
            .HasMaxLength(100);

        // The caller's own intent: at most 50 characters after trimming (T12 spec §4.2).
        builder.Property(n => n.PartyAIntent)
            .IsRequired()
            .HasMaxLength(50);

        // The listing's intent, whole: the listing's own limit, 256 (T12 spec §10.1).
        builder.Property(n => n.PartyBIntent)
            .IsRequired()
            .HasMaxLength(256);

        builder.Property(n => n.Status)
            .IsRequired()
            .HasConversion<int>();

        builder.Property(n => n.StartsAt);
        builder.Property(n => n.EndsAt);
        builder.Property(n => n.CreatedAt).IsRequired();
        builder.Property(n => n.UpdatedAt);

        // T28 (E4.1): each side's contact email with its mark; nullable, no default, so every existing
        // row and every insert of the previous release has none, and the participant's counts.
        builder.Property(n => n.PartyAContactEmail).HasMaxLength(Participant.ContactEmailMax);
        builder.Property(n => n.PartyAContactEmailVerifiedAt);
        builder.Property(n => n.PartyBContactEmail).HasMaxLength(Participant.ContactEmailMax);
        builder.Property(n => n.PartyBContactEmailVerifiedAt);

        builder.HasMany(n => n.Offers)
            .WithOne()
            .HasForeignKey(o => o.NegotiationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(n => n.PartyAParticipantId);
        // T18 (NEG-9, task document §2.5): the caller's starts in the last 24 hours, one index read.
        builder.HasIndex(n => new { n.PartyAParticipantId, n.CreatedAt })
            .HasDatabaseName(StartsIndex);
        builder.HasIndex(n => n.PartyBParticipantId);
        builder.HasIndex(n => n.ArtifactId);
        builder.HasIndex(n => n.Status);
        
        builder.Property(n => n.DeletedAt);

        // T13 (spec §3.5): when it paused; nullable, no default, so every existing row and
        // every insert of the previous release, which does not name it, gets null.
        builder.Property(n => n.PausedAt);
        
        builder.Property(n => n.Version)
            .IsConcurrencyToken()
            .HasDefaultValue(0u);

        // T62 (task document 2.2, 3.6): the marker, not null with a database default false, so
        // every row made before T62 and every insert of the previous release, which does not name
        // it, read "not copied at the start". The engine always sends its own value (never
        // generated), so a start's true is stored as set.
        builder.Property(n => n.StrategyCopiedAtStart)
            .IsRequired()
            .HasDefaultValue(false)
            .ValueGeneratedNever();
        builder.HasIndex(n => n.Status, StrategyNotCopiedIndex)
            .HasFilter(StrategyNotCopiedFilter);

        // T63 (task document 2.13, 3.6): the new marker, mapped as T62's: not null with a
        // database default false, so every row made before T63 and every insert of the previous
        // release read "defaults not given"; the engine always sends its own value.
        builder.Property(n => n.StrategyDefaultsGiven)
            .IsRequired()
            .HasDefaultValue(false)
            .ValueGeneratedNever();
        builder.HasIndex(n => n.Status, DefaultsNotGivenIndex)
            .HasFilter(DefaultsNotGivenFilter);
    }
}

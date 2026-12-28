using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T61 (E1.8, A6, task document 3.1): the stored chains, one row per kind of field, keyed by the ID
/// the code gives the kind. No row is seeded: a kind with none uses the starting setup.
/// </summary>
public class FieldCheckChainEntityConfiguration : IEntityTypeConfiguration<FieldCheckChain>
{
    public void Configure(EntityTypeBuilder<FieldCheckChain> builder)
    {
        builder.ToTable(FieldCheckChain.TableName);
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Kind).IsRequired().HasMaxLength(FieldKinds.MaxLength);
        builder.Property(c => c.Steps).IsRequired().HasMaxLength(FieldCheckChain.MaxStepsLength);
        builder.Property(c => c.EndRule).IsRequired().HasMaxLength(FieldCheckEndRules.MaxLength);
        builder.Property(c => c.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();
        builder.HasIndex(c => c.Kind).IsUnique();
    }
}

/// <summary>
/// T61 (E1.8, A6, task document 3.1): the entries of the term lists. A term stands once for a kind,
/// on one list: the unique index answers a double add.
/// </summary>
public class FieldCheckTermEntityConfiguration : IEntityTypeConfiguration<FieldCheckTerm>
{
    public void Configure(EntityTypeBuilder<FieldCheckTerm> builder)
    {
        builder.ToTable(FieldCheckTerm.TableName);
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Kind).IsRequired().HasMaxLength(FieldKinds.MaxLength);
        builder.Property(t => t.List).IsRequired().HasMaxLength(FieldTermLists.MaxLength);
        builder.Property(t => t.Term).IsRequired().HasMaxLength(FieldCheckTerm.MaxTermLength);
        builder.Property(t => t.CreatedAt).IsRequired();
        builder.HasIndex(t => new { t.Kind, t.Term })
            .IsUnique()
            .HasDatabaseName(FieldCheckTerm.TermIndexName);
    }
}

/// <summary>
/// T61 (E1.8, A6, task document 2.7, 3.1): the words the AI model proposed. One proposal per kind and
/// word, by the word's hash, which a rejected proposal keeps when its word goes.
/// </summary>
public class FieldTermProposalEntityConfiguration : IEntityTypeConfiguration<FieldTermProposal>
{
    public void Configure(EntityTypeBuilder<FieldTermProposal> builder)
    {
        builder.ToTable(FieldTermProposal.TableName);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Kind).IsRequired().HasMaxLength(FieldKinds.MaxLength);
        builder.Property(p => p.List).IsRequired().HasMaxLength(FieldTermLists.MaxLength);
        builder.Property(p => p.Term).HasMaxLength(FieldCheckTerm.MaxTermLength);
        builder.Property(p => p.TermHash).IsRequired().HasMaxLength(FieldTermProposal.TermHashLength);
        builder.Property(p => p.Adapter).IsRequired().HasMaxLength(FieldCheckAdapters.MaxLength);
        builder.Property(p => p.State).IsRequired().HasMaxLength(FieldTermProposal.MaxStateLength);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.DecidedAt);
        builder.Property(p => p.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.HasIndex(p => new { p.Kind, p.TermHash })
            .IsUnique()
            .HasDatabaseName(FieldTermProposal.TermIndexName);
    }
}

/// <summary>
/// T61 (E1.6, task document 2.6, 3.1): the holds of listings, removed with their listing (cascade;
/// no listing row is deleted today). One open hold per listing: the unique index on the listing,
/// filtered on holds not ended, one text valid on both databases. The operator's list of listings on
/// hold reads the same index.
/// </summary>
public class ListingHoldEntityConfiguration : IEntityTypeConfiguration<ListingHold>
{
    public const string OpenFilter = "\"EndedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<ListingHold> builder)
    {
        builder.ToTable(ListingHold.TableName);
        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).ValueGeneratedNever();
        builder.Property(h => h.ArtifactId).IsRequired();
        builder.Property(h => h.Source).IsRequired().HasMaxLength(ListingHold.MaxSourceLength);
        builder.Property(h => h.Field).IsRequired().HasMaxLength(ListingHold.MaxFieldLength);
        builder.Property(h => h.Reason).IsRequired().HasMaxLength(ListingHold.MaxReasonLength);
        builder.Property(h => h.HeldAt).IsRequired();
        builder.Property(h => h.UpdatedAt).IsRequired();
        builder.Property(h => h.EndedAt);
        builder.Property(h => h.EndedBy).HasMaxLength(ListingHold.MaxEndedByLength);
        // T23 (task document 3.2): both null on every row of the release before it.
        builder.Property(h => h.Findings);
        builder.Property(h => h.ReleasedTextHash).HasMaxLength(ListingHold.ReleasedTextHashLength);

        builder.HasOne<Artifact>()
            .WithMany()
            .HasForeignKey(h => h.ArtifactId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(h => h.ArtifactId)
            .IsUnique()
            .HasFilter(OpenFilter)
            .HasDatabaseName(ListingHold.OpenIndexName);

        // T23 (task document 3.2): a listing's holds in their order, the ended ones too.
        builder.HasIndex(h => new { h.ArtifactId, h.HeldAt })
            .HasDatabaseName(ListingHold.HistoryIndexName);
    }
}

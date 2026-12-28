using Dealoware.Domain.Prohibited;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T23 (E1.6, A5, task document 3.2): the prohibited list, categories and terms in one table. A row's
/// matching form stands once for its kind among the rows not deleted: the unique index answers a
/// double add, and a deleted word can be added again. Which outcome a row must have is checked by
/// the database in the table's own create. The API may change the table; it deletes no row.
/// </summary>
public class ProhibitedEntryEntityConfiguration : IEntityTypeConfiguration<ProhibitedEntry>
{
    public const string LiveFilter = "\"DeletedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<ProhibitedEntry> builder)
    {
        builder.ToTable(ProhibitedEntry.TableName, t => t.HasCheckConstraint(ProhibitedEntry.ShapeCheck, ProhibitedEntry.ShapeCheckSql));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).IsRequired().HasMaxLength(ProhibitedEntry.MaxKindLength);
        builder.Property(e => e.Text).IsRequired().HasMaxLength(ProhibitedEntry.MaxTextLength);
        builder.Property(e => e.Normalized).IsRequired().HasMaxLength(ProhibitedEntry.MaxTextLength);
        builder.Property(e => e.CategoryId);
        builder.Property(e => e.Outcome).HasMaxLength(ProhibitedOutcome.MaxLength);
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.DeletedAt);
        builder.Property(e => e.Version).IsConcurrencyToken().HasDefaultValue(0u);

        builder.HasOne<ProhibitedEntry>()
            .WithMany()
            .HasForeignKey(e => e.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.Kind, e.Normalized })
            .IsUnique()
            .HasFilter(LiveFilter)
            .HasDatabaseName(ProhibitedEntry.TextIndexName);

        // Written once, by the migration and by a new Development database, and never changed here
        // afterwards (ProhibitedListStart says why).
        builder.HasData(ProhibitedListStart.Rows.Select(r => (object)new
        {
            r.Id,
            r.Kind,
            r.Text,
            Normalized = ProhibitedForm.WordsOf(r.Text),
            r.CategoryId,
            r.Outcome,
            CreatedAt = ProhibitedListStart.At,
            UpdatedAt = ProhibitedListStart.At,
            Version = 0u
        }));
    }
}

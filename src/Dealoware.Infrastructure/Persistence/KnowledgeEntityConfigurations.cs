using Dealoware.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class KnowledgeFileEntityConfiguration : IEntityTypeConfiguration<KnowledgeFile>
{
    public void Configure(EntityTypeBuilder<KnowledgeFile> builder)
    {
        builder.ToTable(KnowledgeFile.TableName);
        builder.HasKey(f => f.Id);
        builder.Property(f => f.SubjectKind).IsRequired().HasMaxLength(20);
        builder.Property(f => f.SubjectId).IsRequired().HasMaxLength(64);
        builder.Property(f => f.Audience).IsRequired().HasMaxLength(20);
        builder.Property(f => f.Body).IsRequired();
        builder.Property(f => f.Version).IsRequired().IsConcurrencyToken();
        builder.Property(f => f.CreatedAt).IsRequired();
        builder.Property(f => f.UpdatedAt).IsRequired();
        builder.HasIndex(f => new { f.SubjectKind, f.SubjectId, f.Audience }).IsUnique();
    }
}

public class KnowledgeRevisionEntityConfiguration : IEntityTypeConfiguration<KnowledgeRevision>
{
    public void Configure(EntityTypeBuilder<KnowledgeRevision> builder)
    {
        builder.ToTable(KnowledgeRevision.TableName);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.FileId).IsRequired();
        builder.Property(r => r.Version).IsRequired();
        builder.Property(r => r.Body).IsRequired();
        builder.Property(r => r.At).IsRequired();
    }
}

public class KnowledgeSuggestionEntityConfiguration : IEntityTypeConfiguration<KnowledgeSuggestion>
{
    public void Configure(EntityTypeBuilder<KnowledgeSuggestion> builder)
    {
        builder.ToTable(KnowledgeSuggestion.TableName);
        builder.HasKey(s => s.Id);
        builder.Property(s => s.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(s => s.SubjectKind).IsRequired().HasMaxLength(20);
        builder.Property(s => s.SubjectId).IsRequired().HasMaxLength(64);
        builder.Property(s => s.Audience).IsRequired().HasMaxLength(20);
        builder.Property(s => s.Body).IsRequired();
        builder.Property(s => s.Status).IsRequired().HasMaxLength(20);
        builder.Property(s => s.CreatedAt).IsRequired();
        builder.Property(s => s.DecidedAt);
    }
}

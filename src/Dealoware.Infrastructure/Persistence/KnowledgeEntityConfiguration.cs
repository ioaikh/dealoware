using Dealoware.Domain.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T47 (E9.1, task document 2.2, 3.6): the knowledge files. One row per kind, subject, audience and
/// owner (a unique index, which settles two first writes that meet); the owner's files by
/// participant. The kind and the audience are checked by the database in the table's own create, so
/// they narrow nothing. The body's length is checked in code, and kept beside it for the list of a
/// person's files. No foreign key. The API may change the table (a rewrite, an approval, an addition
/// at once).
/// </summary>
public class KnowledgeFileEntityConfiguration : IEntityTypeConfiguration<KnowledgeFile>
{
    public const string SubjectIndex = "IX_KnowledgeFiles_Subject";

    public const string ParticipantIndex = "IX_KnowledgeFiles_Participant";

    public void Configure(EntityTypeBuilder<KnowledgeFile> builder)
    {
        builder.ToTable(KnowledgeFile.TableName, t =>
        {
            t.HasCheckConstraint(KnowledgeFile.SubjectKindCheck, KnowledgeFile.SubjectKindCheckSql);
            t.HasCheckConstraint(KnowledgeFile.AudienceCheck, KnowledgeFile.AudienceCheckSql);
        });
        builder.HasKey(f => f.Id);
        builder.Property(f => f.ParticipantId).IsRequired();
        builder.Property(f => f.SubjectKind).IsRequired().HasMaxLength(KnowledgeSubjectKind.Max);
        builder.Property(f => f.SubjectId).IsRequired();
        builder.Property(f => f.Audience).IsRequired().HasMaxLength(KnowledgeAudience.Max);
        builder.Property(f => f.Body).IsRequired();
        builder.Property(f => f.Size).IsRequired();
        builder.Property(f => f.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Property(f => f.CreatedAt).IsRequired();
        builder.Property(f => f.UpdatedAt).IsRequired();

        builder.HasIndex(f => new { f.SubjectKind, f.SubjectId, f.Audience, f.ParticipantId })
            .IsUnique()
            .HasDatabaseName(SubjectIndex);

        builder.HasIndex(f => f.ParticipantId)
            .HasDatabaseName(ParticipantIndex);
    }
}

/// <summary>
/// T47 (E9.1, KNO-13, task document 2.2, 3.6): a file's history, one row per version of it. The API
/// adds rows and removes the oldest (<see cref="KnowledgeHistory"/>); it changes none.
/// </summary>
public class KnowledgeRevisionEntityConfiguration : IEntityTypeConfiguration<KnowledgeRevision>
{
    public const string FileIndex = "IX_KnowledgeRevisions_File";

    public void Configure(EntityTypeBuilder<KnowledgeRevision> builder)
    {
        builder.ToTable(KnowledgeRevision.TableName);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.FileId).IsRequired();
        builder.Property(r => r.Version).IsRequired();
        builder.Property(r => r.Body).IsRequired();
        builder.Property(r => r.Source).IsRequired().HasMaxLength(KnowledgeRevision.SourceMax);
        builder.Property(r => r.Via).HasMaxLength(KnowledgeRevision.ViaMax);
        builder.Property(r => r.BotId);
        builder.Property(r => r.SuggestionId);
        builder.Property(r => r.CreatedAt).IsRequired();

        builder.HasIndex(r => new { r.FileId, r.Version })
            .IsUnique()
            .HasDatabaseName(FileIndex);
    }
}

/// <summary>
/// T47 (E9.4, task document 2.7, 3.6): the suggestions, by owner, status and time, which also
/// serves the count of those that wait. The status is checked by the database in the table's own
/// create. No foreign key. The API may change the table (the approval and the rejection).
/// </summary>
public class KnowledgeSuggestionEntityConfiguration : IEntityTypeConfiguration<KnowledgeSuggestion>
{
    public const string ParticipantIndex = "IX_KnowledgeSuggestions_Participant";

    public void Configure(EntityTypeBuilder<KnowledgeSuggestion> builder)
    {
        builder.ToTable(KnowledgeSuggestion.TableName, t => t.HasCheckConstraint(KnowledgeSuggestion.StatusCheck, KnowledgeSuggestion.StatusCheckSql));
        builder.HasKey(s => s.Id);
        builder.Property(s => s.ParticipantId).IsRequired();
        builder.Property(s => s.SubjectKind).IsRequired().HasMaxLength(KnowledgeSubjectKind.Max);
        builder.Property(s => s.SubjectId).IsRequired();
        builder.Property(s => s.Audience).IsRequired().HasMaxLength(KnowledgeAudience.Max);
        builder.Property(s => s.Lines).IsRequired();
        builder.Property(s => s.BotId).IsRequired();
        builder.Property(s => s.NegotiationId);
        builder.Property(s => s.Status).IsRequired().HasMaxLength(KnowledgeSuggestion.StatusMax);
        builder.Property(s => s.CreatedAt).IsRequired();
        builder.Property(s => s.DecidedAt);
        builder.Property(s => s.DecidedVia).HasMaxLength(KnowledgeSuggestion.DecidedViaMax);
        builder.Property(s => s.DecidedByBotId);
        builder.Property(s => s.Version).IsConcurrencyToken().HasDefaultValue(0u);

        builder.HasIndex(s => new { s.ParticipantId, s.Status, s.CreatedAt })
            .HasDatabaseName(ParticipantIndex);
    }
}

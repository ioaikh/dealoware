using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>T18 (E6.5): one row per subject and kind, shared by every copy of the engine.</summary>
public class SpeedWindowEntityConfiguration : IEntityTypeConfiguration<SpeedWindow>
{
    public const string SubjectKindIndex = "IX_SpeedWindows_Subject_Kind";

    public void Configure(EntityTypeBuilder<SpeedWindow> builder)
    {
        builder.ToTable(SpeedWindow.TableName);
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Subject).IsRequired().HasMaxLength(SpeedWindow.SubjectMax);
        builder.Property(w => w.Kind).IsRequired().HasMaxLength(SpeedWindow.KindMax);
        builder.Property(w => w.WindowStartedAt).IsRequired();
        builder.Property(w => w.Count).IsRequired();
        builder.HasIndex(w => new { w.Subject, w.Kind })
            .HasDatabaseName(SubjectKindIndex)
            .IsUnique();
    }
}

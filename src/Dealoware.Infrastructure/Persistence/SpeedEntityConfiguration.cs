using Dealoware.Domain.Participants;
using Dealoware.Domain.Speed;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T18 (E6.5, task document §2.4, §2.13): the speed counters, one row per kind and subject, shared
/// by every copy of the engine. The pair is the key the counting statement's
/// <c>ON CONFLICT</c> names; the window's start is indexed for the clean-up. The API may change
/// the table (<see cref="DatabaseTableGrants.MayChange"/>); the clean-up deletes old rows.
/// </summary>
public class SpeedWindowEntityConfiguration : IEntityTypeConfiguration<SpeedWindow>
{
    public const string WindowStartedAtIndex = "IX_SpeedWindows_WindowStartedAt";

    public void Configure(EntityTypeBuilder<SpeedWindow> builder)
    {
        builder.ToTable(SpeedWindow.TableName);
        builder.HasKey(w => new { w.Kind, w.Subject });
        builder.Property(w => w.Kind).IsRequired().HasMaxLength(SpeedWindow.KindMax);
        builder.Property(w => w.Subject).IsRequired().HasMaxLength(SpeedWindow.SubjectMax);
        builder.Property(w => w.WindowStartedAt).IsRequired();
        builder.Property(w => w.Count).IsRequired();
        builder.Property(w => w.ChangedAt).IsRequired();
        builder.HasIndex(w => w.WindowStartedAt).HasDatabaseName(WindowStartedAtIndex);
    }
}

/// <summary>
/// T18 (task document §2.8, §2.13): the tokens <c>POST /auth/token</c> issued, by their
/// <c>jti</c>, so that a revoke by token ID revokes only the caller's own. Written once; the
/// clean-up deletes a row an hour after its token expired.
/// </summary>
public class IssuedTokenEntityConfiguration : IEntityTypeConfiguration<IssuedToken>
{
    public const string ExpiresAtIndex = "IX_IssuedTokens_ExpiresAt";

    public void Configure(EntityTypeBuilder<IssuedToken> builder)
    {
        builder.ToTable(IssuedToken.TableName);
        builder.HasKey(t => t.Jti);
        builder.Property(t => t.Jti).HasMaxLength(IssuedToken.JtiMax);
        builder.Property(t => t.ParticipantId).IsRequired();
        builder.Property(t => t.KeyId).IsRequired();
        builder.Property(t => t.ExpiresAt).IsRequired();
        builder.Property(t => t.CreatedAt).IsRequired();
        builder.HasIndex(t => t.ExpiresAt).HasDatabaseName(ExpiresAtIndex);
    }
}

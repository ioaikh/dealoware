using Dealoware.Domain.Participants;
using Dealoware.Domain.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// T20 (S6, task document 2.5, 3.6): the bots, keyed by their permanent ID, indexed by owner, and
/// unique by the Platform's reference. The API may change the table.
/// </summary>
public class BotEntityConfiguration : IEntityTypeConfiguration<Bot>
{
    public const string ParticipantIndex = "IX_Bots_ParticipantId";

    public const string PlatformRefIndex = "IX_Bots_PlatformRef";

    public void Configure(EntityTypeBuilder<Bot> builder)
    {
        builder.ToTable(Bot.TableName);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.ParticipantId).IsRequired();
        builder.Property(b => b.Name).IsRequired().HasMaxLength(Bot.NameMax);
        builder.Property(b => b.Scope).IsRequired().HasMaxLength(Bot.ScopeMax);
        builder.Property(b => b.PlatformRef).IsRequired().HasMaxLength(Participant.PlatformRefMax);
        builder.Property(b => b.CreatedAt).IsRequired();
        builder.Property(b => b.UpdatedAt);
        builder.Property(b => b.CancelledAt);
        builder.Property(b => b.Version).IsConcurrencyToken().HasDefaultValue(0u);
        builder.Ignore(b => b.IsCancelled);
        builder.HasIndex(b => b.ParticipantId).HasDatabaseName(ParticipantIndex);
        builder.HasIndex(b => b.PlatformRef).IsUnique().HasDatabaseName(PlatformRefIndex);
    }
}

/// <summary>
/// T20 (task document 2.6, 3.6): the passes issued, by their <c>jti</c>, findable by session;
/// the clean-up deletes a row an hour after it expired.
/// </summary>
public class PlatformPassEntityConfiguration : IEntityTypeConfiguration<PlatformPass>
{
    public const string SessionHashIndex = "IX_PlatformPasses_SessionHash";

    public const string ExpiresAtIndex = "IX_PlatformPasses_ExpiresAt";

    public void Configure(EntityTypeBuilder<PlatformPass> builder)
    {
        builder.ToTable(PlatformPass.TableName);
        builder.HasKey(p => p.Jti);
        builder.Property(p => p.Jti).HasMaxLength(PlatformPass.JtiMax);
        builder.Property(p => p.ParticipantId).IsRequired();
        builder.Property(p => p.SessionHash).IsRequired().HasMaxLength(PlatformPass.SessionHashMax);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.ExpiresAt).IsRequired();
        builder.HasIndex(p => p.SessionHash).HasDatabaseName(SessionHashIndex);
        builder.HasIndex(p => p.ExpiresAt).HasDatabaseName(ExpiresAtIndex);
    }
}

/// <summary>
/// T20 (task document 2.9, 3.6): the record of every use of a power, read and add only; one use
/// per key ID and nonce.
/// </summary>
public class PlatformUseEntityConfiguration : IEntityTypeConfiguration<PlatformUse>
{
    public const string AtIndex = "IX_PlatformUses_At";

    public const string ParticipantIndex = "IX_PlatformUses_ParticipantId";

    public void Configure(EntityTypeBuilder<PlatformUse> builder)
    {
        builder.ToTable(PlatformUse.TableName);
        builder.HasKey(u => u.Id);
        builder.Property(u => u.At).IsRequired();
        builder.Property(u => u.Power).IsRequired().HasMaxLength(PlatformUse.PowerMax);
        builder.Property(u => u.Outcome).IsRequired().HasMaxLength(PlatformUse.OutcomeMax);
        builder.Property(u => u.ParticipantId);
        builder.Property(u => u.BotId);
        builder.Property(u => u.ArtifactId);
        builder.Property(u => u.NegotiationId);
        builder.Property(u => u.PassJti).HasMaxLength(PlatformUse.PassJtiMax);
        builder.Property(u => u.PlatformKeyId).IsRequired().HasMaxLength(PlatformUse.KeyIdMax);
        builder.Property(u => u.Nonce).IsRequired().HasMaxLength(PlatformUse.NonceMax);
        builder.Property(u => u.RequestId).HasMaxLength(PlatformUse.RequestIdMax);
        builder.HasIndex(u => u.At).HasDatabaseName(AtIndex);
        builder.HasIndex(u => u.ParticipantId).HasDatabaseName(ParticipantIndex);
        builder.HasIndex(u => new { u.PlatformKeyId, u.Nonce }).IsUnique().HasDatabaseName(PlatformUse.NonceIndex);
    }
}

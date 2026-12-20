using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class BotEntityConfiguration : IEntityTypeConfiguration<Bot>
{
    public void Configure(EntityTypeBuilder<Bot> builder)
    {
        builder.ToTable(Bot.TableName);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.OwnerSub).IsRequired().HasMaxLength(256);
        builder.Property(b => b.Name).IsRequired().HasMaxLength(Bot.NameMax);
        builder.Property(b => b.Scope).IsRequired().HasMaxLength(16);
        builder.Property(b => b.CreatedAt).IsRequired();
        builder.Property(b => b.CancelledAt);
        builder.HasIndex(b => b.OwnerSub);
    }
}

public class UserPassEntityConfiguration : IEntityTypeConfiguration<UserPass>
{
    public void Configure(EntityTypeBuilder<UserPass> builder)
    {
        builder.ToTable(UserPass.TableName);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.ParticipantSub).IsRequired().HasMaxLength(256);
        builder.Property(p => p.TokenHash).IsRequired().HasMaxLength(256);
        builder.Property(p => p.CreatedAt).IsRequired();
        builder.Property(p => p.ExpiresAt).IsRequired();
        builder.HasIndex(p => p.TokenHash).IsUnique();
    }
}

public class PlatformActionEntityConfiguration : IEntityTypeConfiguration<PlatformAction>
{
    public void Configure(EntityTypeBuilder<PlatformAction> builder)
    {
        builder.ToTable(PlatformAction.TableName);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Action).IsRequired().HasMaxLength(64);
        builder.Property(a => a.Subject).IsRequired().HasMaxLength(200);
        builder.Property(a => a.At).IsRequired();
    }
}

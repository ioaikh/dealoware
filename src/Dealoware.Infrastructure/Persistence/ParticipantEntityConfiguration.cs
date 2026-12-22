using Dealoware.Domain.Participants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dealoware.Infrastructure.Persistence;

public class ParticipantEntityConfiguration : IEntityTypeConfiguration<Participant>
{
    public void Configure(EntityTypeBuilder<Participant> builder)
    {
        builder.ToTable("Participants");
        
        builder.HasKey(p => p.Id);
        
        builder.Property(p => p.Sub)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.HasIndex(p => p.Sub)
            .IsUnique();
        
        builder.Property(p => p.DisplayName)
            .HasMaxLength(256);
        
        builder.Property(p => p.LoginEmail)
            .HasMaxLength(256);
        
        builder.Property(p => p.ContactEmail)
            .HasMaxLength(256);
        
        builder.Property(p => p.CreatedAt)
            .IsRequired();

        builder.Property(p => p.UpdatedAt);
        
        builder.Property(p => p.IsActive)
            .IsRequired();
        
        builder.Property(p => p.DeletedAt);
        
        builder.Property(p => p.Version)
            .IsConcurrencyToken()
            .HasDefaultValue(0u);

        // T10 (spec §8.4): nullable, no default; null is "the setting applies".
        builder.Property(p => p.ListingLimitOverride);

        // T20 (task document 3.6): the verified mark, and the Platform's reference, unique (both
        // databases allow several nulls in a unique index: a participant made by open sign-up has none).
        builder.Property(p => p.ContactEmailVerifiedAt);
        builder.Property(p => p.PlatformRef)
            .HasMaxLength(Participant.PlatformRefMax);
        builder.HasIndex(p => p.PlatformRef)
            .IsUnique()
            .HasDatabaseName(PlatformRefIndex);
    }

    /// <summary>T20: one participant per Platform reference.</summary>
    public const string PlatformRefIndex = "IX_Participants_PlatformRef";
}

public class ApiKeyCredentialEntityConfiguration : IEntityTypeConfiguration<ApiKeyCredential>
{
    public void Configure(EntityTypeBuilder<ApiKeyCredential> builder)
    {
        builder.ToTable("ApiKeyCredentials");
        
        builder.HasKey(c => c.Id);
        
        builder.Property(c => c.ParticipantId)
            .IsRequired();
        
        builder.HasIndex(c => c.ParticipantId);
        
        builder.Property(c => c.KeyPrefix)
            .IsRequired()
            .HasMaxLength(16);
        
        builder.HasIndex(c => c.KeyPrefix);
        
        builder.Property(c => c.KeyHash)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(c => c.CreatedAt)
            .IsRequired();
        
        builder.Property(c => c.RevokedAt);

        // T20 (task document 2.5, 3.6): a bot's key, and its scope copied from the bot. A bot has
        // at most one key that is not revoked, held by the database too.
        builder.Property(c => c.BotId);
        builder.Property(c => c.Scope)
            .HasMaxLength(Bot.ScopeMax);
        builder.HasIndex(c => c.BotId)
            .IsUnique()
            .HasFilter(LiveBotKeyFilter)
            .HasDatabaseName(LiveBotKeyIndex);
    }

    /// <summary>T20: one live key per bot.</summary>
    public const string LiveBotKeyIndex = "IX_ApiKeyCredentials_BotId";

    /// <summary>The index's filter, the same text on both databases.</summary>
    public const string LiveBotKeyFilter = "\"BotId\" IS NOT NULL AND \"RevokedAt\" IS NULL";
}

public class RevokedTokenEntityConfiguration : IEntityTypeConfiguration<RevokedToken>
{
    public void Configure(EntityTypeBuilder<RevokedToken> builder)
    {
        builder.ToTable("RevokedTokens");
        
        builder.HasKey(t => t.Jti);
        
        builder.Property(t => t.Jti)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(t => t.Sub)
            .IsRequired()
            .HasMaxLength(256);
        
        builder.Property(t => t.RevokedAt)
            .IsRequired();
        
        builder.Property(t => t.ExpiresAt)
            .IsRequired();
        
        builder.HasIndex(t => t.ExpiresAt);
    }
}

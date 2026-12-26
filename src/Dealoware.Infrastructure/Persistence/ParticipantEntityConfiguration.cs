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

        // T24 (E6.7, task document 3.1, 3.10): the suspension's reason and time, null for everyone
        // who is not suspended; and the participants whose listings search does not show, by sub, for
        // the lookup of "who is shown" (task document 3.3).
        builder.Property(p => p.SuspensionReason)
            .HasMaxLength(Participant.SuspensionReasonMax);
        builder.Property(p => p.SuspendedAt);
        builder.HasIndex(p => p.Sub, NotShownIndex)
            .HasFilter(NotShownFilter);
    }

    /// <summary>T20: one participant per Platform reference.</summary>
    public const string PlatformRefIndex = "IX_Participants_PlatformRef";

    /// <summary>T24: the suspended and the removed participants, by sub.</summary>
    public const string NotShownIndex = "IX_Participants_NotShown";

    /// <summary>The index's filter, the same text on both databases.</summary>
    public const string NotShownFilter = "NOT \"IsActive\" OR \"DeletedAt\" IS NOT NULL";
}

/// <summary>
/// T24 (E6.8, task document 3.9, 3.10): the blocks. At most one live row per pair (a unique index
/// filtered on <c>RemovedAt</c>, the same text on both databases), which also serves the start's
/// check, a person's list and their count. No foreign key. The API may change the table (an unblock
/// marks the row).
/// </summary>
public class ParticipantBlockEntityConfiguration : IEntityTypeConfiguration<ParticipantBlock>
{
    public const string LivePairIndex = "IX_ParticipantBlocks_LivePair";

    public const string LiveFilter = "\"RemovedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<ParticipantBlock> builder)
    {
        builder.ToTable(ParticipantBlock.TableName);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.OwnerSub).IsRequired().HasMaxLength(ParticipantBlock.SubMax);
        builder.Property(b => b.BlockedSub).IsRequired().HasMaxLength(ParticipantBlock.SubMax);
        builder.Property(b => b.CreatedAt).IsRequired();
        builder.Property(b => b.RemovedAt);

        builder.HasIndex(b => new { b.OwnerSub, b.BlockedSub })
            .IsUnique()
            .HasFilter(LiveFilter)
            .HasDatabaseName(LivePairIndex);
    }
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

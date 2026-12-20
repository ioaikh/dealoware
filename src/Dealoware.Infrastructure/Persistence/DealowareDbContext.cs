using Dealoware.Domain.Admin;
using Dealoware.Domain.Events;
using Dealoware.Domain.Assistant;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Ratings;
using Dealoware.Domain.Reports;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Budget;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Settings;
using Dealoware.Domain.Speed;
using Dealoware.Domain.Strategies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dealoware.Infrastructure.Persistence;

public class DealowareDbContext : DbContext
{
    public DbSet<Artifact> Artifacts => Set<Artifact>();
    public DbSet<SubjectEntity> SubjectEntities => Set<SubjectEntity>();
    public DbSet<EntityProperty> EntityProperties => Set<EntityProperty>();
    public DbSet<ArtifactValue> ArtifactValues => Set<ArtifactValue>();
    public DbSet<TimePeriod> TimePeriods => Set<TimePeriod>();
    
    public DbSet<Participant> Participants => Set<Participant>();
    public DbSet<ApiKeyCredential> ApiKeyCredentials => Set<ApiKeyCredential>();
    public DbSet<Bot> Bots => Set<Bot>();
    public DbSet<UserPass> UserPasses => Set<UserPass>();
    public DbSet<PlatformAction> PlatformActions => Set<PlatformAction>();
    public DbSet<RevokedToken> RevokedTokens => Set<RevokedToken>();

    public DbSet<Negotiation> Negotiations => Set<Negotiation>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<AcceptGrant> AcceptGrants => Set<AcceptGrant>();

    public DbSet<Strategy> Strategies => Set<Strategy>();
    public DbSet<StrategyAttachment> StrategyAttachments => Set<StrategyAttachment>();
    public DbSet<WaitingAccept> WaitingAccepts => Set<WaitingAccept>();
    public DbSet<DoorwayMove> DoorwayMoves => Set<DoorwayMove>();
    public DbSet<KnowledgeFile> KnowledgeFiles => Set<KnowledgeFile>();
    public DbSet<KnowledgeRevision> KnowledgeRevisions => Set<KnowledgeRevision>();
    public DbSet<KnowledgeSuggestion> KnowledgeSuggestions => Set<KnowledgeSuggestion>();
    public DbSet<FieldTerm> FieldTerms => Set<FieldTerm>();
    public DbSet<FieldCheckChain> FieldCheckChains => Set<FieldCheckChain>();
    public DbSet<FieldCheckProposal> FieldCheckProposals => Set<FieldCheckProposal>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<Block> Blocks => Set<Block>();
    public DbSet<Standing> Standings => Set<Standing>();
    public DbSet<StandingChange> StandingChanges => Set<StandingChange>();
    public DbSet<DealFeedback> DealFeedbacks => Set<DealFeedback>();
    public DbSet<ListingPhoto> ListingPhotos => Set<ListingPhoto>();
    public DbSet<ProhibitedEntry> ProhibitedEntries => Set<ProhibitedEntry>();

    /// <summary>T18: the shared speed-limit counters.</summary>
    public DbSet<SpeedWindow> SpeedWindows => Set<SpeedWindow>();

    /// <summary>
    /// Stage C #68: Per-Participant budgets for metered Assistant/LLM usage.
    /// </summary>
    public DbSet<ParticipantBudget> ParticipantBudgets => Set<ParticipantBudget>();

    /// <summary>
    /// A7: Admin sessions for CoreOwner authentication.
    /// </summary>
    public DbSet<AdminSession> AdminSessions => Set<AdminSession>();

    /// <summary>
    /// A7: Append-only admin audit log.
    /// </summary>
    public DbSet<AdminAuditEntry> AdminAuditLog => Set<AdminAuditEntry>();

    /// <summary>
    /// A7 Step 3: CoreOwner credential, encrypted TOTP, pending auth, hashed recovery codes.
    /// </summary>
    public DbSet<AdminCoreOwnerAccount> AdminCoreOwnerAccounts => Set<AdminCoreOwnerAccount>();

    public DbSet<AdminRecoveryCode> AdminRecoveryCodes => Set<AdminRecoveryCode>();

    public DbSet<AdminPendingAuth> AdminPendingAuths => Set<AdminPendingAuth>();

    public DbSet<AdminAuthFailureEvent> AdminAuthFailureEvents => Set<AdminAuthFailureEvent>();

    public DbSet<AdminAuthLockout> AdminAuthLockouts => Set<AdminAuthLockout>();

    public DbSet<AdminAuthToken> AdminAuthTokens => Set<AdminAuthToken>();

    /// <summary>
    /// A7 Step 4: hashed single-use password-reset tokens.
    /// </summary>
    public DbSet<AdminPasswordResetToken> AdminPasswordResetTokens => Set<AdminPasswordResetToken>();

    /// <summary>
    /// A7 Step 4: CoreOwner password hash (bootstrap write is Step 2).
    /// </summary>
    public DbSet<AdminCredential> AdminCredentials => Set<AdminCredential>();

    /// <summary>
    /// A7 Step 4 / SC-6: reset IP throttle counters (atomic conditional updates).
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<AdminResetIpCounter> AdminResetIpCounters => Set<AdminResetIpCounter>();

    /// <summary>
    /// A7 Step 2: hashed single-use bootstrap (first-time setup) tokens.
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<AdminBootstrapToken> AdminBootstrapTokens => Set<AdminBootstrapToken>();

    /// <summary>
    /// T04: S-A12 step-up per signed-in session (deleted with the session).
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<AdminSessionStepUp> AdminSessionStepUps => Set<AdminSessionStepUp>();

    /// <summary>
    /// T04: the UXR-A40 recovery-code banner per signed-in session (deleted with the session).
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<AdminSessionRecoveryNotice> AdminSessionRecoveryNotices => Set<AdminSessionRecoveryNotice>();

    /// <summary>
    /// T06a: hashed single-use confirm tokens of admin deletes (deleted with their session).
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<AdminDeleteConfirmToken> AdminDeleteConfirmTokens => Set<AdminDeleteConfirmToken>();

    /// <summary>
    /// T10d: the engine settings, one row per setting; the listing limit is the first.
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<EngineSetting> EngineSettings => Set<EngineSetting>();

    /// <summary>
    /// T13 (spec §5): the reservations of listings by agreed deals; one holding row per
    /// listing at most. Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<ListingReservation> ListingReservations => Set<ListingReservation>();

    public DbSet<OfferOpenSlot> OfferOpenSlots => Set<OfferOpenSlot>();

    public DbSet<OfferHistoryEntry> OfferHistory => Set<OfferHistoryEntry>();

    public DbSet<RequestReceipt> RequestReceipts => Set<RequestReceipt>();

    public DbSet<EngineEvent> EngineEvents => Set<EngineEvent>();

    public DbSet<CallbackAddress> CallbackAddresses => Set<CallbackAddress>();

    public DbSet<DealRecord> DealRecords => Set<DealRecord>();

    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();

    public DealowareDbContext(DbContextOptions<DealowareDbContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.AddInterceptors(SqliteDateTimeOffsetRewriteInterceptor.Instance);
        // Snapshot is design-time SQLite. Npgsql store types (timestamptz, etc.)
        // differ without schema drift. Ignore only on Postgres; SQLite CI asserts
        // HasPendingModelChanges() is false so a missed migration still fails.
        if (HasNpgsqlExtension(optionsBuilder))
        {
            optionsBuilder.ConfigureWarnings(w =>
                w.Ignore(RelationalEventId.PendingModelChangesWarning));
        }
    }

    /// <summary>
    /// Store every DateTimeOffset as UTC. PostgreSQL timestamptz (Npgsql) rejects non-zero offsets;
    /// SQLite keeps working the same way, just with normalized values.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);

        if (Database.IsSqlite())
        {
            configurationBuilder.Properties<DateTimeOffset>()
                .HaveConversion<SqliteSortableUtcDateTimeOffsetConverter>();
            configurationBuilder.Properties<DateTimeOffset?>()
                .HaveConversion<SqliteSortableUtcDateTimeOffsetConverter>();
        }
        else
        {
            configurationBuilder.Properties<DateTimeOffset>()
                .HaveConversion<UtcDateTimeOffsetConverter>();
            configurationBuilder.Properties<DateTimeOffset?>()
                .HaveConversion<UtcDateTimeOffsetConverter>();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        
        modelBuilder.ApplyConfiguration(new ArtifactEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ArtifactSearchTextConfiguration());
        modelBuilder.ApplyConfiguration(new SubjectEntityConfiguration());
        modelBuilder.ApplyConfiguration(new EntityPropertyConfiguration());
        modelBuilder.ApplyConfiguration(new ArtifactValueConfiguration());
        modelBuilder.ApplyConfiguration(new TimePeriodConfiguration());
        
        modelBuilder.ApplyConfiguration(new ParticipantEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ApiKeyCredentialEntityConfiguration());
        modelBuilder.ApplyConfiguration(new BotEntityConfiguration());
        modelBuilder.ApplyConfiguration(new UserPassEntityConfiguration());
        modelBuilder.ApplyConfiguration(new PlatformActionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RevokedTokenEntityConfiguration());

        modelBuilder.ApplyConfiguration(new NegotiationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new OfferEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AcceptGrantEntityConfiguration());
        
        modelBuilder.ApplyConfiguration(new StrategyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StrategyAttachmentEntityConfiguration());
        modelBuilder.ApplyConfiguration(new WaitingAcceptEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DoorwayMoveEntityConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeFileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeRevisionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeSuggestionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new FieldTermEntityConfiguration());
        modelBuilder.ApplyConfiguration(new FieldCheckChainEntityConfiguration());
        modelBuilder.ApplyConfiguration(new FieldCheckProposalEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ReportEntityConfiguration());
        modelBuilder.ApplyConfiguration(new BlockEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StandingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new StandingChangeEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DealFeedbackEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ListingPhotoEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ProhibitedEntryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new SpeedWindowEntityConfiguration());
        
        // Stage C #68: Per-Participant budgets
        modelBuilder.ApplyConfiguration(new ParticipantBudgetEntityConfiguration());
        
        // A7: Admin session and audit tables
        modelBuilder.ApplyConfiguration(new AdminSessionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminAuditEntryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminCoreOwnerAccountEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminRecoveryCodeEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminPendingAuthEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminAuthFailureEventEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminAuthLockoutEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminAuthTokenEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminPasswordResetTokenEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminCredentialEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminResetIpCounterEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminBootstrapTokenEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminSessionStepUpEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminSessionRecoveryNoticeEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AdminDeleteConfirmTokenEntityConfiguration());

        // T10d: the engine settings
        modelBuilder.ApplyConfiguration(new EngineSettingEntityConfiguration());

        // T13: the reservations of listings by agreed deals
        modelBuilder.ApplyConfiguration(new ListingReservationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new OfferOpenSlotEntityConfiguration());
        modelBuilder.ApplyConfiguration(new OfferHistoryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RequestReceiptEntityConfiguration());
        modelBuilder.ApplyConfiguration(new EngineEventEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CallbackAddressEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DealRecordEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryAttemptEntityConfiguration());
    }

    private static bool HasNpgsqlExtension(DbContextOptionsBuilder optionsBuilder)
    {
        foreach (var extension in optionsBuilder.Options.Extensions)
        {
            if (extension.GetType().Name.Contains("Npgsql", StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}

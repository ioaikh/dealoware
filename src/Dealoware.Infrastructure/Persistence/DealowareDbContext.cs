using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Domain.Prohibited;
using Dealoware.Domain.Ratings;
using Dealoware.Domain.Settings;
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
    public DbSet<RevokedToken> RevokedTokens => Set<RevokedToken>();

    public DbSet<Negotiation> Negotiations => Set<Negotiation>();
    public DbSet<Offer> Offers => Set<Offer>();
    public DbSet<AcceptGrant> AcceptGrants => Set<AcceptGrant>();

    public DbSet<Strategy> Strategies => Set<Strategy>();

    /// <summary>T21 (E5.2): the copies of strategies attached to listings and negotiations.</summary>
    public DbSet<AttachedStrategy> AttachedStrategies => Set<AttachedStrategy>();

    /// <summary>T62 (E5.2): a person's default parameters, one row per participant who saved any.</summary>
    public DbSet<ParticipantStrategyDefaults> ParticipantStrategyDefaults => Set<ParticipantStrategyDefaults>();

    /// <summary>T63 (E5.9): the platform's default strategies, kept by the operator.</summary>
    public DbSet<PlatformDefaultStrategy> PlatformDefaultStrategies => Set<PlatformDefaultStrategy>();

    /// <summary>T63 (E5.8): a person's own default choices (the marked original, the usual goal), one row per participant.</summary>
    public DbSet<ParticipantDefaultChoices> ParticipantDefaultChoices => Set<ParticipantDefaultChoices>();

    /// <summary>T63: each side's goal in a negotiation, written once by the start, read and add only.</summary>
    public DbSet<NegotiationSideGoal> NegotiationSideGoals => Set<NegotiationSideGoal>();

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

    /// <summary>
    /// T15 (E3.8): the open-offer slots; one holding row per party per negotiation at most.
    /// Incremental after the frozen 15-table stamp — not a BaselineSchema table.
    /// </summary>
    public DbSet<OfferOpenSlot> OfferOpenSlots => Set<OfferOpenSlot>();

    /// <summary>T16 (E3.7): the offer history, read and add only.</summary>
    public DbSet<OfferHistoryEntry> OfferHistory => Set<OfferHistoryEntry>();

    /// <summary>T16 (E3.4): the receipts of deal actions sent with an Idempotency-Key.</summary>
    public DbSet<RequestReceipt> RequestReceipts => Set<RequestReceipt>();

    /// <summary>T17 (E7.1): the events, written with the changes that caused them.</summary>
    public DbSet<EngineEvent> EngineEvents => Set<EngineEvent>();

    /// <summary>T17 (E7.2): one message per event, recipient and destination.</summary>
    public DbSet<EventDelivery> EventDeliveries => Set<EventDelivery>();

    /// <summary>T17 (E7.2): every try of a delivery, read and add only.</summary>
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();

    /// <summary>T17 (E4.2): the participants' callback addresses.</summary>
    public DbSet<CallbackAddress> CallbackAddresses => Set<CallbackAddress>();

    /// <summary>T17 (E4.2): each participant's challenges in the current hour.</summary>
    public DbSet<CallbackChallengeWindow> CallbackChallengeWindows => Set<CallbackChallengeWindow>();

    /// <summary>T17 (E7.2): the pause of each destination after a failure.</summary>
    public DbSet<DeliveryDestination> DeliveryDestinations => Set<DeliveryDestination>();

    /// <summary>T17 (E4.4): the signed deals, read and add only.</summary>
    public DbSet<DealRecord> DealRecords => Set<DealRecord>();

    /// <summary>T17 (S3): the delivery task's lease, one row.</summary>
    public DbSet<EventDeliveryLease> EventDeliveryLease => Set<EventDeliveryLease>();
    /// <summary>T18 (E6.5): the speed counters every copy shares.</summary>
    public DbSet<Dealoware.Domain.Speed.SpeedWindow> SpeedWindows => Set<Dealoware.Domain.Speed.SpeedWindow>();

    /// <summary>T18 (task document §2.8): the tokens issued, for revoke by token ID.</summary>
    public DbSet<IssuedToken> IssuedTokens => Set<IssuedToken>();

    /// <summary>T20 (S6): the bots, each with one replaceable key.</summary>
    public DbSet<Bot> Bots => Set<Bot>();

    /// <summary>T20 (E6.1 power 2): the passes issued, by session.</summary>
    public DbSet<Dealoware.Domain.Platform.PlatformPass> PlatformPasses => Set<Dealoware.Domain.Platform.PlatformPass>();

    /// <summary>T20 (E6.1): every use of a power, read and add only.</summary>
    public DbSet<Dealoware.Domain.Platform.PlatformUse> PlatformUses => Set<Dealoware.Domain.Platform.PlatformUse>();

    /// <summary>T22 (E5.5): an assistant's doorway accepts that wait for their owner.</summary>
    public DbSet<Dealoware.Domain.Doorway.WaitingAccept> WaitingAccepts => Set<Dealoware.Domain.Doorway.WaitingAccept>();

    /// <summary>T22 (E5.7): the stop rows, one per negotiation and side, read and add only.</summary>
    public DbSet<Dealoware.Domain.Doorway.DoorwayStop> DoorwayStops => Set<Dealoware.Domain.Doorway.DoorwayStop>();

    /// <summary>T22 (E5.7, question 6): a stopped side's one final move, read and add only.</summary>
    public DbSet<Dealoware.Domain.Doorway.DoorwayFinalMove> DoorwayFinalMoves => Set<Dealoware.Domain.Doorway.DoorwayFinalMove>();

    /// <summary>T49 (E10.1): the rating of a participant, a bot or a listing, one row per rated subject.</summary>
    public DbSet<Rating> Ratings => Set<Rating>();

    /// <summary>T49 (E10.2): the feedback after a deal, one row per negotiation and side, read and add only.</summary>
    public DbSet<DealFeedback> DealFeedbacks => Set<DealFeedback>();

    /// <summary>T24 (E8.1): the reports of listings and participants, for the operator's queue.</summary>
    public DbSet<Dealoware.Domain.Reports.Report> Reports => Set<Dealoware.Domain.Reports.Report>();

    /// <summary>T24 (E6.8): who has blocked whom, one live row per pair.</summary>
    public DbSet<ParticipantBlock> ParticipantBlocks => Set<ParticipantBlock>();

    /// <summary>T61 (E1.8): the stored chains of the field checks, one per kind of field.</summary>
    public DbSet<FieldCheckChain> FieldCheckChains => Set<FieldCheckChain>();

    /// <summary>T61 (E1.8): the entries of the term lists.</summary>
    public DbSet<FieldCheckTerm> FieldCheckTerms => Set<FieldCheckTerm>();

    /// <summary>T61 (E1.8, A6): the words the AI model proposed for the lists.</summary>
    public DbSet<FieldTermProposal> FieldTermProposals => Set<FieldTermProposal>();

    /// <summary>T61 (E1.6): the holds of listings; one open hold per listing at most.</summary>
    public DbSet<ListingHold> ListingHolds => Set<ListingHold>();
    /// <summary>T47 (E9.1): the knowledge files, one per kind, subject, audience and owner.</summary>
    public DbSet<KnowledgeFile> KnowledgeFiles => Set<KnowledgeFile>();

    /// <summary>T47 (E9.1): the files' history, the latest 100 changes of each.</summary>
    public DbSet<KnowledgeRevision> KnowledgeRevisions => Set<KnowledgeRevision>();

    /// <summary>T47 (E9.4): what assistants proposed for their owners' files.</summary>
    public DbSet<KnowledgeSuggestion> KnowledgeSuggestions => Set<KnowledgeSuggestion>();

    /// <summary>T23 (E1.5): the photos of listings; their files are in the photo store.</summary>
    public DbSet<ListingPhoto> ListingPhotos => Set<ListingPhoto>();

    /// <summary>T23 (E1.6, A5): the prohibited list, categories and terms.</summary>
    public DbSet<ProhibitedEntry> ProhibitedEntries => Set<ProhibitedEntry>();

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
        modelBuilder.ApplyConfiguration(new RevokedTokenEntityConfiguration());

        modelBuilder.ApplyConfiguration(new NegotiationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new OfferEntityConfiguration());
        modelBuilder.ApplyConfiguration(new AcceptGrantEntityConfiguration());
        
        modelBuilder.ApplyConfiguration(new StrategyEntityConfiguration());
        // T21: the copies attached to listings and negotiations
        modelBuilder.ApplyConfiguration(new AttachedStrategyEntityConfiguration());
        // T62: a person's default parameters
        modelBuilder.ApplyConfiguration(new ParticipantStrategyDefaultsEntityConfiguration());
        // T63: the platform's default strategies, a person's default choices and each side's goal
        modelBuilder.ApplyConfiguration(new PlatformDefaultStrategyEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ParticipantDefaultChoicesEntityConfiguration());
        modelBuilder.ApplyConfiguration(new NegotiationSideGoalEntityConfiguration());
        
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

        // T15: the open-offer slots, one open offer per party per negotiation
        modelBuilder.ApplyConfiguration(new OfferOpenSlotEntityConfiguration());

        // T16: the offer history and the receipts of deal actions sent with a key
        modelBuilder.ApplyConfiguration(new OfferHistoryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RequestReceiptEntityConfiguration());

        // T17: events, deliveries, callback addresses, the signed deal, the delivery lease
        modelBuilder.ApplyConfiguration(new EngineEventEntityConfiguration());
        modelBuilder.ApplyConfiguration(new EventDeliveryEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryAttemptEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CallbackAddressEntityConfiguration());
        modelBuilder.ApplyConfiguration(new CallbackChallengeWindowEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryDestinationEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DealRecordEntityConfiguration());
        modelBuilder.ApplyConfiguration(new EventDeliveryLeaseEntityConfiguration());
        // T18: the speed counters and the issued tokens
        modelBuilder.ApplyConfiguration(new SpeedWindowEntityConfiguration());
        modelBuilder.ApplyConfiguration(new IssuedTokenEntityConfiguration());
        // T20: the bots, the passes and the record of the Platform's uses
        modelBuilder.ApplyConfiguration(new BotEntityConfiguration());
        modelBuilder.ApplyConfiguration(new PlatformPassEntityConfiguration());
        modelBuilder.ApplyConfiguration(new PlatformUseEntityConfiguration());
        // T22: the waiting accepts, the stop rows and the final moves of the doorway
        modelBuilder.ApplyConfiguration(new WaitingAcceptEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DoorwayStopEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DoorwayFinalMoveEntityConfiguration());
        // T49: the ratings and the feedback after a deal
        modelBuilder.ApplyConfiguration(new RatingEntityConfiguration());
        modelBuilder.ApplyConfiguration(new DealFeedbackEntityConfiguration());
        // T24: the reports and the blocks
        modelBuilder.ApplyConfiguration(new ReportEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ParticipantBlockEntityConfiguration());
        // T61: the field checks' chains, term lists and proposed words, and the holds of listings
        modelBuilder.ApplyConfiguration(new FieldCheckChainEntityConfiguration());
        modelBuilder.ApplyConfiguration(new FieldCheckTermEntityConfiguration());
        modelBuilder.ApplyConfiguration(new FieldTermProposalEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ListingHoldEntityConfiguration());
        // T47: the knowledge files, their history and the suggestions
        modelBuilder.ApplyConfiguration(new KnowledgeFileEntityConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeRevisionEntityConfiguration());
        modelBuilder.ApplyConfiguration(new KnowledgeSuggestionEntityConfiguration());
        // T23: the photos of listings and the prohibited list
        modelBuilder.ApplyConfiguration(new ListingPhotoEntityConfiguration());
        modelBuilder.ApplyConfiguration(new ProhibitedEntryEntityConfiguration());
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

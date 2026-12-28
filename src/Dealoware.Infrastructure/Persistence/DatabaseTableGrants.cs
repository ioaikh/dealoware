namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// H3, after every migration (design §7 step 6b): what the long-lived API login
/// (<see cref="DatabaseRoles.AppRole"/>) may do to each table of the model.
/// <para>
/// Every table in <see cref="DealowareDbContext"/> must be in exactly one of
/// the two lists. <c>DatabaseTableGrantsTests</c> fails when a table is added to
/// the model without being put in one of them, and <c>migrate</c> refuses a
/// database that holds a table in neither.
/// </para>
/// <list type="bullet">
///   <item><see cref="MayChange"/>: read, add, change and remove.</item>
///   <item><see cref="ReadAndAddOnly"/>: read and add; never change or remove.</item>
/// </list>
/// The EF Core history table is neither: the API may only read it.
/// </summary>
public static class DatabaseTableGrants
{
    /// <summary>The EF Core history table: the API may only read it.</summary>
    public const string HistoryTable = DatabaseMigrationBaseline.HistoryTableName;

    /// <summary>The admin audit log: the API may only read it and add to it.</summary>
    public const string AuditTable = "AdminAuditLog";

    /// <summary>T16 (E3.7): the offer history: the API may only read it and add to it.</summary>
    public const string OfferHistoryTable = "OfferHistory";

    /// <summary>T17 (E7.2): every try of a delivery: the API may only read it and add to it.</summary>
    public const string DeliveryAttemptsTable = "DeliveryAttempts";

    /// <summary>T17 (E4.4): the signed deals: the API may only read them and add to them.</summary>
    public const string DealRecordsTable = "DealRecords";

    /// <summary>T20 (E6.1): every use of a power: the API may only read it and add to it.</summary>
    public const string PlatformUsesTable = "PlatformUses";

    /// <summary>T22 (E5.7): the doorway's stop rows: the API may only read them and add to them.</summary>
    public const string DoorwayStopsTable = "DoorwayStops";

    /// <summary>T22 (E5.7, question 6): the final moves: the API may only read them and add to them.</summary>
    public const string DoorwayFinalMovesTable = "DoorwayFinalMoves";

    /// <summary>T63: each side's goal in a negotiation: the API may only read them and add to them.</summary>
    public const string NegotiationSideGoalsTable = "NegotiationSideGoals";

    /// <summary>T49 (E10.2): the feedback after a deal: the API may only read it and add to it.</summary>
    public const string DealFeedbacksTable = "DealFeedbacks";

    /// <summary>Tables the API may read, add to, change and remove from.</summary>
    public static readonly IReadOnlyList<string> MayChange =
    [
        // Engine
        "AcceptGrants",
        "ApiKeyCredentials",
        "Artifacts",
        "ArtifactValues",
        // T21: a copy's edit and its detach update its row; the engine never deletes one (the
        // delete scan of DatabaseCheckCommandTests keeps it out of HardDeleteTables).
        "AttachedStrategies",
        "CallbackAddresses",
        "CallbackChallengeWindows",
        "DeliveryDestinations",
        "EngineEvents",
        "EngineSettings",
        "EntityProperties",
        "EventDeliveries",
        "EventDeliveryLease",
        "ListingReservations",
        "Negotiations",
        "OfferOpenSlots",
        "Offers",
        "Participants",
        // T62: a person's default parameters, written by an insert-or-update per save.
        "ParticipantStrategyDefaults",
        "RequestReceipts",
        "RevokedTokens",
        "Strategies",
        "SubjectEntities",
        "TimePeriods",

        // Admin console
        "AdminAuthFailureEvents",
        "AdminAuthLockouts",
        "AdminAuthTokens",
        "AdminBootstrapTokens",
        "AdminCoreOwnerAccounts",
        "AdminCredentials",
        "AdminDeleteConfirmTokens",
        "AdminPasswordResetTokens",
        "AdminPendingAuths",
        "AdminRecoveryCodes",
        "AdminResetIpCounters",
        "AdminSessionRecoveryNotices",
        "AdminSessions",
        "AdminSessionStepUps",

        // T18: the speed counters and the issued tokens, beside the admin lockout's tables: the
        // counting statement adds and changes counters; the clean-up removes old rows of both.
        "IssuedTokens",
        "SpeedWindows",

        // T20: the bots (made, re-keyed and cancelled by the Platform) and the pass records
        // (written at issue, removed by the clean-up).
        "Bots",
        "PlatformPasses",

        // T22: a waiting accept's status changes at its approval or rejection.
        "WaitingAccepts",

        // T63: the platform's default strategies (the console's create, change, in-use choice
        // and soft delete) and a person's default choices (an insert-or-update per choice).
        "PlatformDefaultStrategies",
        "ParticipantDefaultChoices",

        // T49: a rating is changed in place by the Platform's power 4 (its history is the Platform's).
        "Ratings",

        // T24: a report's status moves at the operator's decision, and an unblock marks its row;
        // the engine deletes neither.
        "ParticipantBlocks",
        "Reports",

        // T61: the field checks' chains, term lists and proposed words (the console writes them; a
        // list's entry is deleted for good), and the holds of listings, which a release ends.
        "FieldCheckChains",
        "FieldCheckTerms",
        "FieldTermProposals",
        "ListingHolds",
        // T47: the knowledge files (rewritten), their history (its oldest rows removed) and the
        // suggestions (approved or rejected).
        "KnowledgeFiles",
        "KnowledgeRevisions",
        "KnowledgeSuggestions",
        // T23: a photo's row moves with its state, and a delete marks it; the operator changes the
        // prohibited list, whose delete is soft. The engine deletes neither.
        "ListingPhotos",
        "ProhibitedEntries",
    ];

    /// <summary>Tables the API may read and add to, and never change or remove from.</summary>
    public static readonly IReadOnlyList<string> ReadAndAddOnly =
    [
        AuditTable,
        OfferHistoryTable,
        DeliveryAttemptsTable,
        DealRecordsTable,
        PlatformUsesTable,
        // T22: a stop row and a final move are written once and never changed or removed.
        DoorwayStopsTable,
        DoorwayFinalMovesTable,
        // T63: a side's goal is written once by the start and never changed (T52 changes the
        // grant if it deletes them).
        NegotiationSideGoalsTable,
        // T49: a side gives its feedback once; it is never changed or removed (T52 changes the
        // grant if it deletes them).
        DealFeedbacksTable,
    ];
}

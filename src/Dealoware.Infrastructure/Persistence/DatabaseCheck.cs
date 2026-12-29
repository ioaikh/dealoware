using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Npgsql;

namespace Dealoware.Infrastructure.Persistence;

/// <summary>
/// The read-only check behind <c>dbcheck</c>: what a database holds up to a moment (the
/// cutoff), in a form that can be compared between two databases without printing any data.
/// Used by the restore test, which runs it against the live database (some minutes after the
/// cutoff) and against a copy restored to the cutoff.
/// <list type="bullet">
///   <item>For each table of the model, the number of rows created at or before the cutoff
///     (<see cref="CreatedColumns"/>, or through the artifact a row belongs to while that artifact
///     has not changed since, <see cref="ParentCuts"/>), the rows no cut reaches (a table with no
///     creation time: all of them), and whether the engine hard-deletes rows from it
///     (<see cref="HardDeleteTables"/>).</item>
///   <item>The newest migration's ID.</item>
///   <item>The known records: up to <see cref="KnownRecords"/> of the newest rows created at or
///     before the cutoff that have not changed since it (<see cref="ChangedColumns"/>), each as
///     a SHA-256 of its primary key and a SHA-256 of all its stored columns, but those of
///     <see cref="UnhashedColumns"/>. A row changed on
///     the live database after the cutoff is left out there, so it cannot make two equal
///     backups look different; the restore test compares the records both sides hold. For
///     <c>Artifacts</c> the hash leaves out the five search columns (T11 spec §12.4): the refill
///     pass writes them without moving <c>UpdatedAt</c>, so a listing refilled after the cutoff
///     would otherwise differ between the live database and a copy restored to the cutoff.</item>
/// </list>
/// Everything runs in one read-only, repeatable-read transaction (<see cref="BeginReadOnlyAsync"/>),
/// which is rolled back. PostgreSQL only. No column value leaves this class: only counts,
/// hashes, table and column names and the migration ID.
/// </summary>
public static class DatabaseCheck
{
    public const string ApplicationName = "dealoware-dbcheck";

    /// <summary>The most known records given per table.</summary>
    public const int KnownRecords = 5;

    /// <summary>
    /// Each table of the model and the column that holds the time its row was created, or
    /// <c>null</c> when the table has none (its rows are then all counted). Every table of the
    /// model must be listed: <c>DatabaseCheckCommandTests</c> fails when one is missing.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string?> CreatedColumns =
        new SortedDictionary<string, string?>(StringComparer.Ordinal)
        {
            // Engine
            ["AcceptGrants"] = "CreatedAt",
            ["ApiKeyCredentials"] = "CreatedAt",
            ["Artifacts"] = "CreatedAt",
            ["ArtifactValues"] = null,
            // T21: a copy is made once, at its attach.
            ["AttachedStrategies"] = "AttachedAt",
            ["Bots"] = "CreatedAt",
            ["CallbackAddresses"] = "CreatedAt",
            ["CallbackChallengeWindows"] = null,
            // T49: a side's feedback after a deal, written once.
            ["DealFeedbacks"] = "CreatedAt",
            ["DealRecords"] = "CreatedAt",
            ["DeliveryAttempts"] = "At",
            ["DeliveryDestinations"] = null,
            // T22: a stop row and a final move, each written once.
            ["DoorwayFinalMoves"] = "CreatedAt",
            ["DoorwayStops"] = "CreatedAt",
            ["EngineEvents"] = "CreatedAt",
            ["EngineSettings"] = null,
            ["EntityProperties"] = null,
            ["EventDeliveries"] = "CreatedAt",
            ["EventDeliveryLease"] = null,
            // T61: a chain's first save stamps CreatedAt; an entry and a proposal are made once.
            ["FieldCheckChains"] = "CreatedAt",
            ["FieldCheckTerms"] = "CreatedAt",
            ["FieldTermProposals"] = "CreatedAt",
            ["IssuedTokens"] = "CreatedAt",
            // T47: a file is made by its first write; a revision and a suggestion are made once.
            ["KnowledgeFiles"] = "CreatedAt",
            ["KnowledgeRevisions"] = "CreatedAt",
            ["KnowledgeSuggestions"] = "CreatedAt",
            // T61: a hold is opened once, by the check in doubt.
            ["ListingHolds"] = "HeldAt",
            // T23: a photo's row is made once, at its slot.
            ["ListingPhotos"] = "CreatedAt",
            ["ListingReservations"] = "ReservedAt",
            // T63: a side's goal is written once by the start.
            ["NegotiationSideGoals"] = "CreatedAt",
            ["Negotiations"] = "CreatedAt",
            ["OfferHistory"] = "CreatedAt",
            ["OfferOpenSlots"] = "CreatedAt",
            ["Offers"] = "CreatedAt",
            // T24: a block is made once; an unblock marks it.
            ["ParticipantBlocks"] = "CreatedAt",
            // T63: a person's default choices, stamped at the row's first save.
            ["ParticipantDefaultChoices"] = "CreatedAt",
            ["Participants"] = "CreatedAt",
            // T62: a row's first save stamps CreatedAt; UpdatedAt moves with every save.
            ["ParticipantStrategyDefaults"] = "CreatedAt",
            // T63: a platform default strategy, made once (the console's create or the seed).
            ["PlatformDefaultStrategies"] = "CreatedAt",
            // T20: a pass record and a use of a power, each written once.
            ["PlatformPasses"] = "CreatedAt",
            ["PlatformUses"] = "At",
            // T23: a row of the prohibited list, the starting ones with their fixed time.
            ["ProhibitedEntries"] = "CreatedAt",
            // T49: a rating's first set stamps CreatedAt; UpdatedAt moves with every change.
            ["Ratings"] = "CreatedAt",
            // T24: a report is made once, by the reporter.
            ["Reports"] = "CreatedAt",
            ["RequestReceipts"] = "CreatedAt",
            ["RevokedTokens"] = "RevokedAt",
            // T18: a counter has no creation time of its own, as AdminResetIpCounters.
            ["SpeedWindows"] = null,
            ["Strategies"] = "CreatedAt",
            ["SubjectEntities"] = null,
            ["TimePeriods"] = null,
            // T22: a waiting accept is made once, when the accept waits.
            ["WaitingAccepts"] = "CreatedAt",

            // Admin console
            ["AdminAuditLog"] = "Timestamp",
            ["AdminAuthFailureEvents"] = "OccurredAt",
            ["AdminAuthLockouts"] = null,
            ["AdminAuthTokens"] = "CreatedAt",
            ["AdminBootstrapTokens"] = "CreatedAt",
            ["AdminCoreOwnerAccounts"] = "CreatedAt",
            ["AdminCredentials"] = null,
            ["AdminDeleteConfirmTokens"] = "CreatedAt",
            ["AdminPasswordResetTokens"] = "CreatedAt",
            ["AdminPendingAuths"] = "CreatedAt",
            ["AdminRecoveryCodes"] = "CreatedAt",
            ["AdminResetIpCounters"] = null,
            ["AdminSessionRecoveryNotices"] = "CreatedAt",
            ["AdminSessions"] = "CreatedAt",
            ["AdminSessionStepUps"] = null,
        };

    /// <summary>
    /// T11 (spec §12.4): the columns a known record's hash leaves out, by table. The hash then
    /// reads the table's other columns, in their order, as <c>ROW(...)::text</c>, which is the
    /// same text as the whole row when none of them exists. The output keeps its shape.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> UnhashedColumns =
        new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            // T18 (task document §2.13): and the three stored-size columns, written by the same pass.
            [ListingSearchRules.Table] = ListingSearchRules.RefilledColumns,
            // T28: the delivery task writes its one row in every pass, and no column of it holds the
            // time of the last write on every engine (PlatformSeenAt only where the Platform's
            // address is set). PlatformDeliveriesFrom, set once, stays in the hash.
            ["EventDeliveryLease"] = ["Holder", "LapsesAt", "PlatformSeenAt"],
            // T62 (task document 2.9, 3.7): the strategy fill sets the marker without moving
            // UpdatedAt, so a negotiation filled after the cutoff would otherwise differ from a
            // copy restored to it.
            // T63 (task document 2.13, 3.7): the fill sets the new marker without moving UpdatedAt,
            // as T62's.
            ["Negotiations"] = ["StrategyCopiedAtStart", "StrategyDefaultsGiven"],
            // T62e (task document 2.9, 3.7): the conversion of the originals' end-time dates to
            // durations moves neither Version nor UpdatedAt, so an original converted after the
            // cutoff would otherwise differ from a copy restored to it. For a time only: remove
            // this entry in the first release after every environment's migrate step has printed
            // "Strategy end times converted" and 35 days have passed (the oldest backup a restore
            // test uses is then later than the conversion). Task document 5.4 tracks it.
            ["Strategies"] = ["EndsAfterMinutes", "LatestEndAt"],
        };

    /// <summary>
    /// The columns that are set to the current time when a row changes. A row is "unchanged
    /// since the cutoff" when each of them is null or at or before it. Tables not listed have
    /// no such column: their rows are written once (or the change leaves no time behind).
    /// <c>DatabaseCheckCommandTests</c> checks that each is a time column of the model.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> ChangedColumns =
        new SortedDictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ApiKeyCredentials"] = ["RevokedAt"],
            ["Artifacts"] = ["UpdatedAt", "DeletedAt"],
            // T21: a copy's edit sets UpdatedAt, its detach (and its replace) DetachedAt. An
            // original's every edit and its delete move Strategies.UpdatedAt; an attach does not.
            // T63f: the migrate step's full pass sets UpdatedAt on a copy whose not-set bit it
            // clears, so NotSet stays in the hash (the owner's answer of 25 December 2026, 17:48 ET).
            ["AttachedStrategies"] = ["UpdatedAt", "DetachedAt"],
            // T20: a key replace and a cancel set UpdatedAt (the cancel with CancelledAt).
            ["Bots"] = ["UpdatedAt"],
            ["CallbackAddresses"] = ["ProvedAt", "RemovedAt", "ChallengeWindowStart"],
            ["CallbackChallengeWindows"] = ["WindowStart", "AddWindowStart"],
            // T28: every try, a failed one too, sets LastTriedAt, whatever else it moves.
            ["DeliveryDestinations"] = ["LastTriedAt"],
            ["EngineEvents"] = ["ExpandedAt"],
            ["EngineSettings"] = ["UpdatedAt"],
            ["EventDeliveries"] = ["LastTriedAt", "DeliveredAt", "GaveUpAt", "DroppedAt"],
            // T61: every save of a chain sets UpdatedAt; the operator's decision on a proposed word
            // DecidedAt; a new doubt and the end of a hold UpdatedAt (the end with EndedAt).
            ["FieldCheckChains"] = ["UpdatedAt"],
            ["FieldTermProposals"] = ["DecidedAt"],
            ["ListingHolds"] = ["UpdatedAt", "EndedAt"],
            // T47: every change of a file sets UpdatedAt; the approval and the rejection of a
            // suggestion set DecidedAt with the status. A revision never changes.
            ["KnowledgeFiles"] = ["UpdatedAt"],
            ["KnowledgeSuggestions"] = ["DecidedAt"],
            // T23: every write of a photo's row sets UpdatedAt, whichever other time it moves; its
            // delete DeletedAt too.
            ["ListingPhotos"] = ["UpdatedAt", "DeletedAt"],
            ["ListingReservations"] = ["ReleasedAt"],
            ["Negotiations"] = ["UpdatedAt", "DeletedAt"],
            ["OfferOpenSlots"] = ["ReleasedAt"],
            ["Offers"] = ["UpdatedAt", "DeletedAt"],
            // T24: an unblock sets RemovedAt.
            ["ParticipantBlocks"] = ["RemovedAt"],
            // T63: every choice (the mark, the goal) sets UpdatedAt.
            ["ParticipantDefaultChoices"] = ["UpdatedAt"],
            ["Participants"] = ["UpdatedAt", "DeletedAt"],
            // T62: every save of a person's defaults sets UpdatedAt.
            ["ParticipantStrategyDefaults"] = ["UpdatedAt"],
            // T63: the console's change and in-use choice set UpdatedAt, its soft delete DeletedAt,
            // as on Artifacts.
            ["PlatformDefaultStrategies"] = ["UpdatedAt", "DeletedAt"],
            // T23: every change of a row sets UpdatedAt, its soft delete DeletedAt too.
            ["ProhibitedEntries"] = ["UpdatedAt", "DeletedAt"],
            // T49: every change of a rating, a bot's lowering with its participant's included.
            ["Ratings"] = ["UpdatedAt"],
            // T24: the operator's decision sets DecidedAt with the status.
            ["Reports"] = ["DecidedAt"],
            // T18: every write of a counter sets ChangedAt, so a counter moved after the cutoff is
            // left out of the live side's known records.
            ["SpeedWindows"] = ["ChangedAt"],
            ["Strategies"] = ["UpdatedAt"],
            // T22: the approval and the rejection set DecidedAt with the status.
            ["WaitingAccepts"] = ["DecidedAt"],

            ["AdminAuthLockouts"] = ["StartedAt"],
            ["AdminAuthTokens"] = ["ConsumedAt"],
            ["AdminBootstrapTokens"] = ["ConsumedAt"],
            ["AdminCoreOwnerAccounts"] = ["FactorAttemptWindowStartedAt", "FactorLockedUntil", "TotpEnrolledAt"],
            ["AdminCredentials"] = ["PasswordUpdatedAt"],
            ["AdminDeleteConfirmTokens"] = ["ConsumedAt"],
            ["AdminPasswordResetTokens"] = ["ConsumedAt"],
            ["AdminPendingAuths"] = ["ConsumedAt"],
            ["AdminRecoveryCodes"] = ["UsedAt"],
            ["AdminResetIpCounters"] = ["WindowStartedAt", "LockedUntil"],
            ["AdminSessions"] = ["LastActivityAt"],
            ["AdminSessionStepUps"] = ["SteppedUpAt", "CodesIssuedAt"],
        };

    /// <summary>
    /// The tables the engine hard-deletes rows from (expired or used tokens, sessions, recovery
    /// codes, failure events, a listing's content rows, which the owner's edit replaces, and the
    /// oldest changes of a knowledge file).
    /// Their count on the live database may be lower than on a copy
    /// restored to an earlier moment. <c>DatabaseCheckCommandTests</c> scans the source for
    /// deletes, and the cascades they set off in the model, and fails when they and this list differ.
    /// </summary>
    public static readonly IReadOnlyList<string> HardDeleteTables =
    [
        "AdminAuthFailureEvents",
        "AdminDeleteConfirmTokens",
        "AdminRecoveryCodes",
        "AdminSessionRecoveryNotices",
        "AdminSessions",
        "AdminSessionStepUps", // by cascade, with its session
        // A listing's content rows: the owner's edit deletes them and writes new ones (T10 spec §10.1).
        "ArtifactValues",
        "EntityProperties", // by cascade, with its subject entity
        // T61: the operator deletes an entry of a term list for good; its audit row stays.
        "FieldCheckTerms",
        // T18: the clean-up deletes expired token records and counters of old windows.
        "IssuedTokens",
        // T47: a knowledge file's history keeps its latest 100 changes (KnowledgeHistory).
        "KnowledgeRevisions",
        // T20: the clean-up deletes pass records an hour after they expired.
        "PlatformPasses",
        "RevokedTokens",
        "SpeedWindows",
        "SubjectEntities",
        "TimePeriods",
    ];

    /// <summary>
    /// Tables with no creation time of their own, cut at the cutoff through the artifact they
    /// belong to: a listing's content rows (T10 spec §10.1). They are written when the artifact
    /// is created, and the owner's edit deletes them and writes new ones; every such edit stamps
    /// the artifact's change times (as an admin edit does). So a row is counted, and taken as a
    /// known record, only while its artifact was created at or before the cutoff and has not
    /// changed since: each of the artifact's change times is empty or at or before the cutoff.
    /// An edit committed after the cutoff can then only lower the live count, which the restore
    /// test allows for these tables (<see cref="HardDeleteTables"/>), unless the edit's time is
    /// just before the cutoff. The edit takes its time right after its claim on the listing, so
    /// that gap is as narrow as for any other write that stamps a time. Each step is the
    /// foreign-key column and the table it points at, ending at <see cref="ParentTable"/>. A row
    /// with no parent cannot be cut; it is counted apart (<see cref="DatabaseCheckTable.UncutRows"/>).
    /// <c>DatabaseCheckCommandTests</c> checks each step against the model's foreign keys.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Column, string Table)[]> ParentCuts =
        new SortedDictionary<string, (string Column, string Table)[]>(StringComparer.Ordinal)
        {
            ["ArtifactValues"] = [("ArtifactId", "Artifacts")],
            ["EntityProperties"] = [("SubjectEntityId", "SubjectEntities"), ("ArtifactId", "Artifacts")],
            ["SubjectEntities"] = [("ArtifactId", "Artifacts")],
            ["TimePeriods"] = [("ArtifactId", "Artifacts")],
        };

    /// <summary>The table every <see cref="ParentCuts"/> path ends at.</summary>
    public const string ParentTable = "Artifacts";

    private static readonly Regex Identifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// How one table is cut at the cutoff, as SQL over the alias <c>t</c> (and <c>p</c>).
    /// <see cref="CountsUnchangedOnly"/>: the row count, like the known records, takes only rows
    /// unchanged since the cutoff (<see cref="ChangedSql"/>); true for a parent cut.
    /// </summary>
    private sealed record Cut(string? CreatedSql, string Joins, IReadOnlyList<string> ChangedSql, string? Label,
        IReadOnlyList<string> ChangedLabels, string? OrphanSql, bool CountsUnchangedOnly = false);

    private static Cut CutOf(string table)
    {
        string[] Own(string name) => ChangedColumns.TryGetValue(name, out var c) ? c : [];
        void Plain(string name)
        {
            if (!Identifier.IsMatch(name))
                throw new DatabaseStepException("a table or column name in the check's lists is not a plain name");
        }

        Plain(table);
        foreach (var c in Own(table)) Plain(c);
        var ownSql = Own(table).Select(c => $"t.{Quote(c)}").ToList();

        if (CreatedColumns.TryGetValue(table, out var created) && created is not null)
        {
            Plain(created);
            return new Cut($"t.{Quote(created)}", string.Empty, ownSql, created, Own(table), null);
        }

        if (ParentCuts.TryGetValue(table, out var path))
        {
            // t -> j1 -> ... -> p (the artifact), all LEFT JOINs so a row with no parent is kept.
            var joins = new StringBuilder();
            var from = "t";
            for (var i = 0; i < path.Length; i++)
            {
                Plain(path[i].Column); Plain(path[i].Table);
                var alias = i == path.Length - 1 ? "p" : $"j{i + 1}";
                joins.Append($" LEFT JOIN public.{Quote(path[i].Table)} {alias} ON {alias}.\"Id\" = {from}.{Quote(path[i].Column)}");
                from = alias;
            }

            if (path[^1].Table != ParentTable || CreatedColumns[ParentTable] is not { } parentCreated)
                throw new DatabaseStepException($"the parent cut of {table} does not end at {ParentTable}");
            var parentChanged = Own(ParentTable);
            return new Cut($"p.{Quote(parentCreated)}", joins.ToString(),
                ownSql.Concat(parentChanged.Select(c => $"p.{Quote(c)}")).ToList(),
                $"{ParentTable}.{parentCreated}",
                Own(table).Concat(parentChanged.Select(c => $"{ParentTable}.{c}")).ToList(),
                "p.\"Id\" IS NULL",
                CountsUnchangedOnly: true);
        }

        return new Cut(null, string.Empty, ownSql, null, Own(table), null);
    }

    /// <summary>
    /// Opens the connection if needed and starts the check's transaction: repeatable read (one
    /// snapshot for every query), read only (PostgreSQL refuses any write in it with SQLSTATE
    /// 25006), and fixed output settings so that the same row gives the same text on any
    /// session. The caller rolls it back (disposing it does).
    /// </summary>
    public static async Task<NpgsqlTransaction> BeginReadOnlyAsync(
        NpgsqlConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            // SET TRANSACTION must come before any query of the transaction. SET LOCAL ends
            // with it. None of these writes anything.
            await using (var set = new NpgsqlCommand(
                             "SET TRANSACTION READ ONLY; " +
                             "SET LOCAL TIME ZONE 'UTC'; " +
                             "SET LOCAL DateStyle = 'ISO, YMD'; " +
                             "SET LOCAL IntervalStyle = 'postgres'; " +
                             "SET LOCAL extra_float_digits = 3; " +
                             "SET LOCAL bytea_output = 'hex'", connection, tx))
            {
                await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var check = new NpgsqlCommand("SELECT current_setting('transaction_read_only')", connection, tx);
            if (!string.Equals(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string, "on",
                    StringComparison.Ordinal))
            {
                throw new DatabaseStepException("the transaction is not read-only");
            }

            return tx;
        }
        catch
        {
            await tx.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Runs the check on <paramref name="connection"/> at <paramref name="cutoff"/>.</summary>
    public static async Task<DatabaseCheckResult> RunAsync(
        NpgsqlConnection connection, DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var at = cutoff.ToUniversalTime();

        await using var tx = await BeginReadOnlyAsync(connection, cancellationToken).ConfigureAwait(false);

        string? migration;
        await using (var cmd = new NpgsqlCommand(
                         $"SELECT \"MigrationId\" FROM {Quote(DatabaseMigrationBaseline.HistoryTableName)} " +
                         "ORDER BY \"MigrationId\" DESC LIMIT 1", connection, tx))
        {
            migration = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        }

        var tables = new List<DatabaseCheckTable>();
        foreach (var table in CreatedColumns.Keys)
        {
            var cut = CutOf(table);
            var keys = await PrimaryKeyAsync(connection, tx, table, cancellationToken).ConfigureAwait(false);
            var from = $"public.{Quote(table)} t{cut.Joins}";
            var createdBy = cut.CreatedSql is null ? null : $"{cut.CreatedSql} <= @cutoff";

            // Unchanged since the cutoff: each change time empty or at or before it.
            var unchanged = cut.ChangedSql.Select(col => $"({col} IS NULL OR {col} <= @cutoff)").ToList();

            // rows: cut at the cutoff (null when the table cannot be cut); for a parent cut, only
            // the rows whose artifact has not changed since (T10 spec §10.1). uncut: the rows no cut
            // reaches (a table with no creation time: all; a parent cut: the rows with no parent).
            long? rows = null;
            long uncut = 0;
            if (createdBy is not null)
            {
                var counted = cut.CountsUnchangedOnly ? string.Join(" AND ", unchanged.Prepend(createdBy)) : createdBy;
                rows = await CountAsync(connection, tx, $"SELECT count(*) FROM {from} WHERE {counted}", at, cancellationToken).ConfigureAwait(false);
            }
            if (cut.CreatedSql is null)
                uncut = await CountAsync(connection, tx, $"SELECT count(*) FROM {from}", at, cancellationToken).ConfigureAwait(false);
            else if (cut.OrphanSql is not null)
                uncut = await CountAsync(connection, tx, $"SELECT count(*) FROM {from} WHERE {cut.OrphanSql}", at, cancellationToken).ConfigureAwait(false);

            var known = new List<DatabaseCheckRecord>();
            if ((rows ?? uncut) > 0)
            {
                var filters = unchanged.ToList();
                if (createdBy is not null)
                    filters.Insert(0, createdBy);
                var where = filters.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", filters);
                var keyList = string.Join(", ", keys.Select(k => "t." + Quote(k)));
                var order = (cut.CreatedSql is null ? string.Empty : $"{cut.CreatedSql} DESC, ") +
                            string.Join(", ", keys.Select(k => $"t.{Quote(k)} DESC"));
                var rowText = "t::text";
                if (UnhashedColumns.TryGetValue(table, out var unhashed))
                {
                    var hashed = (await ColumnsAsync(connection, tx, table, cancellationToken).ConfigureAwait(false))
                        .Where(c => !unhashed.Contains(c, StringComparer.Ordinal))
                        .Select(c => "t." + Quote(c));
                    rowText = $"ROW({string.Join(", ", hashed)})::text";
                }

                await using var read = new NpgsqlCommand(
                    $"SELECT ROW({keyList})::text, {rowText} FROM {from}{where} ORDER BY {order} LIMIT {KnownRecords}",
                    connection, tx);
                read.Parameters.AddWithValue("cutoff", at);
                await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    known.Add(new DatabaseCheckRecord(Sha256(reader.GetString(0)), Sha256(reader.GetString(1))));
            }

            tables.Add(new DatabaseCheckTable(table, cut.Label, cut.ChangedLabels, HardDeleteTables.Contains(table), rows, uncut, known));
        }

        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
        return new DatabaseCheckResult(at, migration, tables);
    }

    private static async Task<long> CountAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string sql, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        await using var count = new NpgsqlCommand(sql, connection, tx);
        count.Parameters.AddWithValue("cutoff", cutoff);
        return (long)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static async Task<IReadOnlyList<string>> PrimaryKeyAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string table, CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        await using var cmd = new NpgsqlCommand(
            "SELECT a.attname FROM pg_index i " +
            "JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey) " +
            "WHERE i.indrelid = to_regclass(quote_ident('public') || '.' || quote_ident(@table)) AND i.indisprimary " +
            "ORDER BY array_position(i.indkey::int2[], a.attnum)", connection, tx);
        cmd.Parameters.AddWithValue("table", table);
        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                columns.Add(reader.GetString(0));
        }

        if (columns.Count == 0)
            throw new DatabaseStepException($"table {table} is missing or has no primary key");
        return columns;
    }

    /// <summary>The table's columns, in their order, as the whole row's text has them.</summary>
    private static async Task<IReadOnlyList<string>> ColumnsAsync(
        NpgsqlConnection connection, NpgsqlTransaction tx, string table, CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        await using var cmd = new NpgsqlCommand(
            "SELECT attname FROM pg_attribute " +
            "WHERE attrelid = to_regclass(quote_ident('public') || '.' || quote_ident(@table)) AND attnum > 0 AND NOT attisdropped " +
            "ORDER BY attnum", connection, tx);
        cmd.Parameters.AddWithValue("table", table);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            columns.Add(reader.GetString(0));
        return columns;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Sha256(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>A known record: hashes only, never a value.</summary>
public sealed record DatabaseCheckRecord(string KeySha256, string RowSha256);

/// <summary>
/// One table: <see cref="Rows"/>, the rows up to the cutoff, and for a parent cut only those
/// whose artifact is unchanged since the cutoff (null when the table cannot be cut: no creation
/// time of its own or through a parent); <see cref="UncutRows"/>, the rows no cut
/// reaches (all of them for such a table, the rows with no parent for a parent cut, else 0);
/// and its known records (newest first).
/// </summary>
public sealed record DatabaseCheckTable(
    string Table,
    string? CreatedColumn,
    IReadOnlyList<string> ChangedColumns,
    bool HardDeletes,
    long? Rows,
    long UncutRows,
    IReadOnlyList<DatabaseCheckRecord> Known)
{
    public bool Equals(DatabaseCheckTable? other)
        => other is not null && Table == other.Table && CreatedColumn == other.CreatedColumn &&
           ChangedColumns.SequenceEqual(other.ChangedColumns) && HardDeletes == other.HardDeletes &&
           Rows == other.Rows && UncutRows == other.UncutRows && Known.SequenceEqual(other.Known);

    public override int GetHashCode() => HashCode.Combine(Table, Rows, Known.Count);
}

/// <summary>What <c>dbcheck</c> prints, as one JSON line (<see cref="ToJson"/>).</summary>
public sealed record DatabaseCheckResult(DateTimeOffset Cutoff, string? Migration, IReadOnlyList<DatabaseCheckTable> Tables)
{
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("check", "dbcheck");
            json.WriteString("cutoff", Cutoff.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture));
            json.WriteString("migration", Migration);
            json.WriteStartArray("tables");
            foreach (var t in Tables)
            {
                json.WriteStartObject();
                json.WriteString("table", t.Table);
                json.WriteString("createdColumn", t.CreatedColumn);
                json.WriteStartArray("changedColumns");
                foreach (var c in t.ChangedColumns)
                    json.WriteStringValue(c);
                json.WriteEndArray();
                json.WriteBoolean("hardDeletes", t.HardDeletes);
                if (t.Rows is { } rows)
                    json.WriteNumber("rows", rows);
                else
                    json.WriteNull("rows");
                json.WriteNumber("uncutRows", t.UncutRows);
                json.WriteStartArray("known");
                foreach (var k in t.Known)
                {
                    json.WriteStartObject();
                    json.WriteString("keySha256", k.KeySha256);
                    json.WriteString("rowSha256", k.RowSha256);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

using System.Diagnostics;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Dealoware.SearchProof;

/// <summary>One timed step of the fill.</summary>
public sealed record TimedStep(string Name, long Milliseconds);

/// <summary>
/// An index or a constraint of the five listing tables, or a foreign key of another table into
/// one of them, as PostgreSQL's catalog holds it.
/// </summary>
public sealed record CatalogItem(string Kind, string Table, string Name, string Definition);

/// <summary>What <c>make</c> wrote: the seed, the sizes, the timed steps and the catalog check.</summary>
public sealed record MakeResult
{
    public required ulong Seed { get; init; }
    public required long Listings { get; init; }
    public required string WordsFingerprint { get; init; }
    public required string CallerSub { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required long FillMilliseconds { get; init; }
    public required List<TimedStep> Steps { get; init; }
    public required Dictionary<string, long> RowsWritten { get; init; }
    public required List<CatalogItem> Catalog { get; init; }
    public required bool CatalogMatchesMigration { get; init; }

    /// <summary>N19's words and filters, as the maker placed them.</summary>
    public required List<FewUnderFilterWord> FewUnderFilter { get; init; }
}

/// <summary>
/// <c>make</c> (plan §7, spec §13.3): the data maker. From a fixed seed it writes the data of
/// spec §13.3 into a scratch PostgreSQL database.
/// <list type="number">
/// <item>The schema comes from the engine's own migrations.</item>
/// <item>It records the catalog's definition of every index and constraint of the five listing
/// tables (with the foreign keys of other tables that point into them) and of the word list,
/// then removes the word list, the foreign keys and the indexes,
/// so that the rows load without them.</item>
/// <item>It writes the calling participant and its key, then the listings in the order of
/// their creation times, each with its three search texts built by the engine's own builder
/// (<see cref="ListingSearchText"/>) and its mark equal to its version, so no refill is needed.</item>
/// <item>It adds the word list again with the one class's statement, then each key, index and
/// foreign key, timing each, and checks that the catalog then matches what the migration
/// made (spec §13.8, item 5).</item>
/// </list>
/// </summary>
public static class DataMaker
{
    /// <summary>Listings written in one set of transactions.</summary>
    public const int Batch = 250_000;

    private const string ArtifactsCopy =
        "COPY \"Artifacts\" (\"Id\", \"OwnerParticipantId\", \"Intent\", \"CreatedAt\", \"Locations\", \"DeletedAt\", \"Version\", "
        + "\"UpdatedAt\", \"Status\", \"Kind\", \"Category\", \"LocationState\", \"LocationCity\", \"LocationZip\", \"ContentVersion\", "
        + "\"SearchNames\", \"SearchDescriptions\", \"SearchProperties\", \"SearchTextVersion\") FROM STDIN (FORMAT BINARY)";

    private const string EntitiesCopy =
        "COPY \"SubjectEntities\" (\"Id\", \"Name\", \"Description\", \"ArtifactId\", \"Facts\") FROM STDIN (FORMAT BINARY)";

    private const string PropertiesCopy =
        "COPY \"EntityProperties\" (\"Id\", \"Name\", \"Type\", \"Value\", \"SubjectEntityId\") FROM STDIN (FORMAT BINARY)";

    private const string ValuesCopy =
        "COPY \"ArtifactValues\" (\"Id\", \"Amount\", \"Currency\", \"ArtifactId\") FROM STDIN (FORMAT BINARY)";

    private const string PeriodsCopy =
        "COPY \"TimePeriods\" (\"Id\", \"Start\", \"End\", \"ArtifactId\") FROM STDIN (FORMAT BINARY)";

    public static async Task<MakeResult> MakeAsync(
        ProofDatabase database, ProofWords words, ulong seed, long listings, ProofFiles files, TextWriter log,
        CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        var total = Stopwatch.StartNew();
        var steps = new List<TimedStep>();

        // 1. The engine's own migrations.
        await using (var context = database.Context())
            await DatabaseSchemaBootstrap.ApplyMigrationsAsync(context, cancellationToken);
        await using var connection = await database.OpenAsync(cancellationToken);
        if (await ProofDatabase.ScalarAsync<long>(connection, "SELECT count(*) FROM \"Artifacts\"", cancellationToken) != 0)
            throw new ProofException("The listing table is not empty: make needs a new database.");

        // 2. The catalog as the migration made it; then the word list, the indexes and the foreign keys go.
        var catalog = await ReadCatalogAsync(connection, cancellationToken);
        await log.WriteLineAsync($"Recorded {catalog.Count} catalog items of the listing tables.");
        foreach (var sql in ListingSearchRules.PostgresUndoStatements)
            await ProofDatabase.ExecuteAsync(connection, sql, cancellationToken);
        foreach (var fk in catalog.Where(c => c.Kind == "foreign key"))
            await ProofDatabase.ExecuteAsync(connection, $"ALTER TABLE \"{fk.Table}\" DROP CONSTRAINT IF EXISTS \"{fk.Name}\"", cancellationToken);
        foreach (var index in catalog.Where(c => c.Kind == "index"))
            await ProofDatabase.ExecuteAsync(connection, $"DROP INDEX IF EXISTS \"{index.Name}\"", cancellationToken);
        foreach (var key in catalog.Where(c => c.Kind == "primary key"))
            await ProofDatabase.ExecuteAsync(connection, $"ALTER TABLE \"{key.Table}\" DROP CONSTRAINT IF EXISTS \"{key.Name}\"", cancellationToken);

        // 3. The caller, then the listings in creation order.
        var (callerSub, rawKey) = await AddParticipantAsync(database, "Speed proof caller", listingLimit: null, cancellationToken);
        await File.WriteAllTextAsync(files.PathOf(ProofFiles.CallerKey), rawKey, cancellationToken);
        var planner = new ListingPlanner(seed, listings, words, callerSub);
        var fill = Stopwatch.StartNew();
        var rows = await LoadAsync(database, planner, log, cancellationToken);
        fill.Stop();
        steps.Add(new TimedStep("fill: the rows of the five tables, in creation order", fill.ElapsedMilliseconds));

        // 4. The word list again, then each key, index and foreign key, timed one by one.
        async Task Timed(string name, string sql)
        {
            var watch = Stopwatch.StartNew();
            await ProofDatabase.ExecuteAsync(connection, sql, cancellationToken);
            steps.Add(new TimedStep(name, watch.ElapsedMilliseconds));
            await log.WriteLineAsync($"{name}: {watch.ElapsedMilliseconds} ms");
        }

        await Timed("column: SearchWords (the word list)", ListingSearchRules.AddWordListColumnSql);
        foreach (var key in catalog.Where(c => c.Kind == "primary key"))
            await Timed($"primary key: {key.Name}", $"ALTER TABLE \"{key.Table}\" ADD CONSTRAINT \"{key.Name}\" {key.Definition}");
        var rawSearchIndexes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ListingSearchRules.WordsIndex] = ListingSearchRules.CreateWordsIndexSql,
            [ListingSearchRules.CityIndex] = ListingSearchRules.CreateCityIndexSql,
            [ListingSearchRules.IntentIndex] = ListingSearchRules.CreateIntentIndexSql,
            [ListingSearchRules.StaleIndex] = ListingSearchRules.CreateStaleIndexSql
        };
        var searchIndexes = ListingSearchRules.Indexes.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var index in catalog.Where(c => c.Kind == "index" && !searchIndexes.Contains(c.Name)))
            await Timed($"index: {index.Name}", index.Definition);
        foreach (var use in ListingSearchRules.Indexes)
        {
            // Indexes 1, 5, 6 and 7 from the one class's statements; 2, 3 and 4 as the model's migration made them.
            var sql = rawSearchIndexes.TryGetValue(use.Name, out var raw)
                ? raw
                : catalog.Single(c => c.Kind == "index" && c.Name == use.Name).Definition;
            await Timed($"index {use.Number}: {use.Name}", sql);
        }

        foreach (var fk in catalog.Where(c => c.Kind == "foreign key"))
            await Timed($"foreign key: {fk.Name}", $"ALTER TABLE \"{fk.Table}\" ADD CONSTRAINT \"{fk.Name}\" {fk.Definition}");
        foreach (var table in ProofDatabase.ListingTables.Append("Participants").Append("ApiKeyCredentials"))
            await Timed($"vacuum and analyze: {table}", $"VACUUM (ANALYZE) \"{table}\"");
        await ProofDatabase.ExecuteAsync(connection, "CHECKPOINT", cancellationToken);

        // 5. The catalog must match what the migration made.
        var after = await ReadCatalogAsync(connection, cancellationToken);
        var matches = CatalogEquals(catalog, after, out var difference);
        await log.WriteLineAsync(matches ? "The catalog matches the migration." : $"The catalog differs from the migration: {difference}");

        var result = new MakeResult
        {
            Seed = seed,
            Listings = listings,
            WordsFingerprint = words.Fingerprint,
            CallerSub = callerSub,
            StartedAt = started,
            FillMilliseconds = total.ElapsedMilliseconds,
            Steps = steps,
            RowsWritten = rows,
            Catalog = catalog,
            CatalogMatchesMigration = matches,
            FewUnderFilter = planner.FewUnderFilter.ToList()
        };
        await files.WriteAsync(ProofFiles.Make, result);
        if (!matches)
            throw new ProofException("The catalog after the fill differs from the migration's.");
        return result;
    }

    /// <summary>
    /// A participant written straight to the database, with one key: the calling participant of
    /// spec §13.3, or one of the writers of the write timings. Returns its <c>sub</c> and its raw key.
    /// </summary>
    public static async Task<(string Sub, string RawKey)> AddParticipantAsync(
        ProofDatabase database, string displayName, int? listingLimit, CancellationToken cancellationToken)
    {
        var participant = Participant.Create(displayName);
        if (listingLimit is { } limit)
            participant.SetListingLimitOverride(limit);
        var (credential, rawKey) = ApiKeyCredential.Create(participant.Id);
        await using var context = database.Context();
        context.Participants.Add(participant);
        context.ApiKeyCredentials.Add(credential);
        await context.SaveChangesAsync(cancellationToken);
        return (participant.Sub, rawKey);
    }

    /// <summary>The rows, listing by listing in index order, through binary COPY into the five tables.</summary>
    private static async Task<Dictionary<string, long>> LoadAsync(ProofDatabase database, ListingPlanner planner, TextWriter log, CancellationToken cancellationToken)
    {
        var counts = ProofDatabase.ListingTables.ToDictionary(t => t, _ => 0L, StringComparer.Ordinal);
        var watch = Stopwatch.StartNew();
        for (long first = 0; first < planner.Listings; first += Batch)
        {
            var last = Math.Min(planner.Listings, first + Batch);
            var connections = new List<NpgsqlConnection>();
            try
            {
                for (var k = 0; k < 5; k++)
                    connections.Add(await database.OpenAsync(cancellationToken));
                using var artifacts = await connections[0].BeginBinaryImportAsync(ArtifactsCopy, cancellationToken);
                using var entities = await connections[1].BeginBinaryImportAsync(EntitiesCopy, cancellationToken);
                using var properties = await connections[2].BeginBinaryImportAsync(PropertiesCopy, cancellationToken);
                using var values = await connections[3].BeginBinaryImportAsync(ValuesCopy, cancellationToken);
                using var periods = await connections[4].BeginBinaryImportAsync(PeriodsCopy, cancellationToken);
                for (var i = first; i < last; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var listing = planner.Plan(i);
                    WriteListing(listing, artifacts, entities, properties, values, periods, counts);
                }

                await artifacts.CompleteAsync(cancellationToken);
                await entities.CompleteAsync(cancellationToken);
                await properties.CompleteAsync(cancellationToken);
                await values.CompleteAsync(cancellationToken);
                await periods.CompleteAsync(cancellationToken);
            }
            finally
            {
                foreach (var c in connections)
                    await c.DisposeAsync();
            }

            var rate = last / Math.Max(1, watch.Elapsed.TotalSeconds);
            await log.WriteLineAsync($"Loaded {last:N0} of {planner.Listings:N0} listings ({rate:N0} a second).");
        }

        return counts;
    }

    private static void WriteListing(
        PlannedListing listing,
        NpgsqlBinaryImporter artifacts, NpgsqlBinaryImporter entities, NpgsqlBinaryImporter properties,
        NpgsqlBinaryImporter values, NpgsqlBinaryImporter periods, Dictionary<string, long> counts)
    {
        // The three texts by the engine's own builder, from the listing's entities as the engine holds them.
        var texts = ListingSearchText.Build(listing.Entities.Select(e => SubjectEntity.Create(
            e.Name, e.Description, e.Properties.Select(p => EntityProperty.Create(p.Name, p.Type, p.Value)))));

        artifacts.StartRow();
        artifacts.Write(listing.Id, NpgsqlDbType.Uuid);
        artifacts.Write(listing.Owner, NpgsqlDbType.Varchar);
        artifacts.Write(listing.Intent, NpgsqlDbType.Varchar);
        artifacts.Write(listing.CreatedAt, NpgsqlDbType.TimestampTz);
        artifacts.Write("[]", NpgsqlDbType.Text);
        WriteNullable(artifacts, listing.DeletedAt);
        artifacts.Write((long)listing.Version, NpgsqlDbType.Bigint);
        WriteNullable(artifacts, listing.UpdatedAt);
        artifacts.Write(listing.StoredStatus, NpgsqlDbType.Integer);
        artifacts.Write((int)ListingKind.Single, NpgsqlDbType.Integer);
        artifacts.Write(listing.Category, NpgsqlDbType.Varchar);
        WriteNullable(artifacts, listing.State);
        WriteNullable(artifacts, listing.City);
        WriteNullable(artifacts, listing.Zip);
        artifacts.Write(0L, NpgsqlDbType.Bigint);
        artifacts.Write(texts.Names, NpgsqlDbType.Text);
        artifacts.Write(texts.Descriptions, NpgsqlDbType.Text);
        artifacts.Write(texts.Properties, NpgsqlDbType.Text);
        artifacts.Write((long)listing.Version, NpgsqlDbType.Bigint);
        counts["Artifacts"]++;

        foreach (var entity in listing.Entities)
        {
            entities.StartRow();
            entities.Write(entity.Id, NpgsqlDbType.Uuid);
            entities.Write(entity.Name, NpgsqlDbType.Varchar);
            entities.Write(entity.Description, NpgsqlDbType.Varchar);
            entities.Write(listing.Id, NpgsqlDbType.Uuid);
            entities.Write("[]", NpgsqlDbType.Text);
            counts["SubjectEntities"]++;
            foreach (var property in entity.Properties)
            {
                properties.StartRow();
                properties.Write(property.Id, NpgsqlDbType.Uuid);
                properties.Write(property.Name, NpgsqlDbType.Varchar);
                properties.Write(property.Type, NpgsqlDbType.Varchar);
                properties.Write(property.Value, NpgsqlDbType.Varchar);
                properties.Write(entity.Id, NpgsqlDbType.Uuid);
                counts["EntityProperties"]++;
            }
        }

        foreach (var value in listing.Values)
        {
            values.StartRow();
            values.Write(value.Id, NpgsqlDbType.Uuid);
            values.Write(value.Amount, NpgsqlDbType.Numeric);
            values.Write(value.Currency, NpgsqlDbType.Varchar);
            values.Write(listing.Id, NpgsqlDbType.Uuid);
            counts["ArtifactValues"]++;
        }

        foreach (var period in listing.Periods)
        {
            periods.StartRow();
            periods.Write(period.Id, NpgsqlDbType.Uuid);
            periods.Write(period.Start, NpgsqlDbType.TimestampTz);
            periods.Write(period.End, NpgsqlDbType.TimestampTz);
            periods.Write(listing.Id, NpgsqlDbType.Uuid);
            counts["TimePeriods"]++;
        }
    }

    private static void WriteNullable(NpgsqlBinaryImporter importer, DateTimeOffset? value)
    {
        if (value is { } v)
            importer.Write(v, NpgsqlDbType.TimestampTz);
        else
            importer.WriteNull();
    }

    private static void WriteNullable(NpgsqlBinaryImporter importer, string? value)
    {
        if (value is not null)
            importer.Write(value, NpgsqlDbType.Varchar);
        else
            importer.WriteNull();
    }

    /// <summary>
    /// Every index and constraint of the five listing tables, every foreign key of another table
    /// that points into one of them, and the word list's expression, as PostgreSQL's catalog holds
    /// them. Constraint-backed indexes are listed as their constraint.
    /// </summary>
    public static async Task<List<CatalogItem>> ReadCatalogAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var tables = ProofDatabase.ListingTables.ToArray();
        var items = new List<CatalogItem>();
        foreach (var row in await ProofDatabase.RowsAsync(connection,
                     "SELECT c.conrelid::regclass::text, c.conname, c.contype::text, pg_get_constraintdef(c.oid) FROM pg_constraint c "
                     + "WHERE c.contype IN ('p', 'f', 'u') AND (c.conrelid IN (SELECT oid FROM pg_class WHERE relname = ANY(@t) AND relnamespace = 'public'::regnamespace) "
                     // A foreign key of another table that points into a listing table (for example the
                     // reservations' key to Artifacts) holds that table's primary key: it goes and comes back with them.
                     + "OR (c.contype = 'f' AND c.confrelid IN (SELECT oid FROM pg_class WHERE relname = ANY(@t) AND relnamespace = 'public'::regnamespace))) "
                     + "ORDER BY 1, 2",
                     cancellationToken, ("t", tables)))
        {
            var kind = (string)row[2]! switch { "p" => "primary key", "f" => "foreign key", _ => "unique" };
            items.Add(new CatalogItem(kind, ((string)row[0]!).Trim('"'), (string)row[1]!, (string)row[3]!));
        }

        var constraintNames = items.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var row in await ProofDatabase.RowsAsync(connection,
                     "SELECT tablename, indexname, indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename = ANY(@t) ORDER BY 1, 2",
                     cancellationToken, ("t", tables)))
        {
            if (!constraintNames.Contains((string)row[1]!))
                items.Add(new CatalogItem("index", (string)row[0]!, (string)row[1]!, (string)row[2]!));
        }

        foreach (var row in await ProofDatabase.RowsAsync(connection,
                     "SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, a.attgenerated::text, coalesce(pg_get_expr(d.adbin, d.adrelid), '') "
                     + "FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum "
                     + "WHERE a.attrelid = '\"Artifacts\"'::regclass AND a.attnum > 0 AND NOT a.attisdropped ORDER BY a.attname",
                     cancellationToken))
        {
            items.Add(new CatalogItem("column", "Artifacts", (string)row[0]!,
                $"{row[1]} notnull={row[2]} generated={row[3]} default={row[4]}"));
        }

        return items;
    }

    /// <summary>The two catalogs hold the same items, each with the same definition.</summary>
    public static bool CatalogEquals(IReadOnlyList<CatalogItem> before, IReadOnlyList<CatalogItem> after, out string difference)
    {
        var a = before.Select(i => i.ToString()).Order(StringComparer.Ordinal).ToList();
        var b = after.Select(i => i.ToString()).Order(StringComparer.Ordinal).ToList();
        var missing = a.Except(b).ToList();
        var extra = b.Except(a).ToList();
        difference = missing.Count + extra.Count == 0
            ? string.Empty
            : $"{missing.Count} item(s) missing or changed, {extra.Count} new: " + string.Join("; ", missing.Concat(extra).Select(s => s.Length > 200 ? s[..200] : s));
        return difference.Length == 0;
    }
}

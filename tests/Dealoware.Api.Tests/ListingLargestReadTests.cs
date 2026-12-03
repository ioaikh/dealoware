using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Artifacts.Validation;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit.Abstractions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// The host of <see cref="ListingLargestReadTests"/>: a database of its own on PostgreSQL, and
/// a record of the transaction each statement that reads a listing's tables ran in.
/// </summary>
public sealed class ListingLargestReadWebApplicationFactory : IsolatedWebApplicationFactory
{
    public ListingStatementRecorder Recorder { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_listing_largest_read";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Recorder];
}

/// <summary>Each statement that reads a listing's tables: its text, and its transaction's isolation and identity.</summary>
public sealed class ListingStatementRecorder : DbCommandInterceptor
{
    private readonly ConcurrentQueue<(string Text, IsolationLevel? Isolation, DbTransaction? Transaction)> _reads = new();

    public IReadOnlyList<(string Text, IsolationLevel? Isolation, DbTransaction? Transaction)> Reads => _reads.ToArray();

    public void Reset() => _reads.Clear();

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (ListingLargestReadTests.IsListingRead(command.CommandText))
            _reads.Enqueue((command.CommandText, command.Transaction?.IsolationLevel, command.Transaction));
        return ValueTask.FromResult(result);
    }
}

/// <summary>
/// The listing's reads load each collection by its own statement (split query), so that a
/// listing at the validator's limits, all at once, is read in a few statements of at most
/// 2,500 rows rather than one of 2,500 x 20 x 50. The owner's read, the owner's list, the
/// owner's edit and today's search, on such a listing with short text: each finishes within
/// <see cref="Bound"/>, answers with the whole listing, and sends the same five statements to
/// read it as for a listing of one entity. The start of a negotiation asks whether the listing
/// is there, and, inside its transaction, reads the listing's owner and intent (T12 spec §6.1):
/// two statements, neither of a content table. Runs on SQLite, and in the PostgreSQL CI job,
/// which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingLargestReadTests : IClassFixture<ListingLargestReadWebApplicationFactory>
{
    /// <summary>The longest any one of these calls may take, on either database.</summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    /// <summary>The listing, its entities with their properties, its values, its time periods.</summary>
    private const int StatementsPerRead = 5;

    private static readonly string[] ListingTables = ["Artifacts", "SubjectEntities", "EntityProperties", "ArtifactValues", "TimePeriods"];

    /// <summary>The listing's content tables: every listing table but <c>Artifacts</c>.</summary>
    private static readonly string[] ContentTables = ListingTables.Skip(1).ToArray();

    private readonly ListingLargestReadWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public ListingLargestReadTests(ListingLargestReadWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    /// <summary>A statement that reads one of a listing's tables.</summary>
    internal static bool IsListingRead(string sql)
        => sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
           && ListingTables.Any(t => sql.Contains($"\"{t}\"", StringComparison.Ordinal));

    [Fact]
    public async Task TheLargestListing_IsRead_Listed_Edited_Searched_AndNegotiated_InFewFixedStatements_WithinTheBound()
    {
        // The shape is the validator's largest, every limit at once.
        Assert.Equal((50, 50, 100, 20, 50, 50), (ArtifactValidator.MaxEntities, ArtifactValidator.MaxPropertiesPerEntity,
            ArtifactValidator.MaxFactsPerEntity, ArtifactValidator.MaxValues, ArtifactValidator.MaxLocations, ArtifactValidator.MaxTimePeriods));

        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client, Largest("first"));

        // The same calls on a listing of one entity, of another owner: the statement counts to match.
        var smallOwner = await RegisterAsync(_factory, "small");
        var smallId = await CreateIdAsync(smallOwner.Client, PreviousReleaseBody);

        // The owner's read.
        var (read, readStatements) = await TimedAsync(() => smallOwner.Client.GetAsync($"/artifacts/{smallId}"));
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var (largeRead, largeReadStatements) = await TimedAsync(() => owner.Client.GetAsync($"/artifacts/{id}"));
        Assert.Equal(HttpStatusCode.OK, largeRead.StatusCode);
        AssertLargest(await JsonAsync(largeRead), "first", byKey: true);
        Assert.Equal(StatementsPerRead, readStatements.Count(IsListingRead));
        Assert.Equal(readStatements.Count, largeReadStatements.Count);
        Assert.Equal(StatementsPerRead, largeReadStatements.Count(IsListingRead));

        // The owner's list: the same five statements for all of the owner's listings.
        var (list, listStatements) = await TimedAsync(() => owner.Client.GetAsync("/artifacts"));
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        AssertLargest(Assert.Single((await JsonAsync(list)).EnumerateArray().ToList()), "first", byKey: true);
        Assert.Equal(StatementsPerRead, listStatements.Count(IsListingRead));

        // The owner's edit: from the largest listing to another one as large. Its body is the
        // content as sent; the read after it gives it in the order of the keys.
        var (smallEdit, smallEditStatements) = await TimedAsync(() => EditAsync(smallOwner.Client, smallId, Body("Another item"), Tag(0)));
        Assert.Equal(HttpStatusCode.OK, smallEdit.StatusCode);
        var (edit, editStatements) = await TimedAsync(() => EditAsync(owner.Client, id, Largest("second"), Tag(0)));
        Assert.True(edit.StatusCode == HttpStatusCode.OK, $"edit: {(int)edit.StatusCode} {await edit.Content.ReadAsStringAsync()}");
        Assert.Equal(Tag(1), edit.Headers.ETag?.Tag);
        AssertLargest(await JsonAsync(edit), "second", byKey: false);
        Assert.Equal(StatementsPerRead, smallEditStatements.Count(IsListingRead));
        Assert.Equal(StatementsPerRead, editStatements.Count(IsListingRead));

        using (var after = await owner.Client.GetAsync($"/artifacts/{id}"))
        {
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            Assert.Equal(Tag(1), after.Headers.ETag?.Tag);
            AssertLargest(await JsonAsync(after), "second", byKey: true);
        }

        // Today's search, by another participant: the statement that finds the listings, then
        // the five that read them. The listing found has no ids in the answer.
        var smallBuyer = await RegisterAsync(_factory, "small-buyer");
        var (smallSearch, smallSearchStatements) = await TimedAsync(() => smallBuyer.Client.GetAsync("/search/artifacts?q=Another%20item"));
        Assert.Equal(HttpStatusCode.OK, smallSearch.StatusCode);
        Assert.NotEmpty((await JsonAsync(smallSearch)).GetProperty("results").EnumerateArray());
        var (search, searchStatements) = await TimedAsync(() => buyer.Client.GetAsync($"/search/artifacts?q={Uri.EscapeDataString(EntityName("second", 7))}"));
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        AssertLargest(Assert.Single((await JsonAsync(search)).GetProperty("results").EnumerateArray().ToList()), "second", byKey: false);
        Assert.Equal(1 + StatementsPerRead, searchStatements.Count(IsListingRead));
        Assert.Equal(smallSearchStatements.Count, searchStatements.Count);

        // The start of a negotiation on it: one statement asks whether the listing is there, and
        // one, inside the start's transaction, reads its owner and intent (T12 spec §12, rule 8).
        var (smallStart, smallStartStatements) = await TimedAsync(() => StartAsync(smallBuyer.Client, smallId));
        Assert.Equal(HttpStatusCode.Created, smallStart.StatusCode);
        var (start, startStatements) = await TimedAsync(() => StartAsync(buyer.Client, id));
        Assert.True(start.StatusCode == HttpStatusCode.Created, $"start: {(int)start.StatusCode} {await start.Content.ReadAsStringAsync()}");
        Assert.Equal(id, (await JsonAsync(start)).GetProperty("artifactId").GetGuid());
        Assert.Equal(2, startStatements.Count(IsListingRead));
        Assert.Equal(2, smallStartStatements.Count(IsListingRead));
        Assert.Equal(smallStartStatements.Count, startStatements.Count);
        Assert.DoesNotContain(startStatements, s => s.Contains("\"EntityProperties\"", StringComparison.Ordinal));
        foreach (var statements in new[] { startStatements, smallStartStatements })
        {
            var listingReads = statements.Where(IsListingRead).ToList();
            // Neither reads a content table; the second, the owner and intent, reads only Artifacts.
            Assert.All(listingReads, r => Assert.DoesNotContain(ContentTables, t => r.Contains($"\"{t}\"", StringComparison.Ordinal)));
            Assert.Contains("\"Artifacts\"", listingReads[1], StringComparison.Ordinal);
        }
        Assert.Equal(1, await NegotiationCountAsync(_factory, id));
    }

    [Fact]
    public async Task TheOwnersReadAndList_EachRunTheirFiveStatementsInOneRepeatableReadTransaction_OnPostgresOnly()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, PreviousReleaseBody);

        foreach (var path in new[] { $"/artifacts/{id}", "/artifacts" })
        {
            _factory.Recorder.Reset();
            using (var read = await owner.Client.GetAsync(path))
                Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            var reads = _factory.Recorder.Reads;
            Assert.Equal(StatementsPerRead, reads.Count);

            if (ListingSearchDatabase.OnPostgres)
            {
                Assert.All(reads, r => Assert.Equal(IsolationLevel.RepeatableRead, r.Isolation));
                Assert.Single(reads.Select(r => r.Transaction).Distinct());
            }
            else
            {
                Assert.All(reads, r => Assert.Null(r.Transaction));
            }
        }

        // The start of a negotiation asks whether the listing is there, without a transaction,
        // and reads the listing's owner and intent in its own transaction, read committed on
        // PostgreSQL (T12 spec §12, rule 8). The search reads, corrected after the speed proof
        // (T11g, spec §10.2): on PostgreSQL in one read-only transaction of its own, at read
        // committed; on SQLite without one.
        _factory.Recorder.Reset();
        var buyer = await RegisterAsync(_factory, "buyer");
        using (var start = await StartAsync(buyer.Client, id))
            Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        Assert.Equal(2, _factory.Recorder.Reads.Count);
        using (var search = await buyer.Client.GetAsync("/search/artifacts?q=Road%20bike"))
            Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        var all = _factory.Recorder.Reads;
        Assert.Equal(2 + 1 + StatementsPerRead, all.Count);
        Assert.Null(all[0].Transaction);
        var ownerAndIntent = all[1];
        Assert.NotNull(ownerAndIntent.Transaction);
        var searchReads = all.Skip(2).ToList();
        if (ListingSearchDatabase.OnPostgres)
        {
            Assert.Equal(IsolationLevel.ReadCommitted, ownerAndIntent.Isolation);
            Assert.All(searchReads, r => Assert.Equal(IsolationLevel.ReadCommitted, r.Isolation));
            Assert.Single(searchReads.Select(r => r.Transaction).Distinct());
            Assert.NotNull(searchReads[0].Transaction);
        }
        else
        {
            Assert.All(searchReads, r => Assert.Null(r.Transaction));
        }
    }

    /// <summary>Sends the call; it must finish within the bound. Its answer and the statements it sent.</summary>
    private async Task<(HttpResponseMessage Response, IReadOnlyList<string> Statements)> TimedAsync(Func<Task<HttpResponseMessage>> send)
    {
        _factory.CommandCounter.Reset();
        var clock = Stopwatch.StartNew();
        var response = await send();
        await response.Content.LoadIntoBufferAsync();
        clock.Stop();
        _output.WriteLine($"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery}: {clock.Elapsed.TotalSeconds:F2} s");
        Assert.True(clock.Elapsed < Bound, $"The call took {clock.Elapsed.TotalSeconds:F1} s; the bound is {Bound.TotalSeconds} s.");
        return (response, _factory.CommandCounter.Statements);
    }

    private const int Entities = 50;
    private const int Properties = 50;
    private const int Facts = 100;
    private const int Values = 20;
    private const int Locations = 50;
    private const int Periods = 50;

    private static string EntityName(string tag, int e) => $"{tag} entity {e:D2}";

    private static string PropertyName(string tag, int e, int p) => $"{tag} p{e:D2}-{p:D2}";

    private static string PropertyValue(string tag, int e, int p) => $"{tag} v{e:D2}-{p:D2}";

    private static string Fact(string tag, int e, int f) => $"{tag} f{e:D2}-{f:D3}";

    private static string Location(string tag, int l) => $"{tag} place {l:D2}";

    private static decimal Amount(string tag, int v) => (tag == "first" ? 100 : 200) + v;

    private static string Currency(int v) => $"C{v:D2}";

    private static DateTimeOffset PeriodStart(string tag, int t)
        => new DateTimeOffset(tag == "first" ? 2027 : 2028, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(t);

    /// <summary>A listing with every count at the validator's limit and short text, named by <paramref name="tag"/>.</summary>
    private static string Largest(string tag)
    {
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("entities");
            for (var e = 0; e < Entities; e++)
            {
                json.WriteStartObject();
                json.WriteString("name", EntityName(tag, e));
                json.WriteString("description", $"{tag} description {e:D2}");
                json.WriteStartArray("properties");
                for (var p = 0; p < Properties; p++)
                {
                    json.WriteStartObject();
                    json.WriteString("name", PropertyName(tag, e, p));
                    json.WriteString("type", "string");
                    json.WriteString("value", PropertyValue(tag, e, p));
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteStartArray("facts");
                for (var f = 0; f < Facts; f++)
                    json.WriteStringValue(Fact(tag, e, f));
                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("intent", "sell");
            json.WriteStartArray("values");
            for (var v = 0; v < Values; v++)
            {
                json.WriteStartObject();
                json.WriteNumber("amount", Amount(tag, v));
                json.WriteString("currency", Currency(v));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("locations");
            for (var l = 0; l < Locations; l++)
                json.WriteStringValue(Location(tag, l));
            json.WriteEndArray();
            json.WriteStartArray("timePeriods");
            for (var t = 0; t < Periods; t++)
            {
                json.WriteStartObject();
                json.WriteString("start", PeriodStart(tag, t));
                json.WriteString("end", PeriodStart(tag, t).AddHours(1));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// The answer holds the whole listing <see cref="Largest"/> made with <paramref name="tag"/>.
    /// By key: its entities, each entity's properties, its values and its time periods come in
    /// the order of their ids, the order of the listing's reads.
    /// </summary>
    private static void AssertLargest(JsonElement listing, string tag, bool byKey)
    {
        var entities = listing.GetProperty("entities").EnumerateArray().ToList();
        Assert.Equal(
            Enumerable.Range(0, Entities).Select(e => EntityName(tag, e)).Order(StringComparer.Ordinal),
            entities.Select(e => e.GetProperty("name").GetString()!).Order(StringComparer.Ordinal));
        foreach (var entity in entities)
        {
            var e = int.Parse(entity.GetProperty("name").GetString()![^2..]);
            Assert.Equal($"{tag} description {e:D2}", entity.GetProperty("description").GetString());
            var properties = entity.GetProperty("properties").EnumerateArray().ToList();
            Assert.Equal(
                Enumerable.Range(0, Properties).Select(p => (PropertyName(tag, e, p), "string", PropertyValue(tag, e, p))).Order(),
                properties.Select(p => (p.GetProperty("name").GetString()!, p.GetProperty("type").GetString()!, p.GetProperty("value").GetString()!)).Order());
            Assert.Equal(
                Enumerable.Range(0, Facts).Select(f => Fact(tag, e, f)),
                entity.GetProperty("facts").EnumerateArray().Select(f => f.GetString()!));
            if (byKey)
                AssertByKey(properties);
        }

        var values = listing.GetProperty("values").EnumerateArray().ToList();
        Assert.Equal(
            Enumerable.Range(0, Values).Select(v => (Amount(tag, v), Currency(v))).Order(),
            values.Select(v => (v.GetProperty("amount").GetDecimal(), v.GetProperty("currency").GetString()!)).Order());

        Assert.Equal(
            Enumerable.Range(0, Locations).Select(l => Location(tag, l)),
            listing.GetProperty("locations").EnumerateArray().Select(l => l.GetString()!));

        var periods = listing.GetProperty("timePeriods").EnumerateArray().ToList();
        Assert.Equal(
            Enumerable.Range(0, Periods).Select(t => (PeriodStart(tag, t), PeriodStart(tag, t).AddHours(1))).Order(),
            periods.Select(t => (t.GetProperty("start").GetDateTimeOffset(), t.GetProperty("end").GetDateTimeOffset())).Order());

        if (byKey)
        {
            AssertByKey(entities);
            AssertByKey(values);
            AssertByKey(periods);
        }
    }

    /// <summary>The rows come in the order of their ids, as both databases order a key.</summary>
    private static void AssertByKey(IReadOnlyList<JsonElement> rows)
    {
        var ids = rows.Select(r => r.GetProperty("id").GetGuid().ToString("D")).ToList();
        Assert.Equal(ids.Order(StringComparer.Ordinal), ids);
    }
}

using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Domain.Artifacts;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// A host whose next write of a listing's searchable text fails inside its transaction,
/// when armed: the statement that would write it throws before it is sent.
/// </summary>
public sealed class ListingSearchFailingWriteFactory : IsolatedWebApplicationFactory
{
    public FailingTextWrite Fault { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_fault";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Fault];

    public sealed class FailingTextWrite : DbCommandInterceptor
    {
        public volatile bool Armed;

        private void Check(DbCommand command)
        {
            if (Armed
                && command.CommandText.Contains("UPDATE", StringComparison.Ordinal)
                && command.CommandText.Contains($"\"{ListingSearchRules.NamesColumn}\"", StringComparison.Ordinal))
            {
                Armed = false;
                throw new InvalidOperationException("The test made this write fail.");
            }
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Check(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Check(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>
/// T11 spec §9.1, §9.3, §9.5 and §11.4: the three searchable texts and the mark, written by
/// every write path, capped, and read by none of the listing's reads. T11-53 and T11-55, with
/// their clauses that search added by T11b, and the part of T11-38 for the owner's read and
/// list and the admin console's read. Runs
/// on SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchTextTests : IClassFixture<ListingSearchWebApplicationFactory>, IClassFixture<ListingSearchFailingWriteFactory>
{
    private readonly ListingSearchWebApplicationFactory _factory;
    private readonly ListingSearchFailingWriteFactory _failing;

    public ListingSearchTextTests(ListingSearchWebApplicationFactory factory, ListingSearchFailingWriteFactory failing)
    {
        _factory = factory;
        _failing = failing;
    }

    /// <summary>Two entities given out of order; one with an empty description; properties out of order.</summary>
    private const string TwoEntities = """
        {
          "entities": [
            {
              "name": "Zebra lamp",
              "description": "Striped shade",
              "properties": [
                { "name": "size", "type": "cm", "value": "40" },
                { "name": "color", "type": "string", "value": "red" }
              ]
            },
            {
              "name": "Amber chair",
              "description": "",
              "properties": [ { "name": "wood", "type": "string", "value": "oak" } ]
            }
          ],
          "intent": "sell"
        }
        """;

    // ---- The builder ---------------------------------------------------------------------------

    [Fact]
    public void T11_53_TheBuilder_OrdersTheEntitiesAndProperties_JoinsWithALineFeed_AndLeavesOutEmptyPieces()
    {
        var texts = ListingSearchText.Build(
        [
            SubjectEntity.Create("Zebra lamp", "Striped shade",
                [EntityProperty.Create("size", "cm", "40"), EntityProperty.Create("color", "string", "red"), EntityProperty.Create("color", "string", "blue")]),
            SubjectEntity.Create("Amber chair", "", [EntityProperty.Create("wood", "string", "")]),
            SubjectEntity.Create("Amber chair", "Another one"),
        ]);

        // Entities by name, then description; properties by name, then value; ordinal order.
        Assert.Equal("Amber chair\nAmber chair\nZebra lamp", texts.Names);
        Assert.Equal("Another one\nStriped shade", texts.Descriptions);
        Assert.Equal("wood \ncolor blue\ncolor red\nsize 40", texts.Properties);

        // The text is copied as stored: no fold, no change of case.
        var asStored = ListingSearchText.Build([SubjectEntity.Create("Pokémon CAFÉ", "Ünïcode")]);
        Assert.Equal("Pokémon CAFÉ", asStored.Names);
        Assert.Equal("Ünïcode", asStored.Descriptions);
        Assert.Equal(string.Empty, asStored.Properties);

        var (names, descriptions) = ListingSearchText.BuildNamesAndDescriptions(
            [SubjectEntity.Create("b", "2"), SubjectEntity.Create("a", "1")]);
        Assert.Equal(("a\nb", "1\n2"), (names, descriptions));
    }

    [Fact]
    public void T11_55_TheCap_CutsAtTheCap_AndOneUnitEarlierRatherThanSplitACharacterOfTwoUnits()
    {
        Assert.Equal((5_000, 20_000, 20_000), (ListingSearchText.NamesCap, ListingSearchText.DescriptionsCap, ListingSearchText.PropertiesCap));
        Assert.Equal("abc", ListingSearchText.Cap("abc", 3));
        Assert.Equal("ab", ListingSearchText.Cap("abc", 2));

        // "a😀b": the cut at 2 would fall between the two units of 😀.
        const string text = "a😀b";
        Assert.Equal("a", ListingSearchText.Cap(text, 2));
        Assert.Equal("a😀", ListingSearchText.Cap(text, 3));
    }

    // ---- T11-53: every write path ----------------------------------------------------------------

    [Fact]
    public async Task T11_53_TheCreate_WritesTheThreeTextsInTheirOrderAndJoins_AndSetsTheMarkToTheVersion()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, TwoEntities);

        var row = await RowAsync(id);
        Assert.Equal("Amber chair\nZebra lamp", row.Names);
        Assert.Equal("Striped shade", row.Descriptions);
        Assert.Equal("wood oak\ncolor red\nsize 40", row.Properties);
        Assert.Equal(0u, row.Version);
        Assert.True(row.InStep);
    }

    [Fact]
    public async Task T11_53_TheOwnersEdit_WritesTheNewTexts_AndTheIntent_WithTheMarkAtTheNewVersion()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, TwoEntities);

        await EditOkAsync(owner.Client, id, """
            {
              "entities": [
                {
                  "name": "Copper lamp",
                  "description": "Brushed",
                  "properties": [ { "name": "finish", "type": "string", "value": "matte" } ]
                }
              ],
              "intent": "rent"
            }
            """, version: 0);

        var row = await RowAsync(id);
        Assert.Equal("Copper lamp", row.Names);
        Assert.Equal("Brushed", row.Descriptions);
        Assert.Equal("finish matte", row.Properties);
        Assert.Equal("rent", row.Intent);
        Assert.Equal(1u, row.Version);
        Assert.True(row.InStep);

        // An edit that changes nothing writes nothing (T10 spec §5.7).
        await EditOkAsync(owner.Client, id, """
            {
              "entities": [
                {
                  "name": "Copper lamp",
                  "description": "Brushed",
                  "properties": [ { "name": "finish", "type": "string", "value": "matte" } ]
                }
              ],
              "intent": "rent"
            }
            """, version: 1);
        Assert.Equal(row, await RowAsync(id));
    }

    [Fact]
    public async Task T11_53_TheOperatorsCorrection_WritesTheNamesAndDescriptions_AndNeverTheProperties()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client, TwoEntities);
        var zebra = await ReadAsync(_factory, db => db.SubjectEntities.AsNoTracking()
            .Where(e => EF.Property<Guid?>(e, "ArtifactId") == id && e.Name == "Zebra lamp").Select(e => e.Id).SingleAsync());

        // A properties text the correction would not make: it must be left as it is.
        await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Artifacts\" SET \"SearchProperties\" = 'kept as it was' WHERE \"Id\" = {0}", id));

        var session = await AdminSessionAsync(_factory);
        using (var renamed = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{id}", session,
                   JsonSerializer.Serialize(new { entityId = zebra, name = "Aardvark lamp" }), await AdminETagAsync(_factory, session, id)))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        }

        var row = await RowAsync(id);
        Assert.Equal("Aardvark lamp\nAmber chair", row.Names);
        Assert.Equal("Striped shade", row.Descriptions);
        Assert.Equal("kept as it was", row.Properties);
        Assert.Equal(1u, row.Version);
        Assert.True(row.InStep);

        using (var described = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{id}", session,
                   JsonSerializer.Serialize(new { entityId = zebra, description = "Plain shade" }), await AdminETagAsync(_factory, session, id)))
        {
            Assert.Equal(HttpStatusCode.OK, described.StatusCode);
        }

        row = await RowAsync(id);
        Assert.Equal("Aardvark lamp\nAmber chair", row.Names);
        Assert.Equal("Plain shade", row.Descriptions);
        Assert.Equal("kept as it was", row.Properties);
        Assert.Equal(2u, row.Version);
        Assert.True(row.InStep);
    }

    [Fact]
    public async Task T11_53_PauseResumeAChangeOfOwnerARemovalAndAnAdminDelete_LeaveTheTexts_AndKeepTheMarkInStep()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var other = await RegisterAsync(_factory, "other");
        var id = await CreateIdAsync(owner.Client, TwoEntities);
        var created = await RowAsync(id);

        async Task AssertKeptAsync(uint version)
        {
            var row = await RowAsync(id);
            Assert.Equal((created.Names, created.Descriptions, created.Properties), (row.Names, row.Descriptions, row.Properties));
            Assert.Equal(version, row.Version);
            Assert.True(row.InStep);
        }

        await PauseOkAsync(owner.Client, id);
        await AssertKeptAsync(1);
        await ResumeOkAsync(owner.Client, id);
        await AssertKeptAsync(2);

        var session = await AdminSessionAsync(_factory);
        using (var moved = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{id}", session,
                   JsonSerializer.Serialize(new { ownerParticipantId = other.Sub }), await AdminETagAsync(_factory, session, id)))
        {
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        }

        await AssertKeptAsync(3);
        await RemoveOkAsync(other.Client, id);
        await AssertKeptAsync(4);

        // The admin delete, on a second listing.
        var deleted = await CreateIdAsync(owner.Client, TwoEntities);
        var before = await RowAsync(deleted);
        using (var response = await AdminDeleteAsync(_factory, session, deleted, await AdminDeleteIntentAsync(_factory, session, deleted)))
        {
            Assert.True(response.IsSuccessStatusCode, $"admin delete: {(int)response.StatusCode}");
        }

        var after = await RowAsync(deleted);
        Assert.Equal((before.Names, before.Descriptions, before.Properties), (after.Names, after.Descriptions, after.Properties));
        Assert.Equal(1u, after.Version);
        Assert.True(after.InStep);
    }

    [Fact]
    public async Task T11_53_AStartAnOfferAndACounter_ChangeNeitherTheTextsNorTheMark()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var id = await CreateIdAsync(owner.Client, TwoEntities);
        var before = await RowAsync(id);

        var negotiation = await StartIdAsync(buyer.Client, id);
        var offer = await CreatedIdAsync(PlaceAsync(owner.Client, negotiation, 100m));
        await CreatedIdAsync(CounterAsync(buyer.Client, offer, 90m));

        Assert.Equal(before, await RowAsync(id));
    }

    [Fact]
    public async Task T11_53_AWriteThatFailsInsideItsTransaction_LeavesTheTextsAndTheMarkAsTheyWere()
    {
        var owner = await RegisterAsync(_failing, "owner");
        var id = await CreateIdAsync(owner.Client, TwoEntities);
        var before = await RowAsync(_failing, id);

        _failing.Fault.Armed = true;
        using (var response = await EditAsync(owner.Client, id, Body("Copper lamp", intent: "rent"), Tag(0)))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }

        Assert.False(_failing.Fault.Armed, "The edit did not reach the write of its texts.");
        Assert.Equal(before, await RowAsync(_failing, id));
        Assert.Equal(
            ["Amber chair", "Zebra lamp"],
            await ReadAsync(_failing, db => db.SubjectEntities.AsNoTracking()
                .Where(e => EF.Property<Guid?>(e, "ArtifactId") == id).Select(e => e.Name).OrderBy(n => n).ToListAsync()));
    }

    [Fact]
    public async Task T11_53_OnAStaleRow_APauseAndAnOperatorsCorrection_LeaveItStale()
    {
        var owner = await RegisterAsync(_factory, "owner");

        // Stale as a previous release's create leaves it: no mark.
        var paused = await CreateIdAsync(owner.Client, TwoEntities);
        await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Artifacts\" SET \"SearchTextVersion\" = NULL WHERE \"Id\" = {0}", paused));
        await PauseOkAsync(owner.Client, paused);
        var row = await RowAsync(paused);
        Assert.Equal(1u, row.Version);
        Assert.Null(row.Mark);

        // Stale as a previous release's edit leaves it: the version moved, the mark behind.
        var corrected = await CreateIdAsync(owner.Client, Body("Walnut desk"));
        await ReadAsync(_factory, async db =>
        {
            await ListingSearchSupport.RenameAsThePreviousReleaseAsync(db, corrected, "Walnut desk, restored", DateTimeOffset.UtcNow);
            return 0;
        });
        var session = await AdminSessionAsync(_factory);
        using (var response = await AdminRenameAsync(_factory, session, corrected, "Walnut writing desk", await AdminETagAsync(_factory, session, corrected)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        row = await RowAsync(corrected);
        Assert.Equal("Walnut writing desk", row.Names);
        Assert.Equal(2u, row.Version);
        Assert.Equal(0u, row.Mark);
        Assert.False(row.InStep);
    }

    // ---- T11-53, the clauses that search (T11b) -------------------------------------------------

    [Fact]
    public async Task T11_53_AfterTheOwnersEdit_TheOldWordsTheOldIntentAmongThem_FindNothing_AndTheNewOnesFindTheListing_WithNoRefill()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        string[] Words() => [ListingSearchCalls.Word(), ListingSearchCalls.Word(), ListingSearchCalls.Word(), ListingSearchCalls.Word(), ListingSearchCalls.Word()];
        string Listing(string[] w) => JsonSerializer.Serialize(new
        {
            entities = new[] { new { name = $"Lamp {w[0]}", description = $"Shade {w[1]}", properties = new[] { new { name = w[2], type = "string", value = w[3] } } } },
            intent = w[4]
        });

        var old = Words();
        var id = await CreateIdAsync(owner.Client, Listing(old));
        foreach (var word in old)
            Assert.Equal(new[] { id }, await FoundAsync(searcher, word));

        var now = Words();
        await EditOkAsync(owner.Client, id, Listing(now), version: 0);

        foreach (var word in old)
            Assert.Empty(await FoundAsync(searcher, word));
        foreach (var word in now)
            Assert.Equal(new[] { id }, await FoundAsync(searcher, word));
        Assert.True((await RowAsync(id)).InStep);
    }

    [Fact]
    public async Task T11_53_AfterTheOperatorsCorrection_OfANameAndOfADescription_TheOldWordFindsNothing_AndTheNewOneFindsTheListing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var (oldName, newName, oldDescription, newDescription) = (ListingSearchCalls.Word(), ListingSearchCalls.Word(), ListingSearchCalls.Word(), ListingSearchCalls.Word());
        var id = await ListingSearchCalls.CreateListingAsync(owner.Client, $"Lamp {oldName}", description: $"Shade {oldDescription}");
        var entity = await ReadAsync(_factory, db => db.SubjectEntities.AsNoTracking()
            .Where(e => EF.Property<Guid?>(e, "ArtifactId") == id).Select(e => e.Id).SingleAsync());
        Assert.Equal(new[] { id }, await FoundAsync(searcher, oldName));

        var session = await AdminSessionAsync(_factory);
        using (var renamed = await AdminRenameAsync(_factory, session, id, $"Lamp {newName}", await AdminETagAsync(_factory, session, id)))
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Empty(await FoundAsync(searcher, oldName));
        Assert.Equal(new[] { id }, await FoundAsync(searcher, newName));

        using (var described = await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/artifacts/{id}", session,
                   JsonSerializer.Serialize(new { entityId = entity, description = $"Shade {newDescription}" }), await AdminETagAsync(_factory, session, id)))
            Assert.Equal(HttpStatusCode.OK, described.StatusCode);
        Assert.Empty(await FoundAsync(searcher, oldDescription));
        Assert.Equal(new[] { id }, await FoundAsync(searcher, newDescription));
    }

    private static async Task<List<Guid>> FoundAsync(ListingParty searcher, string word)
        => ListingSearchCalls.Ids(await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(word)));

    // ---- T11-38: no read selects a text column, and no answer names a search column ------------

    [Fact]
    public async Task T11_38_TheOwnersReadAndListAndTheAdminRead_SelectNoTextColumn_AndNoAnswerNamesASearchColumn()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var id = await CreateIdAsync(owner.Client, Body("Quokka lantern"));
        var session = await AdminSessionAsync(_factory);

        var bodies = new List<string>();
        foreach (var send in new Func<Task<HttpResponseMessage>>[]
                 {
                     () => owner.Client.GetAsync($"/artifacts/{id}"),
                     () => owner.Client.GetAsync("/artifacts"),
                     () => AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/artifacts/{id}", session),
                     () => searcher.Client.GetAsync("/search/artifacts?q=quokka"),
                 })
        {
            _factory.CommandCounter.Reset();
            using var response = await send();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync());

            // The reads name no text column at all. The search (T11b) matches its words in
            // them, in its find statement's condition, and selects none (spec §5.7, §9.5).
            Assert.NotEmpty(_factory.CommandCounter.Statements);
            if (bodies.Count < 4)
                ListingSearchSupport.AssertNoTextColumn(_factory.CommandCounter.Statements);
            else
                ListingSearchSupport.AssertNoTextColumnSelected(_factory.CommandCounter.Statements);
        }

        Assert.Contains(id.ToString(), bodies[3], StringComparison.OrdinalIgnoreCase);
        foreach (var body in bodies)
        {
            foreach (var column in ListingSearchRules.Columns)
                Assert.DoesNotContain(column, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- T11-55: the largest listing the engine accepts -----------------------------------------

    /// <summary>
    /// T11-55, changed by T18 (task document §2.11, owner's decision 4 (a)): a listing's body is at
    /// most 1,048,576 bytes, so the largest listing the engine accepts is one under that cap with
    /// each search text at its own cap; a body one byte over it is refused with 413 on create and
    /// on edit, and nothing is stored or changed (T18-25 checks every route).
    /// </summary>
    [Fact]
    public async Task T11_55_TheLargestListing_UnderTheBodyCap_IsCreatedAndEdited_WithEachTextAtItsCap_AndNoCutInsideACharacterOfTwoUnits()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var words = new WordMaker();

        var created = Largest(words);
        Assert.InRange(Encoding.UTF8.GetByteCount(created.Json), 700_000, Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);
        var logged = _factory.LogCollector.Lines.Count;

        var id = await CreateIdAsync(owner.Client, created.Json);
        await AssertAtTheCapsAsync(id, created, version: 0);

        // T11b: a second participant finds it by a word from before the names' cap, and the page
        // that holds it comes back whole, within the time limit; a word from beyond the cap does
        // not find it. The words are all different; the one beyond the cap is one of five letters,
        // so that on SQLite, where a fragment matches, no shorter word before a cap can hold it.
        var searcher = await RegisterAsync(_factory, "searcher");
        var beforeTheCap = created.Names[0].Split(' ')[1];
        var beyondTheCap = created.Names[49].Split(' ')[^2];
        Assert.Equal(5, beyondTheCap.Length);
        var page = await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(beforeTheCap));
        var found = Assert.Single(page.GetProperty("results").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        var entities = found.GetProperty("entities").EnumerateArray().ToList();
        Assert.Equal(50, entities.Count);
        Assert.All(entities, e => Assert.Equal(2, e.GetProperty("properties").GetArrayLength()));
        Assert.All(entities, e => Assert.Equal(1, e.GetProperty("facts").GetArrayLength()));
        Assert.Equal(20, found.GetProperty("values").GetArrayLength());
        Assert.Equal(50, found.GetProperty("timePeriods").GetArrayLength());
        Assert.Equal(50, found.GetProperty("locations").GetArrayLength());
        Assert.DoesNotContain(id, ListingSearchCalls.Ids(await ListingSearchCalls.OkAsync(searcher.Client, ListingSearchCalls.Url(beyondTheCap))));

        // The edit: from the largest listing to another one as large.
        var before = Largest(words);
        var editedId = await CreateIdAsync(owner.Client, before.Json);
        var edited = Largest(words);
        Assert.True(Encoding.UTF8.GetByteCount(edited.Json) <= Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes);
        await EditOkAsync(owner.Client, editedId, edited.Json, version: 0);
        await AssertAtTheCapsAsync(editedId, edited, version: 1);

        // One byte over the cap: 413 on create and on edit, nothing stored, nothing changed.
        var over = Largest(words).Json;
        over = over[..^1] + new string(' ', (int)Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes + 1 - Encoding.UTF8.GetByteCount(over)) + "}";
        Assert.Equal(Dealoware.Api.Speed.BodySizeMiddleware.MaxBytes + 1, Encoding.UTF8.GetByteCount(over));
        var listingsBefore = await ReadAsync(_factory, db => db.Artifacts.CountAsync());
        using (var tooLarge = await PostJsonAsync(owner.Client, "/artifacts", over))
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Equal(listingsBefore, await ReadAsync(_factory, db => db.Artifacts.CountAsync()));
        using (var tooLargeEdit = await EditAsync(owner.Client, editedId, over, Tag(1)))
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, tooLargeEdit.StatusCode);
        await AssertAtTheCapsAsync(editedId, edited, version: 1);

        // Reaching a cap is not an error and writes nothing to the log: no line at Error or
        // Critical, and no line of the engine's own that speaks of a cap or the search text.
        var lines = _factory.LogCollector.Lines.Skip(logged).ToList();
        Assert.DoesNotContain(lines, l => l.Contains("|Error|", StringComparison.Ordinal) || l.Contains("|Critical|", StringComparison.Ordinal));
        var engine = lines.Where(l => l.StartsWith("Dealoware", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(engine, l => l.Contains(" cap", StringComparison.OrdinalIgnoreCase) || l.Contains("truncat", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(engine, l => ListingSearchRules.Columns.Any(c => l.Contains(c, StringComparison.Ordinal)));

        // On PostgreSQL the stored word list stays under its limit of 1,048,575 bytes.
        if (ListingSearchDatabase.OnPostgres)
        {
            var size = await ReadAsync(_factory, db => db.Database
                .SqlQueryRaw<int>("SELECT pg_column_size(\"SearchWords\" || ''::tsvector) AS \"Value\" FROM \"Artifacts\" WHERE \"Id\" = {0}", id)
                .SingleAsync());
            Assert.InRange(size, 1, 1_048_574);
            var editedSize = await ReadAsync(_factory, db => db.Database
                .SqlQueryRaw<int>("SELECT pg_column_size(\"SearchWords\" || ''::tsvector) AS \"Value\" FROM \"Artifacts\" WHERE \"Id\" = {0}", editedId)
                .SingleAsync());
            Assert.InRange(editedSize, 1, 1_048_574);
        }
    }

    private async Task AssertAtTheCapsAsync(Guid id, LargestListing listing, uint version)
    {
        var row = await RowAsync(id);
        Assert.Equal(version, row.Version);
        Assert.True(row.InStep);

        // The names: the cut at 5,000 would split the character of two units placed there.
        var names = string.Join('\n', listing.Names);
        Assert.True(char.IsHighSurrogate(names[ListingSearchText.NamesCap - 1]));
        Assert.Equal(names[..(ListingSearchText.NamesCap - 1)], row.Names);
        Assert.Equal(string.Join('\n', listing.Descriptions)[..ListingSearchText.DescriptionsCap], row.Descriptions);
        Assert.Equal(string.Join('\n', listing.Properties)[..ListingSearchText.PropertiesCap], row.Properties);
    }

    /// <summary>The largest listing, as JSON, with its texts in the order the builder joins them.</summary>
    internal sealed record LargestListing(string Json, IReadOnlyList<string> Names, IReadOnlyList<string> Descriptions, IReadOnlyList<string> Properties);

    /// <summary>
    /// The largest listing under T18's body cap of 1,048,576 bytes with each search text past its
    /// own cap (before T18, every field at the validator's largest, about 26 MB): 50 entities with
    /// a name and a description of 4,096 characters, 2 properties each with a name, a type and a
    /// value of 1,024 characters, and 1 fact of 1,024; 50 free-text locations of 1,024; 20 values;
    /// 50 time periods. Every word is different. Plain ASCII, but for one character of two units
    /// in the second name, where the names' cap falls.
    /// </summary>
    internal static LargestListing Largest(WordMaker words)
    {
        var names = new List<string>();
        var descriptions = new List<string>();
        var properties = new List<string>();
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("entities");
            for (var e = 0; e < 50; e++)
            {
                // A two-digit start keeps the builder's order the order written here.
                var name = words.Text($"{e:D2} ", 4096);
                if (e == 1)
                {
                    // The names text: the first name (4,096), a line feed, then this one. Its
                    // unit 902 is the text's unit 4,999, the last one the cap keeps.
                    name = name[..902] + "😀" + name[904..];
                }

                var description = words.Text($"{e:D2} ", 4096);
                names.Add(name);
                descriptions.Add(description);

                json.WriteStartObject();
                json.WriteString("name", name);
                json.WriteString("description", description);
                json.WriteStartArray("properties");
                for (var p = 0; p < 2; p++)
                {
                    var propertyName = words.Text($"{p:D2} ", 1024);
                    var value = words.Text(string.Empty, 1024);
                    properties.Add(propertyName + " " + value);
                    json.WriteStartObject();
                    json.WriteString("name", propertyName);
                    json.WriteString("type", words.Text(string.Empty, 1024));
                    json.WriteString("value", value);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteStartArray("facts");
                json.WriteStringValue(words.Text(string.Empty, 1024));
                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("intent", "sell");
            json.WriteStartArray("values");
            for (var v = 0; v < 20; v++)
            {
                json.WriteStartObject();
                json.WriteNumber("amount", 100 + v);
                json.WriteString("currency", $"C{v:D2}");
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("locations");
            for (var l = 0; l < 50; l++)
                json.WriteStringValue(words.Text(string.Empty, 1024));
            json.WriteEndArray();
            json.WriteStartArray("timePeriods");
            for (var t = 0; t < 50; t++)
            {
                json.WriteStartObject();
                json.WriteString("start", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(t));
                json.WriteString("end", new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero).AddDays(t));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        // Each entity's properties in the builder's order: by name, then by value. The names
        // begin with a two-digit number, so that is the order written.
        return new LargestListing(Encoding.UTF8.GetString(buffer.ToArray()), names, descriptions, properties);
    }

    /// <summary>Makes words that are all different: a letter run from a counter, never repeated.</summary>
    internal sealed class WordMaker
    {
        // T18: every word of five letters from the start. The listing under the body cap uses
        // too few words to reach five letters from four; with every word of one length and all
        // different, no word before a cap can hold T11-55's word beyond the names' cap.
        private long _next = 26 * 26 * 26 * 26;

        public string Text(string start, int length)
        {
            var text = new StringBuilder(start, length + 16);
            while (text.Length < length)
            {
                if (text.Length > start.Length)
                    text.Append(' ');
                var n = _next++;
                var word = new StringBuilder();
                do
                {
                    word.Insert(0, (char)('a' + (int)(n % 26)));
                    n /= 26;
                } while (n > 0);
                text.Append(word);
            }

            return text.ToString(0, length);
        }
    }

    private Task<ListingSearchRow> RowAsync(Guid id) => RowAsync(_factory, id);

    private static Task<ListingSearchRow> RowAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => ListingSearchSupport.RowAsync(db, id));
}

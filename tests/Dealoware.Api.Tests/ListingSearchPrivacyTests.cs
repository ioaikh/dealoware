using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Observability;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using static Dealoware.Api.Tests.ListingSearchCalls;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11 spec §11: what a search keeps out of the database's statements, the logs and the traces,
/// and what an answer shows. Parameters only (T11-35), logs (T11-36), traces (T11-37), and found
/// by but not shown (T11-38: the answer's fields; owner, kind and status narrow nothing; the
/// rulebook's classes as they were). The searches use marker texts as their words and as every
/// part of their cursors; T11d adds searches with the filter values as markers, and the found-by
/// list of T11-38. Runs on SQLite, and in the PostgreSQL CI
/// job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class ListingSearchPrivacyTests : IClassFixture<ListingSearchSlowFactory>, IClassFixture<ListingSearchLogCaptureFactory>, IDisposable
{
    private readonly ListingSearchSlowFactory _factory;
    private readonly ListingSearchLogCaptureFactory _logs;

    public ListingSearchPrivacyTests(ListingSearchSlowFactory factory, ListingSearchLogCaptureFactory logs)
    {
        _factory = factory;
        _logs = logs;
    }

    public void Dispose()
    {
        foreach (var host in new[] { _factory, (ListingSearchSlowFactory)_logs })
        {
            host.Slow.Reset();
            host.TimeLimit = Application.Search.ListingSearchTimeLimit.Default.Value;
        }
    }

    /// <summary>The marker texts of one run: two words, and the parts of hand-built cursors.</summary>
    private sealed record Markers(string Red, string Lamp, string Time, string Rank, Guid Id)
    {
        public static Markers New()
            => new(
                "mkr" + Guid.NewGuid().ToString("N")[..12],
                "mkl" + Guid.NewGuid().ToString("N")[..12],
                "631234567890123457",
                "4242424242424242",
                Guid.Parse("c0ffee00-" + Guid.NewGuid().ToString("D")[9..]));

        public string NewestCursor => Encode($"1:n:{Time}:{Id:N}");

        public string BestCursor => Encode($"1:b:{Rank}:{Time}:{Id:N}");

        /// <summary>Every form a marker could take in a statement, a log line or a trace.</summary>
        public IEnumerable<string> Forms()
        {
            foreach (var text in new[] { Red, Lamp, Time, Rank, Id.ToString("N"), Id.ToString("D"), NewestCursor, BestCursor })
            {
                yield return text;
                yield return Uri.EscapeDataString(text);
            }
        }
    }

    /// <summary>
    /// The same searches for each test: both orders, with the markers as words, on a first and a
    /// later page, a page from a cursor that the engine handed out, and hand-built cursors.
    /// </summary>
    private static async Task<List<HttpResponseMessage>> RunSearchesAsync(HttpClient client, Markers markers)
    {
        var responses = new List<HttpResponseMessage>();
        var q = $"{markers.Red} {markers.Lamp}";
        foreach (var url in new[]
                 {
                     Url(q), Url(q, "&sort=best"), Url(q, "&limit=1"), Url(q, "&sort=best&limit=1"),
                     Url(q, "&cursor=" + markers.NewestCursor), Url(q, "&sort=best&cursor=" + markers.BestCursor),
                 })
        {
            responses.Add(await client.GetAsync(url));
        }

        foreach (var sort in new[] { "newest", "best" })
        {
            var first = await OkAsync(client, Url(q, "&limit=1&sort=" + sort));
            responses.Add(await client.GetAsync(Url(q, "&limit=1&sort=" + sort + "&cursor=" + Next(first))));
        }

        return responses;
    }

    private static async Task<(ListingParty Searcher, Markers Markers)> ListingsAsync(IsolatedWebApplicationFactory host)
    {
        var owner = await RegisterAsync(host, "owner");
        var searcher = await RegisterAsync(host, "searcher");
        var markers = Markers.New();
        await CreateListingAsync(owner.Client, $"{markers.Red} {markers.Lamp} one");
        await CreateListingAsync(owner.Client, $"{markers.Red} {markers.Lamp} two");
        return (searcher, markers);
    }

    private static void AssertNoMarker(string text, Markers markers, string where)
    {
        foreach (var form in markers.Forms())
        {
            var leak = text.Split('\n').FirstOrDefault(l => l.Contains(form, StringComparison.OrdinalIgnoreCase));
            Assert.True(leak is null, $"{where} carries a marker: {leak}");
        }
    }

    // ---- T11-35 -------------------------------------------------------------------------------

    /// <summary>
    /// T11-35's transactions, corrected after the speed proof (T11g, spec §10.2): on PostgreSQL
    /// each search that sends a find opens exactly one transaction, read only, whose one command
    /// besides the search's reads is the fixed settings text, once; on SQLite none, and no
    /// setting is sent. No other command of the search is anything but a read.
    /// </summary>
    private static void AssertSearchTransactions(int transactions, IReadOnlyList<string> statements)
    {
        var finds = statements.Count(SlowSearchStatements.IsFind);
        Assert.True(finds > 0);
        var expected = ListingSearchDatabase.OnPostgres ? finds : 0;
        Assert.Equal(expected, transactions);
        Assert.Equal(expected, statements.Count(s => s == ListingSearchStore.SearchSettingsSql(ListingSearchOptions.DefaultWorkMemMegabytes)));
        Assert.All(SearchStatements(statements), s => Assert.DoesNotContain("SET ", s, StringComparison.Ordinal));
    }


    [Fact]
    public async Task T11_35_NoMarkerStandsInAnyStatement_EveryStatementOfTheSearchReads_InOneReadOnlyTransactionOnPostgres()
    {
        var (searcher, markers) = await ListingsAsync(_factory);
        _factory.CommandCounter.Reset();
        _factory.Transactions.Count = 0;

        foreach (var response in await RunSearchesAsync(searcher.Client, markers))
        {
            using (response)
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var statements = _factory.CommandCounter.Statements;
        var search = SearchStatements(statements);
        Assert.NotEmpty(search);
        Assert.Contains(search, SlowSearchStatements.IsFind);
        Assert.Contains(search, SlowSearchStatements.IsLoad);
        foreach (var statement in statements)
            AssertNoMarker(statement, markers, "A statement");
        Assert.All(search, s => Assert.StartsWith("SELECT", s.TrimStart(), StringComparison.OrdinalIgnoreCase));
        AssertSearchTransactions(_factory.Transactions.Count, statements);
    }

    [PostgresOnlyFact("Reads the statement that asks PostgreSQL which words are ignored; DB_HOST is not set.")]
    public async Task T11_35_OnPostgreSQL_TheStatementThatAsksWhichWordsAreIgnored_HoldsNoMarker_AndOnlyReads()
    {
        var (searcher, markers) = await ListingsAsync(_factory);
        _factory.CommandCounter.Reset();
        _factory.Transactions.Count = 0;

        foreach (var response in await RunSearchesAsync(searcher.Client, markers))
        {
            using (response)
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var statements = _factory.CommandCounter.Statements;
        var asks = statements.Where(SlowSearchStatements.IsIgnoredWords).ToList();
        // One for each search, before its find.
        Assert.Equal(statements.Count(SlowSearchStatements.IsFind), asks.Count);
        foreach (var statement in asks)
        {
            AssertNoMarker(statement, markers, "Statement 1");
            Assert.StartsWith("SELECT", statement.TrimStart(), StringComparison.Ordinal);
            Assert.DoesNotContain("\"Artifacts\"", statement, StringComparison.Ordinal);
        }

        AssertSearchTransactions(_factory.Transactions.Count, statements);
    }

    // ---- T11-36 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_36_NoMarkerStandsInAnyLogLine_FromTheLowestLevel_ATimeLimitRefusalIncluded()
    {
        var (searcher, markers) = await ListingsAsync(_logs);
        _logs.Capture.Clear();

        foreach (var response in await RunSearchesAsync(searcher.Client, markers))
            response.Dispose();

        // And one that reaches the time limit, with a cursor.
        _logs.TimeLimit = TimeSpan.FromMilliseconds(300);
        _logs.Slow.Find = ListingSearchDatabase.OnPostgres ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(800);
        using (var refused = await searcher.Client.GetAsync(Url($"{markers.Red} {markers.Lamp}", "&cursor=" + markers.NewestCursor)))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);

        // Something was logged at the lowest levels, the search's own line among it, so the
        // check is not vacuous.
        var lines = _logs.Capture.Lines;
        Assert.Contains(lines, l => l.Contains("\"Level\":\"Debug\"", StringComparison.Ordinal) || l.Contains("\"Level\":\"Trace\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Search time limit reached:", StringComparison.Ordinal));
        AssertNoMarker(_logs.Capture.Text, markers, "A log line");
    }

    // ---- T11-37 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_37_NoMarkerStandsInAnyTraceSent_WithEveryTraceSampled_AndTheLibrarysDefault()
    {
        Assert.Null(Environment.GetEnvironmentVariable("OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION"));
        await using var receiver = await TraceReceiver.StartAsync();
        using var host = new TracingHost(receiver.BaseAddress);
        var (searcher, markers) = await ListingsAsync(host);

        // Each request's server span is waited for, then the exporter is flushed (as in the
        // export test): a flush before a span has ended finds nothing to send.
        var stopped = new ConcurrentDictionary<ActivityTraceId, TaskCompletionSource>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.Kind == ActivityKind.Server && stopped.TryGetValue(activity.TraceId, out var done))
                    done.TrySetResult();
            },
        };
        ActivitySource.AddActivityListener(listener);

        var q = $"{markers.Red} {markers.Lamp}";
        var urls = new[]
        {
            Url(q), Url(q, "&sort=best"), Url(q, "&cursor=" + markers.NewestCursor), Url(q, "&sort=best&cursor=" + markers.BestCursor)
        };
        foreach (var url in urls)
        {
            var traceId = ActivityTraceId.CreateRandom();
            var done = stopped.GetOrAdd(traceId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId.ToHexString()}-00f067aa0ba902b7-01");
            using var response = await searcher.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(30_000), "the exporter did not flush");

        // What was sent, as text: the protobuf's strings are UTF-8 within it.
        var sent = string.Join("\n", receiver.Bodies.Select(b => Encoding.UTF8.GetString(b)));
        Assert.Contains("/search/artifacts", sent, StringComparison.Ordinal);
        if (ListingSearchDatabase.OnPostgres)
            Assert.Contains("\"Artifacts\"", sent, StringComparison.Ordinal); // the database's spans were sent too
        AssertNoMarker(sent, markers, "A trace");
    }

    // ---- T11-38 -------------------------------------------------------------------------------

    [Fact]
    public async Task T11_38_AResultShowsTheSevenFieldsOnly_NotTheFieldsItIsFoundBy_AndOwnerKindAndStatusNarrowNothing()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var located = await CreateIdAsync(owner.Client, JsonSerializer.Serialize(new
        {
            entities = new[] { new { name = $"{word} truck", description = "Diesel", properties = new[] { new { name = "axles", type = "number", value = "3" } } } },
            intent = "sell",
            kind = "single",
            category = "vehicles",
            location = new { state = "TX", city = "Uvalde", zip = "78801" },
            values = new[] { new { amount = 12000m, currency = "USD" } },
            timePeriods = new[] { new { start = "2027-01-01T00:00:00Z", end = "2027-02-01T00:00:00Z" } }
        }));
        var plain = await CreateListingAsync(owner.Client, $"{word} cart");

        using var response = await searcher.Client.GetAsync(Url(word));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = JsonDocument.Parse(body).RootElement;
        Assert.Equal(new[] { plain, located }, Ids(page));
        Assert.Equal(new[] { "query", "results", "totalCount", "nextCursor" }, page.EnumerateObject().Select(p => p.Name));
        foreach (var result in page.GetProperty("results").EnumerateArray())
        {
            Assert.Equal(new[] { "id", "entities", "intent", "values", "locations", "timePeriods", "createdAt", "cover", "photoCount" }, result.EnumerateObject().Select(p => p.Name));
            Assert.All(result.GetProperty("entities").EnumerateArray(), e =>
                Assert.Equal(new[] { "name", "description", "properties", "facts" }, e.EnumerateObject().Select(p => p.Name)));
        }

        // Found by, not shown: no category, state, city, ZIP or kind, by name or by value.
        foreach (var text in new[] { "category", "vehicles", "\"state\"", "\"TX\"", "city", "\"Uvalde\"", "zip", "\"78801\"", "kind", "single", "location\"", "status" })
            Assert.DoesNotContain(text, body, StringComparison.OrdinalIgnoreCase);
        foreach (var column in ListingSearchRules.Columns)
            Assert.DoesNotContain(column, body, StringComparison.OrdinalIgnoreCase);

        // owner, ownerParticipantId, kind and status narrow nothing.
        var all = Ids(page);
        foreach (var extra in new[]
                 {
                     $"&owner={Uri.EscapeDataString(owner.Sub)}", $"&ownerParticipantId={Uri.EscapeDataString(searcher.Sub)}",
                     "&kind=bundle", "&kind=single", "&status=Paused", "&status=Removed", "&Status=Active",
                 })
        {
            Assert.Equal(all, Ids(await OkAsync(searcher.Client, Url(word, extra))));
        }
    }

    [Fact]
    public void T11_38_TheRulebooksListOfFieldClasses_IsAsItWasBeforeT11()
    {
        var classes = typeof(FieldClass)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(FieldClass))
            .Select(f => ((FieldClass)f.GetValue(null)!).Name)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "LoginEmail", "ContactEmail", "DisplayName", "StrategyBody", "ParticipantActive", "ArtifactName", "ArtifactDescription",
                "ArtifactOwnerParticipantId", "NegotiationStatus", "NegotiationEndsAt", "NegotiationPartyA", "NegotiationPartyB",
                "NegotiationArtifactId", "OfferAmount", "OfferCurrency", "OfferTerms", "OfferStatus", "OfferNegotiationId",
                "SoftDeletedAt", "EntityVersion", "EntityCreatedAt", "EngineSettingValue", "ParticipantListingLimit",
                // T20 (task document 3.6): the verified mark and the two bot classes. T11 still adds none.
                "ContactEmailVerified", "BotName", "BotScope",
                // T21 (task document 3.6): a strategy's guardrails and a copy as such.
                "StrategyGuardrails", "StrategyAttachment",
                // T62 (task document 2.15, 3.6): a person's profile defaults.
                "StrategyDefaults",
                // T22 (task document 3.6, question 11 (a)): the doorway's facts.
                "DoorwayFacts",
                // T63 (task document 3.6): a platform default strategy and its guidance.
                "PlatformDefaultStrategy", "PlatformDefaultGuidance",
                // T49 (task document 2.7): a rating's score, level and reasons.
                "RatingScore", "RatingLevel", "RatingReasons",
                // T49 (task document 2.7): a side's feedback after a deal.
                "DealFeedback",
                // T24 (task document 3.10): the two reasons, a report's text, reporter and status, a block.
                "ParticipantSuspensionReason", "ListingRemovalReason", "ReportReason", "ReportReporter", "ReportStatus", "BlockedParticipant",
                // T61 (task document 2.8): the field checks' setup and a listing's open hold.
                "FieldCheckSetup", "ListingHold",
                // T47 (task document 3.6): a public and a private knowledge file's text.
                "KnowledgePublic", "KnowledgePrivate",
                // T23 (task document 4): a listing's photo as its owner has it, and a row of the prohibited list.
                "ListingPhoto", "ProhibitedEntry",
                // T67 (task document 3.14): a deal's contact email, as the assistant that took part gets it.
                "DealContactEmail",
            },
            classes);
    }

    // ---- T11d: the filter values as markers (T11-35 to T11-37), and the found-by list (T11-38) ----

    /// <summary>
    /// The filter values of one run as marker texts. Intent, city, unit, the two amounts and the
    /// two times are markers. State and category come from fixed lists, so they cannot be: the
    /// listings use <c>TX</c> and <c>goods</c>. A ZIP is five digits, which could stand by chance
    /// in a log line or a trace; it is a marker in the statements, as a number of its own, and
    /// elsewhere only in the form <c>zip=…</c> in which a query string would carry it.
    /// </summary>
    private sealed record FilterMarkers(string Word, string Intent, string City, string Unit, string Zip)
    {
        public const string Min = "4718.2938";
        public const string Max = "8293.4718";
        public const string From = "2031-07-13T05:17:29.4718293+03:00";
        public const string To = "2031-09-13T05:17:29.5928374-04:00";

        public static FilterMarkers New()
        {
            var zip = (10000 + Random.Shared.Next(90000)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new(
                "mkw" + Guid.NewGuid().ToString("N")[..12],
                "mki" + Guid.NewGuid().ToString("N")[..12],
                "Mkc" + Guid.NewGuid().ToString("N")[..12],
                "MKU" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(),
                zip);
        }

        /// <summary>Every filter at once, as the query string carries them.</summary>
        public string Filters
            => $"&intent={Intent}&category=goods&state=TX&city={City}&zip={Zip}&valueUnit={Unit}"
               + $"&valueMin={Min}&valueMax={Max}&timeFrom={Uri.EscapeDataString(From)}&timeTo={Uri.EscapeDataString(To)}";

        /// <summary>Every form a marker could take in a log line or a trace, plain and URL-coded.</summary>
        public IEnumerable<string> Forms()
        {
            var moments = new[] { DateTimeOffset.Parse(From, System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse(To, System.Globalization.CultureInfo.InvariantCulture) };
            foreach (var text in new[]
                     {
                         Intent, City, Unit, Min, Max, From, To, "4718293", "5928374", "zip=" + Zip,
                         moments[0].UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                         moments[1].UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                         moments[0].UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                         moments[1].UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                     })
            {
                yield return text;
                yield return Uri.EscapeDataString(text);
            }
        }

        /// <summary>
        /// The statements also may not hold the ZIP itself, as a number of its own: no digit just
        /// before or after it. A ZIP put in a statement stands so, quoted or bare. Inside a longer
        /// number it is chance: the PostgreSQL rank multiplies by 1000000, which holds 10000.
        /// </summary>
        public Regex ZipAsANumber() => new($"(?<![0-9]){Zip}(?![0-9])", RegexOptions.CultureInvariant);
    }

    /// <summary>Two listings held by every marker filter, and one held by none, of one owner.</summary>
    private static async Task<(ListingParty Searcher, FilterMarkers Markers)> FilteredListingsAsync(IsolatedWebApplicationFactory host)
    {
        var owner = await RegisterAsync(host, "owner");
        var searcher = await RegisterAsync(host, "searcher");
        var markers = FilterMarkers.New();
        var fields = new ListingSearchFilterCalls.Fields(
            Intent: markers.Intent, Category: "goods", State: "TX", City: markers.City, Zip: markers.Zip,
            Values: [(5000m, markers.Unit)], Periods: [("2031-08-01T00:00:00Z", "2031-08-02T00:00:00Z")]);
        await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{markers.Word} one", fields);
        await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{markers.Word} two", fields);
        await ListingSearchFilterCalls.CreateWithAsync(owner.Client, $"{markers.Word} three", new ListingSearchFilterCalls.Fields());
        return (searcher, markers);
    }

    /// <summary>The searches with every filter: both orders, a first and a later page.</summary>
    private static async Task<List<HttpResponseMessage>> RunFilteredSearchesAsync(HttpClient client, FilterMarkers markers)
    {
        var responses = new List<HttpResponseMessage>();
        foreach (var sort in new[] { "newest", "best" })
        {
            var url = Url(markers.Word, markers.Filters + "&sort=" + sort);
            var all = await OkAsync(client, url);
            Assert.Equal(2, Ids(all).Count);
            var first = await OkAsync(client, url + "&limit=1");
            responses.Add(await client.GetAsync(url + "&limit=1&cursor=" + Next(first)));
        }

        return responses;
    }

    private static void AssertNoMarker(string text, IEnumerable<string> forms, string where)
    {
        foreach (var form in forms)
        {
            var leak = text.Split('\n').FirstOrDefault(l => l.Contains(form, StringComparison.OrdinalIgnoreCase));
            Assert.True(leak is null, $"{where} carries a marker: {leak}");
        }
    }

    [Fact]
    public async Task T11_35_NoFilterValueStandsInAnyStatement_AndEveryStatementOfTheSearchReads()
    {
        var (searcher, markers) = await FilteredListingsAsync(_factory);
        _factory.CommandCounter.Reset();
        _factory.Transactions.Count = 0;

        foreach (var response in await RunFilteredSearchesAsync(searcher.Client, markers))
        {
            using (response)
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var statements = _factory.CommandCounter.Statements;
        var search = SearchStatements(statements);
        Assert.Contains(search, s => SlowSearchStatements.IsFind(s) && s.Contains("\"ArtifactValues\"", StringComparison.Ordinal) && s.Contains("\"TimePeriods\"", StringComparison.Ordinal));
        Assert.Contains(search, SlowSearchStatements.IsLoad);
        var zip = markers.ZipAsANumber();
        foreach (var statement in statements)
        {
            AssertNoMarker(statement, markers.Forms(), "A statement");
            Assert.False(zip.IsMatch(statement), $"A statement carries the ZIP: {statement}");
        }
        Assert.All(search, s => Assert.StartsWith("SELECT", s.TrimStart(), StringComparison.OrdinalIgnoreCase));
        AssertSearchTransactions(_factory.Transactions.Count, statements);
    }

    [Fact]
    public async Task T11_36_NoFilterValueStandsInAnyLogLine_ATimeLimitRefusalIncluded()
    {
        var (searcher, markers) = await FilteredListingsAsync(_logs);
        _logs.Capture.Clear();

        foreach (var response in await RunFilteredSearchesAsync(searcher.Client, markers))
            response.Dispose();

        _logs.TimeLimit = TimeSpan.FromMilliseconds(300);
        _logs.Slow.Find = ListingSearchDatabase.OnPostgres ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(800);
        using (var refused = await searcher.Client.GetAsync(Url(markers.Word, markers.Filters)))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);

        var lines = _logs.Capture.Lines;
        Assert.Contains(lines, l => l.Contains("\"Level\":\"Debug\"", StringComparison.Ordinal) || l.Contains("\"Level\":\"Trace\"", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("Filters=intent,category,state,city,zip,value,time", StringComparison.Ordinal));
        AssertNoMarker(WithoutClockAndTraceIds(_logs.Capture.Text), markers.Forms(), "A log line");
    }

    /// <summary>
    /// The formatter's lines without the values of the two members it fills from no request:
    /// <c>Time</c>, the clock with seven digits of fraction, which equals a seven-digit form such
    /// as 4718293 by chance once in ten million lines, and <c>TraceId</c>, 32 random hex digits.
    /// Message, Category and the exception members are searched as written. This holds because the
    /// formatter writes flat lines, with no state or scopes as nested members: a quote inside
    /// Message is written escaped, so the pattern cannot reach into it. If the formatter ever
    /// writes nested members, a nested <c>Time</c> or <c>TraceId</c> would be blanked too.
    /// </summary>
    private static string WithoutClockAndTraceIds(string text)
        => Regex.Replace(text, "\"(Time|TraceId)\":\"[^\"]*\"", "\"$1\":\"\"", RegexOptions.CultureInvariant);

    [Fact]
    public async Task T11_37_NoFilterValueStandsInAnyTraceSent_WithEveryTraceSampled_AndTheLibrarysDefault()
    {
        Assert.Null(Environment.GetEnvironmentVariable("OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION"));
        await using var receiver = await TraceReceiver.StartAsync();
        using var host = new TracingHost(receiver.BaseAddress);
        var (searcher, markers) = await FilteredListingsAsync(host);

        var stopped = new ConcurrentDictionary<ActivityTraceId, TaskCompletionSource>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.Kind == ActivityKind.Server && stopped.TryGetValue(activity.TraceId, out var done))
                    done.TrySetResult();
            },
        };
        ActivitySource.AddActivityListener(listener);

        foreach (var url in new[] { Url(markers.Word, markers.Filters), Url(markers.Word, markers.Filters + "&sort=best") })
        {
            var traceId = ActivityTraceId.CreateRandom();
            var done = stopped.GetOrAdd(traceId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId.ToHexString()}-00f067aa0ba902b7-01");
            using var response = await searcher.Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, Ids(JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement).Count);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush(30_000), "the exporter did not flush");

        var sent = string.Join("\n", receiver.Bodies.Select(b => Encoding.UTF8.GetString(b)));
        Assert.Contains("/search/artifacts", sent, StringComparison.Ordinal);
        if (ListingSearchDatabase.OnPostgres)
            Assert.Contains("\"ArtifactValues\"", sent, StringComparison.Ordinal); // the find's span was sent too
        AssertNoMarker(sent, markers.Forms(), "A trace");
    }

    [Fact]
    public async Task T11_38_TheParametersThatNarrowAResult_AreExactlyTheFiltersOfSection7_2()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var searcher = await RegisterAsync(_factory, "searcher");
        var word = Word();
        var full = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, word, ListingSearchFilterCalls.Full);
        var bare = await ListingSearchFilterCalls.CreateWithAsync(owner.Client, word, new ListingSearchFilterCalls.Fields(Intent: "buy"));
        var both = new[] { bare, full };

        // Each filter of §7.2 narrows the result to the listing it holds.
        foreach (var filter in ListingSearchFilterCalls.EachFilter)
            Assert.Equal(new[] { full }, Ids(await OkAsync(searcher.Client, Url(word, filter))));

        // A parameter of any other name narrows nothing, with a value the full listing holds: the
        // listing's other fields, the parts of the filters under other names, and the search columns.
        foreach (var extra in new[]
                 {
                     "name=" + word, "description=A%20listed%20item", "entities=" + word, "properties=x", "facts=x", "locations=x",
                     "location=TX", "locationState=TX", "locationCity=Austin", "locationZip=78701", "city=", "postalCode=78701",
                     "country=US", "values=50", "value=50", "amount=50", "currency=USD", "unit=USD", "min=10", "max=100", "price=50",
                     "valueFrom=10", "valueTo=100", "periods=x", "timePeriods=x", "start=2027-03-10T00:00:00Z", "end=2027-03-12T00:00:00Z",
                     "time=2027-03-11T00:00:00Z", "from=2027-03-01T00:00:00Z", "to=2027-03-31T00:00:00Z", "createdAt=2027-01-01T00:00:00Z",
                     "id=" + full, "kind=single", "type=goods", "categories=goods", "states=TX", "zips=78701", "intents=sell",
                     "q2=" + word, "filter=state:TX", "where=1=1", "searchNames=" + word, "searchWords=" + word,
                 })
        {
            Assert.Equal(both, Ids(await OkAsync(searcher.Client, Url(word, "&" + extra))));
        }
    }

    /// <summary>An engine host with tracing on, every trace sampled, sending to the stand-in receiver.</summary>
    private sealed class TracingHost(string receiver) : IsolatedWebApplicationFactory
    {
        protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_traces";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting(ObservabilityExtensions.TracesExporterKey, "otlp");
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", receiver);
            builder.UseSetting("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");
            builder.UseSetting(ObservabilityExtensions.SampleRatioKey, "1");
        }
    }

    /// <summary>A local OTLP/HTTP stand-in on 127.0.0.1 that keeps every body it is sent.</summary>
    private sealed class TraceReceiver : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ConcurrentQueue<byte[]> _bodies;

        private TraceReceiver(WebApplication app, ConcurrentQueue<byte[]> bodies, string baseAddress)
        {
            _app = app;
            _bodies = bodies;
            BaseAddress = baseAddress;
        }

        public string BaseAddress { get; }

        public IReadOnlyList<byte[]> Bodies => _bodies.ToArray();

        public static async Task<TraceReceiver> StartAsync()
        {
            var bodies = new ConcurrentQueue<byte[]>();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.Run(async context =>
            {
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body);
                bodies.Enqueue(body.ToArray());
                context.Response.StatusCode = StatusCodes.Status200OK;
            });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new TraceReceiver(app, bodies, address);
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}

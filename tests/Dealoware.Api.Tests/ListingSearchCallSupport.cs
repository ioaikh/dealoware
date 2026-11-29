using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Application.Search;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// A search host whose search statements can be made slow, and whose time limit a test sets
/// (T11 spec §10.2; plan §4: the test host's extra interceptor). On PostgreSQL the wait is in
/// the database itself, so a cancel can be seen there; on SQLite it is a wait that nothing can
/// cancel, as a running SQLite statement cannot be.
/// </summary>
public class ListingSearchSlowFactory : IsolatedWebApplicationFactory
{
    public SlowSearchStatements Slow { get; } = new();

    public ListingSearchTransactionCounter Transactions { get; } = new();

    public StatementHook Hook { get; } = new();

    /// <summary>The time limit of the next search; read when each search starts.</summary>
    public TimeSpan TimeLimit { get; set; } = ListingSearchTimeLimit.Default.Value;

    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_slow";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Slow, Transactions, Hook];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddTransient(_ => new ListingSearchTimeLimit(TimeLimit)));
    }
}

/// <summary>
/// The slow search host with the search warm-up left on, as in production: the test run's own
/// setting is cleared for this host (T11 spec §10.2).
/// </summary>
public sealed class ListingSearchWarmUpOnFactory : ListingSearchSlowFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_warmup";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting(Dealoware.Api.Search.ListingSearchWarmUpService.DisabledSetting, string.Empty);
        base.ConfigureWebHost(builder);
    }
}

/// <summary>
/// The slow search host with every log category captured from the lowest level, through the
/// engine's own log format, in the manner of the log-privacy test (T11-36).
/// </summary>
public sealed class ListingSearchLogCaptureFactory : ListingSearchSlowFactory
{
    public FormatterCapture Capture { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_listing_search_logs";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureLogging(logging => logging
            .AddProvider(Capture)
            .AddFilter<FormatterCapture>(category: null, level: Microsoft.Extensions.Logging.LogLevel.Trace));
    }
}

/// <summary>
/// Runs <see cref="Action"/> once, just before the first statement read by a reader whose text
/// <see cref="When"/> accepts: another write landing between two statements of a search.
/// </summary>
public sealed class StatementHook : DbCommandInterceptor
{
    public Func<string, bool>? When { get; set; }

    public Func<Task>? Action { get; set; }

    /// <summary>How many times the action ran.</summary>
    public int Ran { get; private set; }

    public void Reset()
    {
        When = null;
        Action = null;
        Ran = 0;
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        var when = When;
        if (when is not null && when(command.CommandText))
        {
            When = null;
            Ran++;
            await Action!();
        }

        return result;
    }
}

/// <summary>
/// Makes the search's find (statement 2) and its first load statement (the listing rows) wait
/// before they are sent, each for the time set, and on PostgreSQL the statement that asks which
/// words are ignored (statement 1, T11c). Nothing else is slowed.
/// </summary>
public sealed class SlowSearchStatements : DbCommandInterceptor
{
    public TimeSpan Find { get; set; }

    public TimeSpan Load { get; set; }

    /// <summary>Statement 1, on PostgreSQL (T11c).</summary>
    public TimeSpan Ignored { get; set; }

    public void Reset()
    {
        Find = TimeSpan.Zero;
        Load = TimeSpan.Zero;
        Ignored = TimeSpan.Zero;
    }

    /// <summary>Statement 1: the words as one array parameter, and no table read.</summary>
    public static bool IsIgnoredWords(string sql) => sql.Contains("unnest(@words::text[])", StringComparison.Ordinal);

    /// <summary>Statement 2: the only statement with the page's size as a parameter.</summary>
    public static bool IsFind(string sql) => sql.Contains("LIMIT @take", StringComparison.Ordinal);

    /// <summary>Statement 3: the listing rows of the page, with the rules of who is shown, joined to nothing.</summary>
    public static bool IsLoad(string sql)
        => sql.Contains("FROM \"Artifacts\" AS ", StringComparison.Ordinal)
           && sql.Contains("\"OwnerParticipantId\" <>", StringComparison.Ordinal)
           && !sql.Contains("JOIN", StringComparison.Ordinal)
           && !IsFind(sql);

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        var wait = IsFind(command.CommandText) ? Find
            : IsLoad(command.CommandText) ? Load
            : IsIgnoredWords(command.CommandText) ? Ignored
            : TimeSpan.Zero;
        if (wait > TimeSpan.Zero)
            await WaitAsync(command, wait, cancellationToken);
        return result;
    }

    /// <summary>The text of the database's own wait, so that a test can look for it running.</summary>
    public const string SleepStatementStart = "SELECT pg_sleep(";

    private static async Task WaitAsync(DbCommand command, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (command is NpgsqlCommand)
        {
            await using var sleep = command.Connection!.CreateCommand();
            sleep.Transaction = command.Transaction;
            sleep.CommandText = SleepStatementStart + wait.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + ")";
            await sleep.ExecuteNonQueryAsync(cancellationToken);
            return;
        }

        // A running SQLite statement cannot be cancelled: the wait ignores the token.
        Thread.Sleep(wait);
    }
}

/// <summary>The T11b tests' shared steps: searches, walks, cursors and listings to find.</summary>
internal static class ListingSearchCalls
{
    /// <summary>A word no other listing holds: letters and digits only, so the cut keeps it whole.</summary>
    public static string Word() => "w" + Guid.NewGuid().ToString("N")[..15];

    /// <summary>The search route with <paramref name="q"/> coded for the URL, and the raw extra parameters.</summary>
    public static string Url(string q, string extra = "")
        => "/search/artifacts?q=" + Uri.EscapeDataString(q) + extra;

    /// <summary>A search that must answer 200; the answer's body.</summary>
    public static async Task<JsonElement> OkAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"search {url}: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>A search that must be refused with 400 and exactly this one message.</summary>
    public static async Task AssertRefusedAsync(HttpClient client, string url, string message)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"search {url}: {(int)response.StatusCode} {text}");
        var only = Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateObject());
        Assert.Equal("error", only.Name);
        Assert.Equal(message, only.Value.GetString());
    }

    public static List<Guid> Ids(JsonElement page)
        => page.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();

    public static string? Next(JsonElement page) => page.GetProperty("nextCursor").GetString();

    /// <summary>Every page of a search, following <c>nextCursor</c> until it is null.</summary>
    public static async Task<List<List<Guid>>> WalkAsync(HttpClient client, string url, int limit, int mostPages = 200)
    {
        var pages = new List<List<Guid>>();
        string? cursor = null;
        do
        {
            var page = await OkAsync(client, url + "&limit=" + limit + (cursor is null ? string.Empty : "&cursor=" + cursor));
            pages.Add(Ids(page));
            cursor = Next(page);
            Assert.True(pages.Count <= mostPages, "The walk does not end.");
        } while (cursor is not null);

        return pages;
    }

    /// <summary>A listing made through the real create call, with one entity.</summary>
    public static Task<Guid> CreateListingAsync(
        HttpClient owner, string name, string description = "A listed item", string intent = "sell", (string Name, string Value)? property = null)
    {
        var entity = new Dictionary<string, object?> { ["name"] = name, ["description"] = description };
        if (property is { } p)
            entity["properties"] = new[] { new { name = p.Name, type = "string", value = p.Value } };
        return CreateIdAsync(owner, JsonSerializer.Serialize(new { entities = new[] { entity }, intent }));
    }

    /// <summary>
    /// <paramref name="count"/> listings of <paramref name="owner"/>, each named
    /// "<paramref name="word"/> item i", created one second apart from <paramref name="first"/>,
    /// written straight to the store and then put in step by the refill pass. Their IDs, oldest first.
    /// </summary>
    public static async Task<List<Guid>> SeedAsync(WebApplicationFactory<Program> host, string owner, string word, int count, DateTimeOffset? first = null)
    {
        var start = (first ?? new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero)).ToUniversalTime();
        var ids = new List<Guid>();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            for (var i = 0; i < count; i++)
            {
                var id = Guid.NewGuid();
                ids.Add(id);
                await ListingSearchSupport.InsertAsThePreviousReleaseAsync(
                    db, id, owner, $"{word} item {i}",
                    createdAt: start.AddSeconds(i).ToString(SqliteSortableUtcDateTimeOffsetConverter.Format, CultureInfo.InvariantCulture));
            }

            await tx.CommitAsync();
        }

        await ListingSearchSupport.SettleAsync(db);
        return ids;
    }

    /// <summary>The cursor's text, decoded from base64url.</summary>
    public static string Decode(string cursor)
    {
        var standard = cursor.Replace('-', '+').Replace('_', '/');
        standard += new string('=', (4 - standard.Length % 4) % 4);
        return Encoding.ASCII.GetString(Convert.FromBase64String(standard));
    }

    /// <summary>A text coded as a cursor is: base64url, no padding.</summary>
    public static string Encode(string text) => Encode(Encoding.ASCII.GetBytes(text));

    public static string Encode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A client of the same participant that signs in with a short-lived token.</summary>
    public static async Task<HttpClient> TokenClientAsync(WebApplicationFactory<Program> host, ListingParty party)
    {
        var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = party.ApiKey });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token!.AccessToken}");
        return client;
    }

    /// <summary>The search's own statements: those that read the listing table.</summary>
    public static List<string> SearchStatements(IEnumerable<string> statements)
        => statements.Where(s => s.Contains("\"Artifacts\"", StringComparison.Ordinal)).ToList();

    /// <summary>The collected lines at Error or Critical, from any part of the engine.</summary>
    public static List<string> ErrorLines(IEnumerable<string> lines)
        => lines.Where(l => l.Contains("|Error|", StringComparison.Ordinal) || l.Contains("|Critical|", StringComparison.Ordinal)).ToList();
}

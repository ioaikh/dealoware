using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Application.Auth.Dtos;
using Dealoware.Infrastructure.Persistence;
using Dealoware.Infrastructure.Speed;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>A clock that runs with the real one, moved by a test.</summary>
public sealed class MovableClock : TimeProvider
{
    private long _offsetTicks;

    public TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));

    public void Move(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}

/// <summary>
/// T18: a test host with its own speed settings, a clock the test can move (the copy's memory, the
/// kept credential checks and the settings' minute), and the caller's address from the
/// <see cref="PeerHeader"/> header (the connection's address as the load balancer would be, before
/// the forwarded headers are read). Another host of the same store shares the database and the
/// address key, as two copies of the engine do.
/// </summary>
public class SpeedWebApplicationFactory : IsolatedWebApplicationFactory
{
    /// <summary>The test's header that sets the connection's address.</summary>
    public const string PeerHeader = "X-Test-Peer";

    /// <summary>The connection's address when the test names none.</summary>
    public const string DefaultPeer = "203.0.113.10";

    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly string _environment;

    public SpeedWebApplicationFactory(IReadOnlyDictionary<string, string?>? settings = null, string environment = "Development")
        : base(
            sqliteConnectionString: null,
            totpKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            recoveryHmacKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ipHmacKey: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
    {
        _settings = settings ?? new Dictionary<string, string?>();
        _environment = environment;
    }

    /// <summary>Another copy of the engine on the same database, with the same address key.</summary>
    public SpeedWebApplicationFactory(SpeedWebApplicationFactory sameStore, IReadOnlyDictionary<string, string?>? settings = null)
        : base(
            sqliteConnectionString: sameStore.SqliteConnectionString,
            totpKey: sameStore.TotpKey,
            recoveryHmacKey: sameStore.RecoveryHmacKey,
            ipHmacKey: sameStore.IpHmacKey)
    {
        _settings = settings ?? sameStore._settings;
        _environment = sameStore._environment;
        _sharesStore = true;
    }

    private readonly bool _sharesStore;

    /// <summary>
    /// On PostgreSQL the test database is shared by every class, and the counters a test reads are
    /// counted from the table: the first host of a test starts with an empty table (the tests run
    /// one at a time, and no other class reads it). SQLite's store is the host's own.
    /// </summary>
    protected override Microsoft.Extensions.Hosting.IHost CreateHost(Microsoft.Extensions.Hosting.IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        if (!_sharesStore)
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
            if (db.Database.IsNpgsql())
                db.SpeedWindows.ExecuteDelete();
        }

        return host;
    }

    public MovableClock Clock { get; } = new();

    /// <summary>The declared body length of the last request the host received (null: none declared).</summary>
    public long? LastContentLength { get; set; }

    /// <summary>
    /// A little before the host was made: the counters a test reads are those written since (the
    /// tests run one at a time; on PostgreSQL other classes' rows share the table).
    /// </summary>
    public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow.AddSeconds(-2);

    /// <summary>The kept credential checks' size; null for the engine's.</summary>
    public int? CallerCacheCapacity { get; init; }

    public CallerCheck CallerCheck => Services.GetRequiredService<CallerCheck>();

    public SpeedCounter Counter => Services.GetRequiredService<SpeedCounter>();

    public SpeedMemory Memory => Services.GetRequiredService<SpeedMemory>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment(_environment);
        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(TimeProvider) || d.ServiceType == typeof(CallerCheck)).ToList())
                services.Remove(descriptor);
            services.AddSingleton<TimeProvider>(Clock);
            var capacity = CallerCacheCapacity;
            services.AddSingleton(provider => capacity is { } size
                ? new CallerCheck(provider.GetRequiredService<TimeProvider>(), size)
                : new CallerCheck(provider.GetRequiredService<TimeProvider>()));
            services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(new SpeedPeerStartupFilter(this));
        });
    }

    public async Task<T> ReadAsync<T>(Func<DealowareDbContext, Task<T>> read)
    {
        using var scope = Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<DealowareDbContext>());
    }

    public HttpClient ClientFrom(string? peer = null)
    {
        var client = CreateClient();
        if (peer is not null)
            client.DefaultRequestHeaders.Add(PeerHeader, peer);
        return client;
    }
}

/// <summary>
/// A speed host on a PostgreSQL database of its own, for the tests that write the engine settings'
/// speed rows (on the shared database they would change every other class's limits). On SQLite
/// every host has its own store anyway.
/// </summary>
public sealed class SpeedSettingsWebApplicationFactory : SpeedWebApplicationFactory
{
    public SpeedSettingsWebApplicationFactory(IReadOnlyDictionary<string, string?>? settings = null)
        : base(settings)
    {
    }

    protected override string? PostgresDatabaseName => "dealoware_ci_speed_settings";
}

/// <summary>Sets the connection's address from the test's header, before the engine's own steps.</summary>
internal sealed class SpeedPeerStartupFilter(SpeedWebApplicationFactory factory) : Microsoft.AspNetCore.Hosting.IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.Use((context, nextStep) =>
            {
                var named = context.Request.Headers[SpeedWebApplicationFactory.PeerHeader].FirstOrDefault();
                context.Connection.RemoteIpAddress = IPAddress.Parse(string.IsNullOrEmpty(named) ? SpeedWebApplicationFactory.DefaultPeer : named);
                factory.LastContentLength = context.Request.ContentLength;
                return nextStep();
            });
            next(app);
        };
}

/// <summary>A participant registered through the engine: its client (signed in with its key), its sub, ID and key.</summary>
public sealed record SpeedParty(HttpClient Client, string Sub, Guid Id, string ApiKey);

/// <summary>
/// Every one of the counter's places taken on PostgreSQL, as in a flood: as many statements as it
/// has places, each waiting on one row this holds locked, until they time out (2 seconds) or this
/// is disposed.
/// </summary>
internal sealed class CounterHold : IAsyncDisposable
{
    private readonly Npgsql.NpgsqlConnection _connection;
    private readonly Npgsql.NpgsqlTransaction _transaction;
    private Task[] _statements = [];

    private CounterHold(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public static async Task<CounterHold> AllAsync(SpeedWebApplicationFactory host)
    {
        var take = new SpeedTake(Dealoware.Domain.Speed.SpeedWindow.AddressKind, "held-" + TestIds.Letters(12), 60);
        await host.Counter.TakeAsync([take], CancellationToken.None);

        // The lock on a connection of its own: the counter's are all left to the statements.
        Assert.True(IsolatedWebApplicationFactory.TryBuildTestPostgresConnectionString(out var database));
        var connection = new Npgsql.NpgsqlConnection(database);
        await connection.OpenAsync();
        var hold = new CounterHold(connection, await connection.BeginTransactionAsync());
        await using (var rowLock = new Npgsql.NpgsqlCommand(
            "SELECT 1 FROM \"SpeedWindows\" WHERE \"Kind\" = @k AND \"Subject\" = @s FOR UPDATE", connection, hold._transaction))
        {
            rowLock.Parameters.AddWithValue("k", take.Kind);
            rowLock.Parameters.AddWithValue("s", take.Subject);
            Assert.NotNull(await rowLock.ExecuteScalarAsync());
        }

        // Each takes its place before its first wait, so every place is taken when this returns.
        hold._statements = Enumerable.Range(0, SpeedCounter.MaxConnections)
            .Select(_ => (Task)host.Counter.TakeAsync([take], CancellationToken.None))
            .ToArray();
        return hold;
    }

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync();
        await _connection.DisposeAsync();
        foreach (var statement in _statements)
        {
            try
            {
                await statement;
            }
            catch (SpeedCounterUnavailableException)
            {
                // Its two seconds on the locked row ran out.
            }
        }
    }
}

internal static class SpeedTestSupport
{
    public static async Task<SpeedParty> RegisterAsync(SpeedWebApplicationFactory host, string? peer = null, string scheme = "ApiKey")
    {
        var client = host.ClientFrom(peer);
        using var response = await client.PostAsJsonAsync("/auth/register", new RegisterRequest { DisplayName = "speed-" + TestIds.Letters(8) });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"register: {(int)response.StatusCode} {text}");
        var registered = JsonSerializer.Deserialize<RegisterResponse>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        client.DefaultRequestHeaders.Add("Authorization", $"{scheme} {registered.ApiKey}");
        var id = await host.ReadAsync(db => db.Participants.Where(p => p.Sub == registered.Sub).Select(p => p.Id).SingleAsync());
        return new SpeedParty(client, registered.Sub, id, registered.ApiKey);
    }

    /// <summary>A token from the key, through the engine.</summary>
    public static async Task<string> TokenAsync(SpeedWebApplicationFactory host, string apiKey, string? peer = null)
    {
        using var client = host.ClientFrom(peer);
        using var response = await client.PostAsJsonAsync("/auth/token", new TokenRequest { ApiKey = apiKey });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"token: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("accessToken").GetString()!;
    }

    public static HttpClient Bearer(SpeedWebApplicationFactory host, string credential, string? peer = null)
    {
        var client = host.ClientFrom(peer);
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer {credential}");
        return client;
    }

    /// <summary>
    /// Waits until the window of <paramref name="windowSeconds"/> on the database's clock has at
    /// least <paramref name="secondsLeft"/> to run, so a burst sent now stays in one window.
    /// </summary>
    public static async Task AwayFromWindowEdgeAsync(SpeedWebApplicationFactory host, int windowSeconds = 60, int secondsLeft = 20)
    {
        for (var i = 0; i < 200; i++)
        {
            var now = await DatabaseNowAsync(host);
            var into = now.ToUnixTimeMilliseconds() % (windowSeconds * 1000L);
            if (windowSeconds * 1000L - into >= secondsLeft * 1000L)
                return;
            await Task.Delay(500);
        }

        Assert.Fail("The window's edge did not pass.");
    }

    /// <summary>The database's clock (SQLite's is the machine's).</summary>
    public static Task<DateTimeOffset> DatabaseNowAsync(SpeedWebApplicationFactory host)
        => host.ReadAsync(async db => db.Database.IsNpgsql()
            ? (await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT now() AS \"Value\"").ToListAsync()).Single()
            : DateTimeOffset.UtcNow);

    /// <summary>A 429 of the counting step: <c>Retry-After</c> from 1 to <paramref name="most"/>, the shared body. The seconds.</summary>
    public static async Task<int> AssertRateLimitedAsync(HttpResponseMessage response, int most = 60, string error = "rate_limited")
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, $"{(int)response.StatusCode}: {text}");
        var seconds = (int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds;
        Assert.InRange(seconds, 1, most);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(["error", "message", "retryAfterSeconds"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(error, body.GetProperty("error").GetString());
        Assert.Equal(seconds, body.GetProperty("retryAfterSeconds").GetInt32());
        return seconds;
    }

    /// <summary>The counters of one kind in the table.</summary>
    public static Task<List<Dealoware.Domain.Speed.SpeedWindow>> CountersAsync(SpeedWebApplicationFactory host, string kind)
        => host.ReadAsync(db => db.SpeedWindows.AsNoTracking().Where(w => w.Kind == kind && w.ChangedAt >= host.Started).ToListAsync());

    /// <summary>Stores a speed setting's row as the operator's change would (a test on its own database).</summary>
    public static Task SetSpeedSettingAsync(SpeedWebApplicationFactory host, string key, string value)
        => host.ReadAsync(async db =>
        {
            await db.EngineSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
            var row = Dealoware.Domain.Settings.EngineSetting.Unsaved(Dealoware.Domain.Speed.SpeedLimit.RowIds[key], key);
            row.Edit(value, DateTimeOffset.UtcNow);
            db.EngineSettings.Add(row);
            return await db.SaveChangesAsync();
        });

    /// <summary>Removes every speed setting's row (a test on its own database leaves none behind).</summary>
    public static Task ClearSpeedSettingsAsync(SpeedWebApplicationFactory host)
    {
        var keys = Dealoware.Domain.Speed.SpeedLimit.Keys.ToArray();
        return host.ReadAsync(db => db.EngineSettings.Where(s => keys.Contains(s.Key)).ExecuteDeleteAsync());
    }

    /// <summary>
    /// Moves the windows of the counters matched back by <paramref name="by"/>, one row at a time
    /// with the value worked out here (SQLite cannot add to its stored text in a statement).
    /// </summary>
    public static Task MoveWindowsBackAsync(SpeedWebApplicationFactory host, System.Linq.Expressions.Expression<Func<Dealoware.Domain.Speed.SpeedWindow, bool>> which, TimeSpan by)
        => host.ReadAsync(async db =>
        {
            var rows = await db.SpeedWindows.AsNoTracking().Where(which).Select(w => new { w.Kind, w.Subject, w.WindowStartedAt }).ToListAsync();
            foreach (var row in rows)
            {
                var moved = row.WindowStartedAt - by;
                await db.SpeedWindows.Where(w => w.Kind == row.Kind && w.Subject == row.Subject)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.WindowStartedAt, moved));
            }

            return rows.Count;
        });

    /// <summary>A signed-in admin session of the CoreOwner, second factor passed, as the admin tests seed one.</summary>
    public static async Task<Guid> AdminSessionAsync(SpeedWebApplicationFactory host)
    {
        var now = host.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        var session = Dealoware.Domain.Admin.AdminSession.Create(TestCoreOwner.Email, "testhmac-not-an-ip", now);
        session.MarkTotpVerified();
        await host.ReadAsync(db =>
        {
            db.AdminSessions.Add(session);
            return db.SaveChangesAsync();
        });
        return session.Id;
    }

    /// <summary>A request on the admin host with the session's cookie and, when it changes something, its anti-forgery pair.</summary>
    public static Task<HttpResponseMessage> AdminSendAsync(
        SpeedWebApplicationFactory host,
        HttpMethod method,
        string path,
        Guid session,
        string? body = null,
        IReadOnlyDictionary<string, string>? headers = null,
        string peer = SpeedWebApplicationFactory.DefaultPeer)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = Dealoware.Infrastructure.Admin.AdminHostOptions.ProductionAdminHost;
        request.Headers.TryAddWithoutValidation(SpeedWebApplicationFactory.PeerHeader, peer);
        var cookies = new List<string> { $"{Dealoware.Api.Admin.AdminSessionCookie.Name}={session:D}" };
        if (method != HttpMethod.Get)
        {
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            cookies.Add($"{Dealoware.Api.Admin.AdminAntiForgeryCookie.Name}={nonce}");
            request.Headers.TryAddWithoutValidation(
                Dealoware.Api.Admin.AdminAntiForgeryCookie.HeaderName,
                host.Services.GetRequiredService<Dealoware.Api.Admin.AdminAntiForgeryService>().ComputeRequestToken(nonce));
            request.Headers.TryAddWithoutValidation("Origin", Dealoware.Infrastructure.Admin.AdminHostOptions.ProductionAdminOrigin);
        }

        request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(name, value);
        if (body is not null)
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return client.SendAsync(request);
    }

    /// <summary>A token signed with the host's key: the sub, the key it names (none, as before T18), and its expiry.</summary>
    public static string TokenWith(SpeedWebApplicationFactory host, string sub, Guid? keyId, DateTimeOffset expires, string? jti = null)
    {
        var settings = host.Services.GetRequiredService<Dealoware.Infrastructure.Auth.JwtSettings>();
        var claims = new List<System.Security.Claims.Claim>
        {
            new(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub, sub),
            new(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Jti, jti ?? Guid.NewGuid().ToString()),
        };
        if (keyId is { } key)
            claims.Add(new System.Security.Claims.Claim(Dealoware.Infrastructure.Auth.JwtService.KeyClaim, key.ToString("D")));
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            issuer: Dealoware.Infrastructure.Auth.JwtService.Issuer,
            audience: Dealoware.Infrastructure.Auth.JwtService.Audience,
            claims: claims,
            notBefore: expires.AddHours(-2).UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(
                new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(settings.SigningKey)),
                Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256));
        return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>The statements since the counter's reset that read a credential: keys, participants or revoked tokens.</summary>
    public static List<string> CredentialLookups(SpeedWebApplicationFactory host)
        => host.CommandCounter.Statements
            .Where(s => s.Contains("\"ApiKeyCredentials\"", StringComparison.Ordinal)
                        || s.Contains("\"Participants\"", StringComparison.Ordinal)
                        || s.Contains("\"RevokedTokens\"", StringComparison.Ordinal))
            .ToList();

    public static Dictionary<string, string?> Limits(
        int? key = null, int? address = null, int? changes = null, int? searches = null, int? starts = null,
        int? register = null, int? token = null, int window = 60, int? photos = null)
    {
        var settings = new Dictionary<string, string?>();
        void Put(string name, int? value)
        {
            if (value is { } v)
                settings[$"{Dealoware.Domain.Speed.SpeedLimit.DefaultsSection}:{name}"] = v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Put(Dealoware.Domain.Speed.SpeedLimit.KeyPerMinuteKey, key);
        Put(Dealoware.Domain.Speed.SpeedLimit.PhotoSlotsPerDayKey, photos);
        Put(Dealoware.Domain.Speed.SpeedLimit.AddressPerMinuteKey, address);
        Put(Dealoware.Domain.Speed.SpeedLimit.ParticipantChangesPerMinuteKey, changes);
        Put(Dealoware.Domain.Speed.SpeedLimit.ParticipantSearchesPerMinuteKey, searches);
        Put(Dealoware.Domain.Speed.SpeedLimit.StartsPerDayKey, starts);
        if (register is { } r)
        {
            settings["RateLimiting:AuthRegister:PermitLimit"] = r.ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings["RateLimiting:AuthRegister:WindowSeconds"] = window.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (token is { } t)
        {
            settings["RateLimiting:AuthToken:PermitLimit"] = t.ToString(System.Globalization.CultureInfo.InvariantCulture);
            settings["RateLimiting:AuthToken:WindowSeconds"] = window.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return settings;
    }
}

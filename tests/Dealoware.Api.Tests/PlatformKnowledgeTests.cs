using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Dealoware.Domain.Knowledge;
using Dealoware.Infrastructure;
using Dealoware.Infrastructure.Events;
using Dealoware.Infrastructure.Knowledge;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.EventStartupTests;

namespace Dealoware.Api.Tests;

/// <summary>
/// T47-18 (task document 2.8; E9.7, KNO-15): the engine's link to the secure store of platform
/// knowledge. The settings: <c>none</c> by default; an unknown adapter, and a missing or wrong
/// setting of <c>https</c>, stop the start with a message that names the setting and never its
/// value (the real process too, as <see cref="EventStartupTests"/>); the start never calls the
/// store. The <c>https</c> adapter against a local test server: the notes read, 404 as none, and
/// every other answer (a redirect, a slow one, one over 1 MiB, a broken one) as the one fault, with
/// neither the address nor the key in it, in a log or in a trace. The marker walk is
/// PlatformKnowledgeTests.Walk.cs. Runs on SQLite, and in CI's PostgreSQL job too
/// (.github/workflows/ci.yml).
/// </summary>
[Collection("AdminHostProcessTests")]
public sealed partial class PlatformKnowledgeTests
{
    private const string StoreAddress = "https://store.example.com/knowledge";

    private static readonly PlatformKnowledgeSubject Subject = new(KnowledgeSubjectKind.Participant, Guid.NewGuid());

    private static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    private static Func<string, string?> Settings(string? adapter, string? address = null, string? key = null)
        => name => name switch
        {
            PlatformKnowledgeOptions.AdapterSetting => adapter,
            PlatformKnowledgeOptions.AddressSetting => address,
            PlatformKnowledgeOptions.KeySetting => key,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not one of the store's settings.")
        };

    private static HttpsPlatformKnowledgeReader ReaderOf(string address, string key, TimeSpan? limit = null)
    {
        var options = PlatformKnowledgeOptions.Read(Settings("https", address, key), isDevelopment: true);
        return limit is { } of ? new HttpsPlatformKnowledgeReader(options, of) : new HttpsPlatformKnowledgeReader(options);
    }

    /// <summary>The one fault, and nothing in it: not the store's address or port, not the key, not what went wrong.</summary>
    private static async Task AssertUnavailableAsync(HttpsPlatformKnowledgeReader reader, string address, string key, string because)
    {
        var fault = await Record.ExceptionAsync(() => reader.ReadAsync(Subject));
        Assert.True(fault is PlatformKnowledgeUnavailableException, $"{because}: {fault?.GetType().Name ?? "no fault"}");
        Assert.Equal(PlatformKnowledgeUnavailableException.Text, fault!.Message);
        Assert.Null(fault.InnerException);
        Assert.Empty(fault.Data);
        var whole = fault.ToString();
        Assert.DoesNotContain(new Uri(address).Authority, whole, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(key, whole, StringComparison.OrdinalIgnoreCase);
    }

    // ---- The interface and the settings ------------------------------------------------------

    [Fact]
    public void T47_18_TheInterface_OnlyReads()
        => Assert.Equal(
            [nameof(IPlatformKnowledgeReader.ReadAsync)],
            typeof(IPlatformKnowledgeReader).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Select(m => m.Name));

    [Fact]
    public void T47_18_ASubject_IsAParticipantABotOrAListing_ByItsId()
    {
        foreach (var kind in KnowledgeSubjectKind.All)
            Assert.Equal(kind, new PlatformKnowledgeSubject(kind, Guid.NewGuid()).Kind);
        Assert.Throws<ArgumentException>(() => new PlatformKnowledgeSubject("offer", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => new PlatformKnowledgeSubject(KnowledgeSubjectKind.Bot, Guid.Empty));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("none")]
    [InlineData(" none ")]
    public async Task T47_18_NoAdapter_IsNone_AndEverySubjectHasNoNotes(string? adapter)
    {
        // An address or a key with no adapter changes nothing.
        foreach (var options in new[]
                 {
                     PlatformKnowledgeOptions.Read(Settings(adapter), isDevelopment: false),
                     PlatformKnowledgeOptions.Read(Settings(adapter, StoreAddress, NewKey()), isDevelopment: false)
                 })
        {
            Assert.Equal(PlatformKnowledgeOptions.None, options.Adapter);
            await using var services = new ServiceCollection().AddPlatformKnowledge(options).BuildServiceProvider();
            var reader = Assert.IsType<NoPlatformKnowledge>(services.GetRequiredService<IPlatformKnowledgeReader>());
            foreach (var kind in KnowledgeSubjectKind.All)
                Assert.Empty(await reader.ReadAsync(new PlatformKnowledgeSubject(kind, Guid.NewGuid())));
        }
    }

    public static TheoryData<string, string?, string?, string> Refused => new()
    {
        // adapter, address, key, the setting the message names
        { "s3", StoreAddress, "a-key", PlatformKnowledgeOptions.AdapterSetting },
        { "HTTPS", StoreAddress, "a-key", PlatformKnowledgeOptions.AdapterSetting },
        { "http", StoreAddress, "a-key", PlatformKnowledgeOptions.AdapterSetting },
        { "https", null, "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "  ", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "store.example.com", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "/knowledge", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "https://", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "ftp://store.example.com/knowledge", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "file:///knowledge", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "https://user:word@example.com/knowledge", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "https://store.example.com/knowledge?part=1", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", "https://store.example.com/knowledge#part", "a-key", PlatformKnowledgeOptions.AddressSetting },
        { "https", StoreAddress, null, PlatformKnowledgeOptions.KeySetting },
        { "https", StoreAddress, " ", PlatformKnowledgeOptions.KeySetting },
        { "https", StoreAddress, "two words", PlatformKnowledgeOptions.KeySetting },
        { "https", StoreAddress, "two\r\nlines", PlatformKnowledgeOptions.KeySetting },
        { "https", StoreAddress, "cl\u00E9", PlatformKnowledgeOptions.KeySetting },
    };

    private static void AssertNamesTheSettingOnly(string message, string named, params string?[] values)
    {
        Assert.StartsWith(named + " must be ", message, StringComparison.Ordinal);
        foreach (var value in values)
        {
            // "https" and "http" are words of the messages themselves.
            if (!string.IsNullOrWhiteSpace(value) && value is not ("https" or "http" or "HTTPS" or "https://"))
                Assert.DoesNotContain(value.Trim(), message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void T47_18_AWrongSetting_IsRefused_NamingTheSetting_NeverItsValue(string adapter, string? address, string? key, string named)
    {
        foreach (var development in new[] { false, true })
        {
            var refused = Assert.Throws<InvalidOperationException>(
                () => PlatformKnowledgeOptions.Read(Settings(adapter, address, key), development));
            AssertNamesTheSettingOnly(refused.Message, named, adapter, address, key);
        }
    }

    [Fact]
    public void T47_18_APlainHttpAddress_IsRefused_OutsideDevelopment()
    {
        const string plain = "http://127.0.0.1:8099/knowledge";
        var refused = Assert.Throws<InvalidOperationException>(
            () => PlatformKnowledgeOptions.Read(Settings("https", plain, NewKey()), isDevelopment: false));
        AssertNamesTheSettingOnly(refused.Message, PlatformKnowledgeOptions.AddressSetting, plain);
        Assert.Equal(PlatformKnowledgeOptions.Https, PlatformKnowledgeOptions.Read(Settings("https", plain, NewKey()), isDevelopment: true).Adapter);
    }

    [Theory]
    [InlineData("https://store.example.com", "https://store.example.com")]
    [InlineData(" https://store.example.com/ ", "https://store.example.com")]
    [InlineData("https://Store.Example.com:8443/a/knowledge/", "https://store.example.com:8443/a/knowledge")]
    public void T47_18_ARightAddressAndKey_AreTaken_AndToldToNobody(string address, string taken)
    {
        var key = NewKey();
        var options = PlatformKnowledgeOptions.Read(Settings(" https ", address, $" {key}\n"), isDevelopment: false);

        Assert.Equal((PlatformKnowledgeOptions.Https, taken, key), (options.Adapter, options.Address, options.Key));
        using var reader = new HttpsPlatformKnowledgeReader(options);
        foreach (var text in new[] { options.ToString(), reader.ToString()! })
        {
            Assert.DoesNotContain("example.com", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        }
    }

    // ---- The start ---------------------------------------------------------------------------

    [Theory]
    [InlineData("s3", null, false, PlatformKnowledgeOptions.AdapterSetting)]
    [InlineData("https", null, true, PlatformKnowledgeOptions.AddressSetting)]
    [InlineData("https", "http://store.example.com/knowledge", true, PlatformKnowledgeOptions.AddressSetting)]
    [InlineData("https", StoreAddress, false, PlatformKnowledgeOptions.KeySetting)]
    public void T47_18_Process_Production_AWrongSetting_ExitsWithCode1(string adapter, string? address, bool withKey, string named)
    {
        var key = withKey ? NewKey() : string.Empty;
        var (exitCode, stderr) = RunApiProcess(new Dictionary<string, string>
        {
            [EventSigningKeys.KeySetting] = EventSigningKeys.NewPrivateKeyPem(),
            [EventSigningKeys.KeyIdSetting] = "2026-12",
            [PlatformKnowledgeOptions.AdapterSetting] = adapter,
            [PlatformKnowledgeOptions.AddressSetting] = address ?? string.Empty,
            [PlatformKnowledgeOptions.KeySetting] = key
        });

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.OrdinalIgnoreCase);
        var line = Assert.Single(stderr.Split('\n'), l => l.Contains("DEALOWARE_PLATFORM_KNOWLEDGE", StringComparison.Ordinal));
        AssertNamesTheSettingOnly(line.Trim(), named, adapter, address, key);
        Assert.DoesNotContain("store.example.com", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T47_18_AnEngineWithNoSetting_HasNoStore()
    {
        await using var host = new IsolatedWebApplicationFactory();
        Assert.IsType<NoPlatformKnowledge>(host.Services.GetRequiredService<IPlatformKnowledgeReader>());
        Assert.Contains(host.LogCollector.Lines, l => l.Contains("[PlatformKnowledge] Adapter: none", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T47_18_TheStart_NeverCallsTheStore_AndNoLogNamesIt()
    {
        var key = NewKey();
        await using var store = await StoreServer.StartAsync(Json("""{"notes":[]}"""));
        await using var host = new SpeedWebApplicationFactory(new Dictionary<string, string?>
        {
            [PlatformKnowledgeOptions.AdapterSetting] = "https",
            [PlatformKnowledgeOptions.AddressSetting] = store.Address,
            [PlatformKnowledgeOptions.KeySetting] = key
        });

        using (var health = await host.CreateClient().GetAsync("/health"))
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Empty(store.Requests);
        Assert.Contains(host.LogCollector.Lines, l => l.Contains("[PlatformKnowledge] Adapter: https", StringComparison.Ordinal));

        // The engine's own reader, as its first reader will ask for it: read, and then not there.
        var reader = Assert.IsType<HttpsPlatformKnowledgeReader>(host.Services.GetRequiredService<IPlatformKnowledgeReader>());
        Assert.Empty(await reader.ReadAsync(Subject));
        Assert.Single(store.Requests);
        await store.DisposeAsync();
        await AssertUnavailableAsync(reader, store.Address, key, "the store is down");

        Assert.DoesNotContain(host.LogCollector.Lines, l => l.Contains(new Uri(store.Address).Authority, StringComparison.Ordinal));
        Assert.DoesNotContain(host.LogCollector.Lines, l => l.Contains(key, StringComparison.OrdinalIgnoreCase));
    }

    // ---- The https adapter -------------------------------------------------------------------

    [Theory]
    [InlineData(KnowledgeSubjectKind.Participant, "participants")]
    [InlineData(KnowledgeSubjectKind.Bot, "bots")]
    [InlineData(KnowledgeSubjectKind.Listing, "listings")]
    public async Task T47_18_TheNotesOfASubject_AreRead_WithTheKey(string kind, string folder)
    {
        var key = NewKey();
        await using var store = await StoreServer.StartAsync(Json(
            """
            {"notes":[
              {"text":"Answers within the hour.\nPrefers pick-up \u00e9t\u00e9.","at":"2026-12-24T14:05:00Z","from":"negotiation"},
              {"text":"","at":"2026-12-24T09:05:00.5-05:00","from":"review","more":{"ignored":true}}
            ],"next":null}
            """));
        using var reader = ReaderOf(store.Address + "/", key);
        var id = Guid.NewGuid();

        var notes = await reader.ReadAsync(new PlatformKnowledgeSubject(kind, id));

        Assert.Equal(
            [
                new PlatformKnowledgeNote("Answers within the hour.\nPrefers pick-up été.", new DateTimeOffset(2026, 12, 24, 14, 5, 0, TimeSpan.Zero), "negotiation"),
                new PlatformKnowledgeNote("", new DateTimeOffset(2026, 12, 24, 14, 5, 0, 500, TimeSpan.Zero), "review")
            ],
            notes);
        Assert.All(notes, n => Assert.Equal(TimeSpan.Zero, n.At.Offset));
        var request = Assert.Single(store.Requests);
        Assert.Equal(("GET", $"/knowledge/{folder}/{id:D}", $"Bearer {key}", "application/json"), (request.Method, request.Target, request.Authorization, request.Accept));
    }

    [Fact]
    public async Task T47_18_NotFound_IsNoNotes()
    {
        await using var store = await StoreServer.StartAsync(Status(404));
        using var reader = ReaderOf(store.Address, NewKey());
        Assert.Empty(await reader.ReadAsync(Subject));
        Assert.Single(store.Requests);
    }

    [Theory]
    [InlineData(201)]
    [InlineData(204)]
    [InlineData(304)]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(410)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task T47_18_EveryOtherStatus_IsTheOneFault_AskedOnce(int status)
    {
        var key = NewKey();
        await using var store = await StoreServer.StartAsync(Status(status));
        using var reader = ReaderOf(store.Address, key);
        await AssertUnavailableAsync(reader, store.Address, key, status.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Single(store.Requests);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task T47_18_ARedirect_IsNotFollowed_SoTheKeyGoesNowhereElse(int status)
    {
        var key = NewKey();
        await using var elsewhere = await StoreServer.StartAsync(Json("""{"notes":[]}"""));
        await using var store = await StoreServer.StartAsync(context =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.Location = elsewhere.Address + context.Request.Path;
            return Task.CompletedTask;
        });
        using var reader = ReaderOf(store.Address, key);

        await AssertUnavailableAsync(reader, store.Address, key, "a redirect");

        Assert.Single(store.Requests);
        Assert.Empty(elsewhere.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"notes":null}""")]
    [InlineData("""{"notes":{}}""")]
    [InlineData("""{"notes":["a note"]}""")]
    [InlineData("""{"notes":[{"at":"2026-12-24T14:05:00Z","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":"2026-12-24T14:05:00Z"}]}""")]
    [InlineData("""{"notes":[{"text":null,"at":"2026-12-24T14:05:00Z","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":1,"at":"2026-12-24T14:05:00Z","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":"2026-12-24T14:05:00Z","from":null}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":"yesterday","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":"2026-12-24T14:05:00","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":1766585100,"from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"\ud83d","at":"2026-12-24T14:05:00Z","from":"review"}]}""")]
    [InlineData("""{"notes":[{"text":"a","at":"2026-12-24T14:05:00Z","from":"review"}]""")]
    public async Task T47_18_ABrokenAnswer_IsTheOneFault(string body)
    {
        var key = NewKey();
        await using var store = await StoreServer.StartAsync(Json(body));
        using var reader = ReaderOf(store.Address, key);
        await AssertUnavailableAsync(reader, store.Address, key, body);
        Assert.Single(store.Requests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T47_18_AnAnswer_IsReadUpTo1MiB_AndNoFurther(bool lengthGiven)
    {
        var key = NewKey();
        var size = HttpsPlatformKnowledgeReader.MaxAnswerBytes;
        Assert.Equal(1_048_576, size);
        await using var store = await StoreServer.StartAsync(async context =>
        {
            var answer = Encoding.ASCII.GetBytes("""{"notes":[]}""".PadRight(Volatile.Read(ref size)));
            if (lengthGiven)
                context.Response.ContentLength = answer.Length;
            await context.Response.Body.WriteAsync(answer, context.RequestAborted);
        });
        using var reader = ReaderOf(store.Address, key);

        Assert.Empty(await reader.ReadAsync(Subject));
        Volatile.Write(ref size, HttpsPlatformKnowledgeReader.MaxAnswerBytes + 1);
        await AssertUnavailableAsync(reader, store.Address, key, "one byte over 1 MiB");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T47_18_ASlowAnswer_IsTheOneFault_AtTheLimit(bool headersSent)
    {
        Assert.Equal(TimeSpan.FromSeconds(5), HttpsPlatformKnowledgeReader.TimeLimit);
        var key = NewKey();
        await using var store = await StoreServer.StartAsync(async context =>
        {
            if (headersSent)
            {
                await context.Response.WriteAsync("""{"notes":[""", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }

            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        // A limit of the test's own; the store would never finish.
        using var reader = ReaderOf(store.Address, key, TimeSpan.FromMilliseconds(500));

        await AssertUnavailableAsync(reader, store.Address, key, "a slow answer").WaitAsync(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task T47_18_TheCallersOwnCancel_IsNotTheStoresFault()
    {
        await using var store = await StoreServer.StartAsync(context => Task.Delay(Timeout.Infinite, context.RequestAborted));
        using var reader = ReaderOf(store.Address, NewKey());
        using var cancel = new CancellationTokenSource();
        var reading = reader.ReadAsync(Subject, cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => reading);
    }

    [Fact]
    public async Task T47_18_ACertificateTheEngineDoesNotTrust_IsTheOneFault_AndTheKeyIsNeverSent()
    {
        var key = NewKey();
        await using var receiver = TestReceiver.Start("localhost");
        var address = $"https://localhost:{receiver.Port}/knowledge";
        using var reader = ReaderOf(address, key);

        await AssertUnavailableAsync(reader, address, key, "a certificate not trusted");

        Assert.True(receiver.Connections > 0, "The receiver was not reached.");
        Assert.Empty(receiver.Requests);
    }

    [Fact]
    public async Task T47_18_ARead_LeavesNoTrace()
    {
        var spans = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("System.Net", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = activity => spans.Enqueue(activity.OperationName)
        };
        ActivitySource.AddActivityListener(listener);
        await using var store = await StoreServer.StartAsync(Json("""{"notes":[]}"""));

        // A plain client's call makes a span, so the listener hears them.
        using (var plain = new HttpClient())
        using (await plain.GetAsync(store.Address))
            Assert.NotEmpty(spans);
        spans.Clear();

        using var outer = new Activity("a request of the engine").Start();
        using var reader = ReaderOf(store.Address, NewKey());
        await reader.ReadAsync(Subject);

        Assert.Empty(spans);
        Assert.False(store.Requests[^1].HasTraceHeader);
        Assert.True(store.Requests[0].HasTraceHeader);
    }

    private static Func<HttpContext, Task> Status(int status) => context =>
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    };

    private static Func<HttpContext, Task> Json(string body) => context =>
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(body);
    };

    /// <summary>A local stand-in for a store, on 127.0.0.1 with plain HTTP, that keeps what it was asked.</summary>
    private sealed class StoreServer : IAsyncDisposable
    {
        public sealed record Received(string Method, string Target, string Authorization, string Accept, bool HasTraceHeader);

        private readonly WebApplication _app;
        private readonly ConcurrentQueue<Received> _requests;

        private StoreServer(WebApplication app, ConcurrentQueue<Received> requests, string address)
        {
            _app = app;
            _requests = requests;
            Address = address + "/knowledge";
        }

        /// <summary>The address an operator would set.</summary>
        public string Address { get; }

        public IReadOnlyList<Received> Requests => _requests.ToArray();

        public static async Task<StoreServer> StartAsync(Func<HttpContext, Task> answer)
        {
            var requests = new ConcurrentQueue<Received>();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.Run(async context =>
            {
                requests.Enqueue(new Received(
                    context.Request.Method,
                    context.Request.Path + context.Request.QueryString,
                    context.Request.Headers.Authorization.ToString(),
                    context.Request.Headers.Accept.ToString(),
                    context.Request.Headers.TraceParent.Count > 0));
                try
                {
                    await answer(context);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // The engine went away, as a slow answer's test wants.
                }
            });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new StoreServer(app, requests, address);
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}

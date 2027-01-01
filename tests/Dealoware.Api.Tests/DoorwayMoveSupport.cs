using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Dealoware.Api.Doorway;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static Dealoware.Api.Tests.DoorwayTestSupport;
using static Dealoware.Api.Tests.StrategyTestSupport;

namespace Dealoware.Api.Tests;

public sealed class DoorwayMoveHost : DoorwayHost
{
    public KeyBarrier Barrier { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_moves";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Slow, Barrier];
}

public sealed class DoorwayGuardrailHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_guardrails";
}

public sealed class DoorwayRoundHost : DoorwayHost
{
    public KeyBarrier Barrier { get; } = new();

    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_rounds";

    protected override IEnumerable<IInterceptor> ExtraDbInterceptors => [Slow, Barrier];
}

/// <summary>
/// T22e1 (T22-10): holds one keyed request at a point of its run, so its twin under the same key
/// can commit first. Armed for one request: the first context that reads the receipts table is
/// the one held, either at its next statement after that read (<see cref="HoldAtNextStatement"/>)
/// or before its second read of the receipts (<see cref="HoldAtSecondReceiptRead"/>). Disarmed
/// otherwise; every other context passes.
/// </summary>
public sealed class KeyBarrier : DbCommandInterceptor
{
    public const int HoldAtNextStatement = 1;
    public const int HoldAtSecondReceiptRead = 2;

    private readonly object _gate = new();
    private int _mode;
    private DbContext? _caught;
    private TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Arms the barrier for the next request that reads the receipts.</summary>
    public void Arm(int mode)
    {
        lock (_gate)
        {
            _mode = mode;
            _caught = null;
            _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Completes when the held request is waiting at the barrier.</summary>
    public Task Reached => _reached.Task;

    /// <summary>Lets the held request go on, and disarms the barrier.</summary>
    public void Release()
    {
        lock (_gate)
            _mode = 0;
        _release.TrySetResult();
    }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await WaitAsync(command, eventData);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await WaitAsync(command, eventData);
        return result;
    }

    public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await WaitAsync(command, eventData);
        return result;
    }

    private static bool IsReceiptRead(DbCommand command)
        => command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
           && command.CommandText.Contains("\"RequestReceipts\"", StringComparison.Ordinal);

    private async Task WaitAsync(DbCommand command, CommandEventData eventData)
    {
        Task release;
        lock (_gate)
        {
            if (_mode == 0 || eventData.Context is null)
                return;
            if (_caught is null)
            {
                if (IsReceiptRead(command))
                    _caught = eventData.Context;
                return;
            }

            if (!ReferenceEquals(_caught, eventData.Context))
                return;
            if (_mode == HoldAtSecondReceiptRead && !IsReceiptRead(command))
                return;

            _mode = 0;
            release = _release.Task;
        }

        _reached.TrySetResult();
        await release;
    }
}

public sealed class DoorwayRepeatHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_repeat";
}

public sealed class DoorwayWithdrawHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_withdraw";
}

public sealed class DoorwayParityHost : DoorwayHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_doorway_parity";
}

/// <summary>
/// T22e1's shared steps for the doorway's moves (task document 2.2, 2.4, 2.5, 2.8, 3.2 to 3.4):
/// a negotiation with a copy on each side, a move through the doorway with or without T16's key,
/// its answers, the platform's round limit set through the console, and the rows a move writes.
/// </summary>
internal static class DoorwayMoveSupport
{
    /// <summary>The five moves of T22e1, in order (the accept is T22f's).</summary>
    public static readonly string[] Moves = ["accept_offer", "close_negotiation", "counter_offer", "create_offer", "decline_offer", "withdraw_offer"];

    /// <summary>A neutral original: no price, no currency, no rounds, no end.</summary>
    public const string NeutralOriginal = """{"name":"TEST neutral","strategyBody":"Talk it through."}""";

    /// <summary>A negotiation with a copy for each side, and the two parties.</summary>
    public sealed record Deal(DoorwayParty Owner, DoorwayParty Buyer, Guid Listing, Guid Negotiation);

    /// <summary>
    /// An owner's listing and a buyer's negotiation on it, each side with a copy of
    /// <paramref name="ownersOriginal"/> and <paramref name="buyersOriginal"/> attached to the
    /// negotiation (none for a null one). T63f (T63-13): the start gives each side its default
    /// copy, so for a null one the side's no copy is written to the store, as the previous
    /// release left it (<see cref="StrategyTestSupport.WithoutDefaultCopiesAsync"/>).
    /// </summary>
    public static async Task<Deal> DealAsync(
        PlatformTestHost host,
        string? ownersOriginal = NeutralOriginal,
        string? buyersOriginal = NeutralOriginal)
    {
        var owner = await PartyAsync(host, "owner");
        var buyer = await PartyAsync(host, "buyer");
        var listing = await ListingTestHarness.CreateIdAsync(owner.Client);
        var negotiation = await ListingTestHarness.StartIdAsync(buyer.Client, listing);
        if (ownersOriginal is null || buyersOriginal is null)
            await StrategyTestSupport.WithoutDefaultCopiesAsync(host, negotiation);
        if (ownersOriginal is not null)
            await CopyAsync(owner, negotiation, ownersOriginal);
        if (buyersOriginal is not null)
            await CopyAsync(buyer, negotiation, buyersOriginal);
        return new Deal(owner, buyer, listing, negotiation);
    }

    /// <summary>The party's copy of a new original on the negotiation, with its neutral parameters.</summary>
    public static async Task CopyAsync(DoorwayParty party, Guid negotiation, string original, object? parameters = null)
    {
        var id = await StrategyTestSupport.CreateIdAsync(party.Client, original);
        await AttachOkAsync(party.Client, OnNegotiation(negotiation), id, parameters);
    }

    public static object Place(Guid negotiation, decimal? amount, string? currency = "USD", string? terms = null)
        => new { negotiationId = negotiation, amount, currency, terms };

    public static object Counter(Guid offer, decimal? amount, string? currency = "USD", string? terms = null)
        => new { offerId = offer, amount, currency, terms };

    public static object Offer(Guid offer) => new { offerId = offer };

    public static object Target(Guid negotiation) => new { negotiationId = negotiation };

    /// <summary>A doorway call with T16's key in its header.</summary>
    public static Task<HttpResponseMessage> KeyedAsync(HttpClient client, string key, string toolName, object? parameters, string? input = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/assistant/invoke")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { toolName, toolParameters = parameters, input }), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    /// <summary>A move that must take effect: 200, <c>outcome</c> <c>done</c>; the answer.</summary>
    public static async Task<JsonElement> MoveOkAsync(HttpClient client, string toolName, object parameters)
    {
        using var response = await InvokeAsync(client, toolName, parameters);
        return await MovedAsync(response, toolName);
    }

    /// <summary>The answer of a move that took effect, checked.</summary>
    public static async Task<JsonElement> MovedAsync(HttpResponseMessage response, string toolName)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{toolName}: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement.Clone();
        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal("done", answer.GetProperty("outcome").GetString());
        Assert.Equal(DoorwayMoveRunner.ResponseTextOf(toolName), answer.GetProperty("responseText").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyUsed").ValueKind);
        Assert.Equal(toolName, answer.GetProperty("toolResult").GetProperty("toolName").GetString());
        return answer;
    }

    /// <summary>
    /// T22f (3.2): the answer of an accept that waits, checked: 200, <c>outcome</c> <c>waits</c>,
    /// its fixed text, and exactly the waiting accept's ID, the offer's ID and <c>waiting</c>, each
    /// <c>DoorwayFacts</c>, then (T67) the negotiation of the offer. The waiting accept's ID.
    /// </summary>
    public static async Task<Guid> WaitsAsync(HttpResponseMessage response, Guid offer)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"accept_offer: {(int)response.StatusCode} {text}");
        var answer = JsonDocument.Parse(text).RootElement.Clone();
        Assert.True(answer.GetProperty("success").GetBoolean());
        Assert.Equal("waits", answer.GetProperty("outcome").GetString());
        Assert.Equal("The accept waits for your owner.", answer.GetProperty("responseText").GetString());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("strategyUsed").ValueKind);
        var fields = FieldsOf(answer);
        Assert.Equal(["waitingAcceptId", "offerId", "status", "negotiationId"], fields.Select(f => f.Name).ToArray());
        Assert.Equal(["DoorwayFacts", "DoorwayFacts", "DoorwayFacts", "OfferNegotiationId"], fields.Select(f => f.Class).ToArray());
        Assert.NotEqual(Guid.Empty, fields[3].Value.GetGuid());
        Assert.Equal(offer, fields[1].Value.GetGuid());
        Assert.Equal("waiting", fields[2].Value.GetString());
        return fields[0].Value.GetGuid();
    }

    /// <summary>T22f: a doorway accept that must wait; the waiting accept's ID.</summary>
    public static async Task<Guid> WaitsOkAsync(HttpClient client, Guid offer)
    {
        using var response = await InvokeAsync(client, "accept_offer", new { offerId = offer });
        return await WaitsAsync(response, offer);
    }

    /// <summary>The offer's ID in a place's or counter's answer.</summary>
    public static Guid OfferIdOf(JsonElement answer) => ByName(answer)["offerId"].Value.GetGuid();

    /// <summary>A place through the doorway that takes effect; the offer's ID.</summary>
    public static async Task<Guid> PlaceOkAsync(DoorwayParty party, Guid negotiation, decimal amount, string? terms = null)
        => OfferIdOf(await MoveOkAsync(party.Assistant, "create_offer", Place(negotiation, amount, terms: terms)));

    /// <summary>A counter through the doorway that takes effect; the counter's ID.</summary>
    public static async Task<Guid> CounterOkAsync(DoorwayParty party, Guid offer, decimal amount)
        => OfferIdOf(await MoveOkAsync(party.Assistant, "counter_offer", Counter(offer, amount)));

    /// <summary>A refusal by the doorway's rules: 403, <c>REFUSED</c>, the reason and its fixed text.</summary>
    public static async Task AssertRefusedAsync(HttpResponseMessage response, string reason, string text)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{(int)response.StatusCode} {body}");
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Equal("refused", answer.GetProperty("outcome").GetString());
        Assert.Equal(reason, answer.GetProperty("reason").GetString());
        Assert.Equal("REFUSED", answer.GetProperty("errorCode").GetString());
        Assert.Equal(text, answer.GetProperty("errorMessage").GetString());
    }

    public static async Task AssertRefusedAsync(Task<HttpResponseMessage> sending, string reason, string text)
    {
        using var response = await sending;
        await AssertRefusedAsync(response, reason, text);
    }

    /// <summary>A refusal by the move's own route: its status and text, <c>MOVE_REFUSED</c>, no reason.</summary>
    public static async Task AssertMoveRefusedAsync(HttpResponseMessage response, HttpStatusCode status, string text)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode} {body}");
        var answer = JsonDocument.Parse(body).RootElement;
        Assert.False(answer.GetProperty("success").GetBoolean());
        Assert.Equal("refused", answer.GetProperty("outcome").GetString());
        Assert.True(!answer.TryGetProperty("reason", out var reason) || reason.ValueKind == JsonValueKind.Null);
        Assert.Equal("MOVE_REFUSED", answer.GetProperty("errorCode").GetString());
        Assert.Equal(text, answer.GetProperty("errorMessage").GetString());
    }

    public static async Task AssertMoveRefusedAsync(Task<HttpResponseMessage> sending, HttpStatusCode status, string text)
    {
        using var response = await sending;
        await AssertMoveRefusedAsync(response, status, text);
    }

    public static async Task AssertNotFoundAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        await DoorwayTestSupport.AssertNotFoundAsync(response);
    }

    /// <summary>
    /// The platform's round limit set through the console (T22a's setting, a version check), and
    /// the host's clock moved a minute on so the engine reads it.
    /// </summary>
    public static async Task SetRoundLimitAsync(SpeedWebApplicationFactory host, int limit)
    {
        var session = await SpeedTestSupport.AdminSessionAsync(host);
        var path = Dealoware.Api.Admin.AdminEngineSettingsEndpoints.AssistantPaths[AssistantSetting.RoundLimitKey];
        string etag;
        using (var read = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Get, path, session))
        {
            var text = await read.Content.ReadAsStringAsync();
            Assert.True(read.StatusCode == HttpStatusCode.OK, $"{(int)read.StatusCode}: {text}");
            etag = read.Headers.ETag!.ToString();
            // The console refuses a change to the value it holds.
            if (JsonDocument.Parse(text).RootElement.GetProperty("value").GetInt32() == limit)
            {
                host.Clock.Move(TimeSpan.FromSeconds(61));
                return;
            }
        }

        using (var saved = await SpeedTestSupport.AdminSendAsync(host, HttpMethod.Patch, path, session,
                   body: $$"""{"value":{{limit.ToString(CultureInfo.InvariantCulture)}}}""",
                   headers: new Dictionary<string, string> { ["If-Match"] = etag }))
        {
            var text = await saved.Content.ReadAsStringAsync();
            Assert.True(saved.StatusCode == HttpStatusCode.OK, $"{(int)saved.StatusCode}: {text}");
        }

        host.Clock.Move(TimeSpan.FromSeconds(61));
    }

    /// <summary>
    /// The rows a move may write in the negotiation, as one text: its offers, open-offer slots,
    /// history, events, the receipts of its parties, its stops and its final moves.
    /// </summary>
    public static Task<string> RowsAsync(PlatformTestHost host, Guid negotiation)
        => ListingTestHarness.ReadAsync(host, async db =>
        {
            var offers = (await db.Offers.AsNoTracking().Where(o => o.NegotiationId == negotiation).ToListAsync())
                .OrderBy(o => o.Id).Select(o => $"offer {o.Id} {o.Status} {o.Amount} {o.Currency} {o.Version}");
            var slots = (await db.OfferOpenSlots.AsNoTracking().Where(s => s.NegotiationId == negotiation).ToListAsync())
                .OrderBy(s => s.Id).Select(s => $"slot {s.Id} {s.OfferId} {s.ReleasedAt is null}");
            var history = (await db.OfferHistory.AsNoTracking().Where(h => h.NegotiationId == negotiation).ToListAsync())
                .OrderBy(h => h.Id).Select(h => $"history {h.Id} {h.Action} {h.DoorwayBotId}");
            var events = (await db.EngineEvents.AsNoTracking().Where(e => e.NegotiationId == negotiation).ToListAsync())
                .OrderBy(e => e.Sequence).Select(e => $"event {e.Sequence} {e.Type} {e.Reason}");
            var receipts = (await db.RequestReceipts.AsNoTracking().Where(r => r.NegotiationId == negotiation).ToListAsync())
                .OrderBy(r => r.Id).Select(r => $"receipt {r.Id} {r.StatusCode}");
            var stops = (await db.DoorwayStops.AsNoTracking().Where(s => s.NegotiationId == negotiation).ToListAsync())
                .OrderBy(s => s.Side).Select(s => $"stop {s.Side} {s.Reason}");
            var finals = (await db.DoorwayFinalMoves.AsNoTracking().Where(m => m.NegotiationId == negotiation).ToListAsync())
                .OrderBy(m => m.Side).Select(m => $"final {m.Side} {m.Move}");
            var status = await db.Negotiations.AsNoTracking().Where(n => n.Id == negotiation).Select(n => n.Status).SingleAsync();
            return string.Join("\n", new[] { $"negotiation {status}" }
                .Concat(offers).Concat(slots).Concat(history).Concat(events).Concat(receipts).Concat(stops).Concat(finals));
        });

    public static Task<int> ReceiptCountAsync(PlatformTestHost host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.RequestReceipts.CountAsync(r => r.CallerSub == sub));

    public static Task<List<Dealoware.Domain.Doorway.DoorwayStop>> StopsAsync(PlatformTestHost host, Guid negotiation)
        => ListingTestHarness.ReadAsync(host, db => db.DoorwayStops.AsNoTracking().Where(s => s.NegotiationId == negotiation).ToListAsync());

    public static Task<List<Dealoware.Domain.Doorway.DoorwayFinalMove>> FinalMovesAsync(PlatformTestHost host, Guid negotiation)
        => ListingTestHarness.ReadAsync(host, db => db.DoorwayFinalMoves.AsNoTracking().Where(m => m.NegotiationId == negotiation).ToListAsync());

    /// <summary>The negotiation's events of <paramref name="type"/>, oldest first.</summary>
    public static async Task<List<Dealoware.Domain.Events.EngineEvent>> EventsAsync(PlatformTestHost host, Guid negotiation, string type)
        => (await ListingTestHarness.ReadAsync(host, db => db.EngineEvents.AsNoTracking()
                .Where(e => e.NegotiationId == negotiation && e.Type == type).ToListAsync()))
            .OrderBy(e => e.Sequence).ToList();

    /// <summary>The history entries of the offer, oldest first.</summary>
    public static async Task<List<Dealoware.Domain.Negotiations.OfferHistoryEntry>> HistoryAsync(PlatformTestHost host, Guid offer)
        => (await ListingTestHarness.ReadAsync(host, db => db.OfferHistory.AsNoTracking().Where(h => h.OfferId == offer).ToListAsync()))
            .OrderBy(h => h.CreatedAt).ThenBy(h => h.Id).ToList();

    /// <summary><c>assistantStopped</c> and <c>finalMoveLeft</c> as the party's assistant reads them.</summary>
    public static async Task<(bool Stopped, bool FinalMoveLeft)> StopReadAsync(DoorwayParty party, Guid negotiation)
    {
        var read = ByName(await ReadOkAsync(party.Assistant, "get_negotiation", Target(negotiation)));
        return (read["assistantStopped"].Value.GetBoolean(), read["finalMoveLeft"].Value.GetBoolean());
    }
}

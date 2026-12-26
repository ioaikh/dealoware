using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dealoware.Api.Auth;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Events;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.SpeedTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24 (task document 3.1): a suspension and a reinstatement as the operator makes them: through the
/// console's edit (<see cref="ConsoleAsync"/>), or, where the console is not the subject, through the
/// one service both of its callers use (<see cref="SuspendAsync"/>); and the answers of 3.2.
/// </summary>
internal static class SuspensionTestSupport
{
    /// <summary>The reason a test's suspension has, when the reason is not its subject.</summary>
    public const string Reason = "TEST reason: three listings copied from another site.";

    /// <summary>Not ASCII, on two lines: shown to be sent and stored as written.</summary>
    public const string OddReason = "Drei Inserate «kopiert» 🚲\n<b>zweite</b> Zeile & \"Ende\"";

    /// <summary>As the engine writes its answers: the web's names, and no character escaped that JSON does not need escaped.</summary>
    private static readonly JsonSerializerOptions Answer = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The 401 of a suspended person, byte for byte, or without the reason.</summary>
    public static string Body(string? reason = Reason) => Body("This account is suspended.", reason);

    /// <summary>An answer with <c>error</c> and, when there is one, <c>reason</c>: these two, in this order, and nothing else.</summary>
    public static string Body(string error, string? reason)
        => reason is null
            ? JsonSerializer.Serialize(new { error }, Answer)
            : JsonSerializer.Serialize(new { error, reason }, Answer);

    /// <summary>The participant suspended through the service, committed, and its kept checks dropped on this host.</summary>
    public static Task SuspendAsync(WebApplicationFactory<Program> host, string sub, string reason = Reason)
        => ChangeAsync(host, sub, async (service, participant) => await service.SuspendAsync(participant, reason, Now(host), CancellationToken.None));

    /// <summary>The participant's suspension lifted through the service, committed.</summary>
    public static Task ReinstateAsync(WebApplicationFactory<Program> host, string sub, string reason = "Looked into, in order.")
        => ChangeAsync(host, sub, (service, participant) => Task.FromResult(service.Reinstate(participant, reason, Now(host))));

    private static DateTimeOffset Now(WebApplicationFactory<Program> host) => host.Services.GetRequiredService<TimeProvider>().GetUtcNow();

    private static async Task ChangeAsync(
        WebApplicationFactory<Program> host, string sub, Func<ParticipantSuspension, Participant, Task<ParticipantSuspension.Change?>> change)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<ParticipantSuspension>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        // The caller's claim: the participant's row first, as the console's edit takes it.
        await db.Participants.Where(p => p.Sub == sub).ExecuteUpdateAsync(s => s.SetProperty(p => p.Version, p => p.Version));
        var participant = await db.Participants.SingleAsync(p => p.Sub == sub);
        var made = await change(service, participant);
        Assert.NotNull(made);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        host.Services.GetRequiredService<CallerCheck>().DropParticipant(participant.Id);
        service.Committed(participant, made);
    }

    // ---- Through the console ----

    /// <summary>The participant's edit token now.</summary>
    public static async Task<string> ETagAsync(SpeedWebApplicationFactory host, Guid session, Guid id)
    {
        using var read = await AdminSendAsync(host, HttpMethod.Get, $"/admin/api/participants/{id}", session);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        return read.Headers.ETag!.ToString();
    }

    /// <summary>One PATCH of the participant, with the edit token given.</summary>
    public static Task<HttpResponseMessage> PatchAsync(SpeedWebApplicationFactory host, Guid session, Guid id, object body, string? etag)
        => AdminSendAsync(
            host, HttpMethod.Patch, $"/admin/api/participants/{id}", session, JsonSerializer.Serialize(body),
            etag is null ? null : new Dictionary<string, string> { ["If-Match"] = etag });

    /// <summary>The operator's edit of the participant's state in the console, with its reason; OK.</summary>
    public static async Task<JsonElement> ConsoleAsync(SpeedWebApplicationFactory host, Guid id, bool active, string reason = Reason, Guid? session = null)
    {
        var signedIn = session ?? await AdminSessionAsync(host);
        using var response = await PatchAsync(host, signedIn, id, new { isActive = active, reason }, await ETagAsync(host, signedIn, id));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // ---- What is read back ----

    public static Task<Participant> RowAsync(WebApplicationFactory<Program> host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.Participants.AsNoTracking().SingleAsync(p => p.Sub == sub));

    public static Task<List<AdminAuditEntry>> AuditAsync(WebApplicationFactory<Program> host, Guid id)
        => ListingTestHarness.ReadAsync(host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == id).ToListAsync());

    /// <summary>The <c>participant-suspended</c> events about the participant, in order.</summary>
    public static Task<List<EngineEvent>> EventsAsync(WebApplicationFactory<Program> host, string sub)
        => ListingTestHarness.ReadAsync(host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.Type == EngineEvent.ParticipantSuspended && e.ParticipantSub == sub).OrderBy(e => e.Sequence).ToListAsync());

    /// <summary>The names in a snapshot of an audit row, in order.</summary>
    public static string[] FieldsOf(string? snapshot)
        => JsonDocument.Parse(snapshot!).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>One value of a snapshot, as text; null for a stored null.</summary>
    public static string? ValueOf(string? snapshot, string field)
    {
        var value = JsonDocument.Parse(snapshot!).RootElement.GetProperty(field);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => value.GetRawText()
        };
    }

    /// <summary>The deadlocks PostgreSQL has counted in this database, its sessions' own counts sent first.</summary>
    public static async Task<long> DeadlocksAsync(WebApplicationFactory<Program> host)
    {
        // A session sends its counts when it goes idle, at most once a second.
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        return await ListingTestHarness.ReadAsync(host, db => db.Database
            .SqlQueryRaw<long>("SELECT deadlocks AS \"Value\" FROM pg_stat_database WHERE datname = current_database()")
            .SingleAsync());
    }

    // ---- Answers ----

    /// <summary>The 401 whose only cause is the suspension: the body byte for byte, with or without the reason.</summary>
    public static async Task AssertSuspendedAsync(HttpResponseMessage response, string? reason = Reason)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{(int)response.StatusCode}: {text}");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.False(response.Headers.Contains("WWW-Authenticate"));
        Assert.Equal(Body(reason), text);
    }

    public static async Task AssertSuspendedAsync(Task<HttpResponseMessage> sending, string? reason = Reason)
    {
        using var response = await sending;
        await AssertSuspendedAsync(response, reason);
    }

    /// <summary>The empty 401, as before T24: it says nothing of a suspension.</summary>
    public static async Task AssertEmpty401Async(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(string.Empty, text);
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Reports;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24 (task document 3.7, 3.8): a report as a person makes it, and the operator's queue as the
/// console uses it: read, then an action with the read's <c>ETag</c>.
/// </summary>
internal static class ReportTestSupport
{
    /// <summary>A report's text, when the text is not the test's subject.</summary>
    public const string WhyReported = "TEST report: the pictures are of another listing.";

    /// <summary>What the operator writes at a removal, when it is not the test's subject.</summary>
    public const string WhyRemoved = "TEST removal: the listing offers what is not there.";

    // ---- The report ----

    public static Task<HttpResponseMessage> ReportListingAsync(HttpClient client, Guid listing, string reason = WhyReported)
        => client.PostAsJsonAsync("/reports", new { listingId = listing, reason });

    public static Task<HttpResponseMessage> ReportPersonAsync(HttpClient client, string sub, string reason = WhyReported)
        => client.PostAsJsonAsync("/reports", new { participantId = sub, reason });

    /// <summary>A report that is stored: 201, and its ID.</summary>
    public static async Task<Guid> MadeAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"report: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    public static Task<Report> ReportAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Reports.AsNoTracking().SingleAsync(r => r.Id == id));

    public static async Task<string> ReportStatusAsync(WebApplicationFactory<Program> host, Guid id) => (await ReportAsync(host, id)).Status;

    public static Task<List<Report>> ReportsOfAsync(WebApplicationFactory<Program> host, string reporterSub)
        => ReadAsync(host, db => db.Reports.AsNoTracking().Where(r => r.ReporterSub == reporterSub).ToListAsync());

    /// <summary>Rows written straight to the store.</summary>
    public static Task StoreAsync(WebApplicationFactory<Program> host, IEnumerable<object> rows)
        => ReadAsync(host, db =>
        {
            db.AddRange(rows);
            return db.SaveChangesAsync();
        });

    // ---- The queue ----

    /// <summary>
    /// No report in the store: for a test that reads the whole queue. On PostgreSQL the test database is
    /// shared by every class, and the reports of the classes before it are still open there (the tests
    /// run one at a time). SQLite's store is the host's own.
    /// </summary>
    public static Task EmptyQueueAsync(WebApplicationFactory<Program> host)
        => ReadAsync(host, db => db.Reports.ExecuteDeleteAsync());

    public static string PathOf(Guid report, string? action = null)
        => $"{AdminReportEndpoints.BasePath}/{report}{(action is null ? string.Empty : "/" + action)}";

    /// <summary>One page of the queue; <paramref name="query"/> with its question mark.</summary>
    public static async Task<JsonElement> QueueAsync(WebApplicationFactory<Program> host, Guid session, string query = "")
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, AdminReportEndpoints.BasePath + query, session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"queue{query}: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>One report as the operator opens it, with its edit token.</summary>
    public static async Task<(JsonElement Body, string ETag)> OpenAsync(WebApplicationFactory<Program> host, Guid session, Guid report)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, PathOf(report), session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"report: {(int)response.StatusCode} {text}");
        return (JsonDocument.Parse(text).RootElement.Clone(), Assert.Single(response.Headers.GetValues("ETag")));
    }

    /// <summary>One action, with the edit token given (none: null) and, for a removal, its confirm token.</summary>
    public static Task<HttpResponseMessage> ActAsync(
        WebApplicationFactory<Program> host, Guid session, Guid report, string action, object? body, string? etag, string? token = null)
        => AdminSendAsync(
            host, HttpMethod.Post, PathOf(report, action), session,
            body is null ? null : body as string ?? JsonSerializer.Serialize(body), etag,
            token is null ? null : new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = token });

    public static async Task<HttpResponseMessage> DismissAsync(WebApplicationFactory<Program> host, Guid session, Guid report)
        => await ActAsync(host, session, report, "dismiss", null, (await OpenAsync(host, session, report)).ETag);

    public static async Task<HttpResponseMessage> SuspendFromAsync(
        WebApplicationFactory<Program> host, Guid session, Guid report, string sub, string reason = SuspensionTestSupport.Reason)
        => await ActAsync(host, session, report, "suspend", new { reason, participantId = sub }, (await OpenAsync(host, session, report)).ETag);

    /// <summary>A removal as far as its confirm token: what the operator was shown, the token, and the report's edit token.</summary>
    public sealed record Intent(JsonElement Shown, string Token, string ETag);

    public static async Task<Intent> IntentAsync(WebApplicationFactory<Program> host, Guid session, Guid report)
    {
        var (_, etag) = await OpenAsync(host, session, report);
        using var response = await ActAsync(host, session, report, "removal-intent", null, etag);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"intent: {(int)response.StatusCode} {text}");
        Assert.True(response.Headers.CacheControl?.NoStore);
        var shown = JsonDocument.Parse(text).RootElement.Clone();
        return new Intent(shown, shown.GetProperty("confirmToken").GetString()!, etag);
    }

    public static Task<HttpResponseMessage> RemoveFromAsync(
        WebApplicationFactory<Program> host, Guid session, Guid report, Intent intent, string reason = WhyRemoved)
        => ActAsync(host, session, report, "remove", new { reason }, intent.ETag, intent.Token);

    /// <summary>The removal of the reported listing in its two steps; OK, and the report as answered.</summary>
    public static async Task<JsonElement> RemovedFromAsync(WebApplicationFactory<Program> host, Guid session, Guid report, string reason = WhyRemoved)
        => await OkBodyAsync(RemoveFromAsync(host, session, report, await IntentAsync(host, session, report), reason));

    public static async Task<JsonElement> OkBodyAsync(Task<HttpResponseMessage> sending)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // ---- Refusals ----

    /// <summary>The queue's 409: its error, its sentence, and nothing else.</summary>
    public static async Task AssertConflictAsync(Task<HttpResponseMessage> sending, string message, string error = AdminDeny.GenericConflict)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(
            new Dictionary<string, string> { ["error"] = error, ["message"] = message },
            JsonSerializer.Deserialize<Dictionary<string, string>>(text));
    }

    public static async Task AssertStatusAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        using var response = await sending;
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    // ---- The audit log ----

    /// <summary>Every row of the audit log about these records.</summary>
    public static Task<List<AdminAuditEntry>> AuditOfAsync(WebApplicationFactory<Program> host, params Guid[] ids)
        => ReadAsync(host, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId != null && ids.Contains(a.EntityId.Value)).ToListAsync());

    /// <summary>
    /// The one row a report leaves when it is settled: its status and version before and after, as
    /// stored, and neither its text nor who reported.
    /// </summary>
    public static async Task AssertSettledRowAsync(
        WebApplicationFactory<Program> host, AdminAuditEntry row, Guid report, string outcome, Guid? correlationId)
    {
        var stored = await ReportAsync(host, report);
        Assert.Equal((outcome, true), (stored.Status, stored.DecidedAt is not null));
        Assert.Equal(
            (AdminAuditActions.EntityEdit, AdminEditEndpoints.ReportEntityType, report, TestCoreOwner.Email, correlationId),
            (row.Action, row.EntityType, row.EntityId!.Value, row.ActorEmail, row.CorrelationId));
        foreach (var snapshot in new[] { row.BeforeSnapshot, row.AfterSnapshot })
            Assert.Equal(["EntityVersion", "ReportStatus"], SuspensionTestSupport.FieldsOf(snapshot));
        Assert.Equal((Report.Open, outcome), (SuspensionTestSupport.ValueOf(row.BeforeSnapshot, "ReportStatus"), SuspensionTestSupport.ValueOf(row.AfterSnapshot, "ReportStatus")));
        Assert.Equal(
            ($"{stored.Version - 1}", $"{stored.Version}"),
            (SuspensionTestSupport.ValueOf(row.BeforeSnapshot, "EntityVersion"), SuspensionTestSupport.ValueOf(row.AfterSnapshot, "EntityVersion")));
    }

    // ---- A write that lands between the operator's read and the action's transaction ----

    /// <summary>
    /// The same host and store, with <paramref name="before"/> run once, after a console write's checks
    /// and before its transaction begins: another request that landed in between.
    /// </summary>
    public static WebApplicationFactory<Program> WithAdminBeforeWrite(WebApplicationFactory<Program> host, Func<Task> before)
    {
        Func<Task>? once = before;
        var hooked = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new BeforeWriteUnitOfWork(
                new AdminAuditUnitOfWork(sp.GetRequiredService<DealowareDbContext>(), sp.GetRequiredService<IAdminAuditRepository>()),
                () => Interlocked.Exchange(ref once, null)?.Invoke() ?? Task.CompletedTask));
        }));
        hooked.Services.GetRequiredService<FakeAdminClock>().UtcNow = host.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        return hooked;
    }

    private sealed class BeforeWriteUnitOfWork(IAdminAuditUnitOfWork inner, Func<Task> before) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(Func<CancellationToken, Task> mutateAsync, AdminAuditEntry auditEntry, CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public async Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync, IReadOnlyList<AdminAuditEntry> auditEntries, CancellationToken cancellationToken = default)
        {
            await before();
            await inner.ExecutePairedAsync(mutateAsync, auditEntries, cancellationToken);
        }
    }
}

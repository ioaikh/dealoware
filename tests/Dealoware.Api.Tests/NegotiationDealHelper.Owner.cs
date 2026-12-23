using System.Net;
using System.Text.Json;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13b's shared steps: the owner's complete and reopen, the refusals of spec §12 rows 7 and 8,
/// the pause limit's setting in the store, and the moments a race test stops a write at.
/// </summary>
internal static partial class NegotiationDealHelper
{
    /// <summary>Spec §12, row 7.</summary>
    public static string NotCompletable(string status) => $"Only a Reserved listing can be completed. This listing is {status}.";

    /// <summary>Spec §12, row 8.</summary>
    public static string NotReopenable(string status) => $"Only a Reserved listing can be reopened. This listing is {status}.";

    /// <summary>Spec §11.4, §12 row 10.</summary>
    public const string PauseLimitRule = "The pause limit must be a whole number of days from 1 to 90.";

    /// <summary>The owner's complete, <c>POST /artifacts/{id}/complete</c>, no body.</summary>
    public static Task<HttpResponseMessage> CompleteAsync(HttpClient owner, Guid listing)
        => owner.PostAsync($"/artifacts/{listing}/complete", null);

    /// <summary>The owner's reopen, <c>POST /artifacts/{id}/reopen</c>, no body.</summary>
    public static Task<HttpResponseMessage> ReopenAsync(HttpClient owner, Guid listing)
        => owner.PostAsync($"/artifacts/{listing}/reopen", null);

    /// <summary>
    /// A complete or a reopen that answers 200 with the listing in <paramref name="status"/> and
    /// its version in <c>ETag</c>, or the test fails. The answer's body.
    /// </summary>
    public static async Task<JsonElement> OwnerMoveOkAsync(HttpResponseMessage response, string status, uint version)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {text}");
        var body = JsonDocument.Parse(text).RootElement.Clone();
        Assert.Equal(status, body.GetProperty("status").GetString());
        Assert.True(response.Headers.TryGetValues("ETag", out var tags), "No ETag.");
        Assert.Equal(Tag(version), Assert.Single(tags!));
        return body;
    }

    /// <summary>Sets the pause limit's stored value (the row seeded by the migration), as the console would.</summary>
    public static Task SetPauseLimitAsync(WebApplicationFactory<Program> host, string value)
        => ReadAsync(host, db => db.EngineSettings
            .Where(s => s.Key == EngineSetting.PauseLimitKey)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, value)));

    /// <summary>The pause limit's row as the migration seeds it: 7, version 0, never changed.</summary>
    public static Task ResetPauseLimitAsync(WebApplicationFactory<Program> host)
        => ReadAsync(host, db => db.EngineSettings
            .Where(s => s.Id == EngineSetting.PauseLimitId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Value, "7")
                .SetProperty(x => x.Version, 0u)
                .SetProperty(x => x.UpdatedAt, (DateTimeOffset?)null)));

    /// <summary>Moves a Paused negotiation's <c>PausedAt</c> in the store, as time passing would.</summary>
    public static Task SetPausedAtAsync(WebApplicationFactory<Program> host, Guid negotiation, DateTimeOffset? pausedAt)
        => ReadAsync(host, db => db.Negotiations
            .Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.PausedAt, pausedAt)));

    /// <summary>Marks a negotiation soft-deleted in the store, as the operator's delete does.</summary>
    public static Task SoftDeleteNegotiationAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.Negotiations
            .Where(n => n.Id == negotiation)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.DeletedAt, DateTimeOffset.UtcNow)));

    /// <summary>A negotiation's status, version and <c>PausedAt</c> as stored.</summary>
    public static async Task<(NegotiationStatus Status, uint Version, DateTimeOffset? PausedAt)> NegotiationStateAsync(
        WebApplicationFactory<Program> host, Guid negotiation)
    {
        var n = await NegotiationAsync(host, negotiation);
        return (n.Status, n.Version, n.PausedAt);
    }

    /// <summary>The operator's change of a negotiation's status (E7, E8), with its edit token read first.</summary>
    public static async Task<HttpResponseMessage> AdminNegotiationStatusAsync(
        WebApplicationFactory<Program> host, Guid session, Guid negotiation, string status, string? etag = null)
        => await AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/negotiations/{negotiation}", session,
            JsonSerializer.Serialize(new { status }), etag ?? await AdminNegotiationETagAsync(host, session, negotiation));

    /// <summary>The console's edit token of a negotiation, from its detail read.</summary>
    public static async Task<string> AdminNegotiationETagAsync(WebApplicationFactory<Program> host, Guid session, Guid negotiation)
        => await AdminETagOfAsync(host, session, $"/admin/api/negotiations/{negotiation}");

    /// <summary>The console's edit token of a record, from its detail read at <paramref name="path"/>.</summary>
    public static async Task<string> AdminETagOfAsync(WebApplicationFactory<Program> host, Guid session, string path)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Get, path, session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("ETag", out var values), "The admin read has no ETag.");
        return Assert.Single(values!);
    }

    /// <summary>
    /// The same host and store, with the engine's writes of the requests <paramref name="which"/>
    /// picks stopped at two moments: <paramref name="beforeWrite"/> once, before the write's
    /// transaction begins (its pre-checks done); <paramref name="afterWrite"/> once, inside it,
    /// after every statement of the write ran, its rows held, before the save and the commit.
    /// Every other request through the host runs as it would.
    /// </summary>
    public static WebApplicationFactory<Program> WithEngineWriteHooks(
        WebApplicationFactory<Program> host,
        Func<HttpContext, bool> which,
        Func<Task>? beforeWrite = null,
        Func<Task>? afterWrite = null)
        => host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            var before = beforeWrite is null ? null : new OnceOnly(beforeWrite);
            var after = afterWrite is null ? null : new OnceOnly(afterWrite);
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new HookedEngineUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                sp.GetRequiredService<IHttpContextAccessor>(),
                which, before, after));
        }));

    /// <summary>Requests to <c>POST {path ending}</c>: complete, reopen, close.</summary>
    public static Func<HttpContext, bool> PostEndingWith(string ending)
        => context => HttpMethods.IsPost(context.Request.Method)
                      && context.Request.Path.Value!.EndsWith(ending, StringComparison.Ordinal);

    /// <summary>
    /// The same host, with the console's write stopped once inside its transaction, after its
    /// rows are claimed and before anything is saved. The host's admin clock is set to the
    /// store's, so a session seeded through the first host is still valid.
    /// </summary>
    public static WebApplicationFactory<Program> WithAdminAfterClaim(WebApplicationFactory<Program> host, Func<Task> afterClaim)
        => WithAdminAfterClaim(host, _ => afterClaim());

    /// <summary>
    /// As <see cref="WithAdminAfterClaim(WebApplicationFactory{Program}, Func{Task})"/>, with the
    /// write's own context given to <paramref name="afterClaim"/>, so it can read, inside the
    /// write's transaction, what the write has done so far.
    /// </summary>
    public static WebApplicationFactory<Program> WithAdminAfterClaim(WebApplicationFactory<Program> host, Func<DealowareDbContext, Task> afterClaim)
    {
        var hooked = host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var once = new OnceOnly<DealowareDbContext>(afterClaim);
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp =>
            {
                var db = sp.GetRequiredService<DealowareDbContext>();
                return new ClaimHookedAdminUnitOfWork(
                    new AdminAuditUnitOfWork(db, sp.GetRequiredService<IAdminAuditRepository>()),
                    () => once.RunAsync(db));
            });
        }));
        hooked.Services.GetRequiredService<FakeAdminClock>().UtcNow = host.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        return hooked;
    }

    /// <summary>
    /// The same host and store, whose contexts run <paramref name="beforeCommit"/> once, just
    /// before the first commit of a transaction that wrote a negotiation by a statement: the
    /// pause-limit pass's own, run on a context of this host.
    /// </summary>
    public static WebApplicationFactory<Program> WithBeforeCommit(WebApplicationFactory<Program> host, Func<Task> beforeCommit)
        => host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var hook = new BeforeCommitOnce(new OnceOnly(beforeCommit));
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(hook));
        }));

    /// <summary>An action run at most once, however many requests reach it.</summary>
    private sealed class OnceOnly(Func<Task> act)
    {
        private Func<Task>? _act = act;

        public Task RunAsync()
            => Interlocked.Exchange(ref _act, null) is { } run ? run() : Task.CompletedTask;
    }

    /// <summary>An action on one argument, run at most once, however many requests reach it.</summary>
    private sealed class OnceOnly<T>(Func<T, Task> act)
    {
        private Func<T, Task>? _act = act;

        public Task RunAsync(T argument)
            => Interlocked.Exchange(ref _act, null) is { } run ? run(argument) : Task.CompletedTask;
    }

    private sealed class HookedEngineUnitOfWork(
        IEngineUnitOfWork inner,
        IHttpContextAccessor http,
        Func<HttpContext, bool> which,
        OnceOnly? beforeWrite,
        OnceOnly? afterWrite) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(
            Func<CancellationToken, Task<bool>> writeAsync,
            CancellationToken cancellationToken = default)
        {
            var mine = http.HttpContext is { } context && which(context);
            if (!mine)
                return await inner.ExecuteAsync(writeAsync, cancellationToken);

            if (beforeWrite is not null)
                await beforeWrite.RunAsync();

            return await inner.ExecuteAsync(
                async ct =>
                {
                    var write = await writeAsync(ct);
                    if (write && afterWrite is not null)
                        await afterWrite.RunAsync();
                    return write;
                },
                cancellationToken);
        }
    }

    private sealed class ClaimHookedAdminUnitOfWork(IAdminAuditUnitOfWork inner, Func<Task> afterClaim) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            AdminAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            IReadOnlyList<AdminAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
            => inner.ExecutePairedAsync(
                async ct =>
                {
                    await mutateAsync(ct);
                    await afterClaim();
                },
                auditEntries,
                cancellationToken);
    }

    private sealed class BeforeCommitOnce(OnceOnly once) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            System.Data.Common.DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            await once.RunAsync();
            return result;
        }
    }
}

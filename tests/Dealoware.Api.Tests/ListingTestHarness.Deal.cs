using System.Data.Common;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13's shared steps (T13 plan §3, "The harness"): a repeatable listing's create body, and
/// the two moments of the accept a race test stops it at.
/// </summary>
internal static partial class ListingTestHarness
{
    /// <summary>
    /// A create body as <see cref="Body"/> makes it, with <c>"kind": "repeatable"</c>: a listing
    /// that an accept does not reserve (T13 spec §4.4). For the tests whose point is not the
    /// reservation (spec §17.2, rule 2).
    /// </summary>
    public static string RepeatableBody(string name = "Listing item", string intent = "sell")
        => Body(name, intent, "\"kind\": \"repeatable\"");

    /// <summary>
    /// The same host and store, with the accept stopped at two moments (spec §17.2, rule 5):
    /// <paramref name="beforeFirstWrite"/> runs once, when an accept (<c>POST /offers/{id}/accept</c>)
    /// has passed its pre-checks and is about to begin its transaction, before any statement of
    /// it; <paramref name="beforeCommit"/> runs once, just before the commit of the accept's
    /// transaction, with every statement of it run and the contact grants inserted, its rows held.
    /// Either may be null. Every other request through the host runs as it would.
    /// </summary>
    public static WebApplicationFactory<Program> WithAcceptHooks(
        WebApplicationFactory<Program> factory,
        Func<Task>? beforeFirstWrite = null,
        Func<Task>? beforeCommit = null)
        => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            var commit = new BeforeAcceptCommit(beforeCommit);
            services.ConfigureDbContext<DealowareDbContext>(options => options.AddInterceptors(commit));
            services.RemoveAll<IEngineUnitOfWork>();
            services.AddScoped<IEngineUnitOfWork>(sp => new AcceptHookedUnitOfWork(
                new EngineUnitOfWork(sp.GetRequiredService<DealowareDbContext>()),
                sp.GetRequiredService<IHttpContextAccessor>(),
                beforeFirstWrite is null ? null : new Once(beforeFirstWrite)));
        }));

    /// <summary>
    /// Returns once PostgreSQL shows a connection of this database waiting on a lock while it
    /// runs a statement that begins with <paramref name="statementStart"/>: the wait is at that
    /// statement's row (spec §17.2, rule 5: a test that must prove which row). The accept's claim
    /// on the listing row begins <c>UPDATE "Artifacts"</c>.
    /// </summary>
    public static async Task WaitUntilARequestWaitsAtAsync(WebApplicationFactory<Program> host, string statementStart)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var waiting = await ReadAsync(host, db => db.Database
                .SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity "
                    + "WHERE datname = current_database() AND wait_event_type = 'Lock' AND starts_with(query, {0})",
                    statementStart)
                .SingleAsync());
            if (waiting > 0)
                return;
            await Task.Delay(50);
        }

        Assert.Fail($"No writer came to wait on a lock at a statement beginning {statementStart}.");
    }

    /// <summary>The start of the accept's claim on the listing row, as PostgreSQL shows it.</summary>
    public const string ListingRowClaim = "UPDATE \"Artifacts\"";

    /// <summary>Whether a request is the accept: <c>POST /offers/{id}/accept</c>.</summary>
    private static bool IsAccept(HttpContext? context)
        => context is not null
           && HttpMethods.IsPost(context.Request.Method)
           && context.Request.Path.StartsWithSegments("/offers")
           && context.Request.Path.Value!.EndsWith("/accept", StringComparison.Ordinal);

    /// <summary>An action run at most once, however many requests reach it.</summary>
    private sealed class Once(Func<Task> act)
    {
        private Func<Task>? _act = act;

        public Task RunAsync()
            => Interlocked.Exchange(ref _act, null) is { } run ? run() : Task.CompletedTask;
    }

    private sealed class AcceptHookedUnitOfWork(
        IEngineUnitOfWork inner,
        IHttpContextAccessor http,
        Once? beforeFirstWrite) : IEngineUnitOfWork
    {
        public async Task<bool> ExecuteAsync(
            Func<CancellationToken, Task<bool>> writeAsync,
            CancellationToken cancellationToken = default)
        {
            if (beforeFirstWrite is not null && IsAccept(http.HttpContext))
                await beforeFirstWrite.RunAsync();

            return await inner.ExecuteAsync(writeAsync, cancellationToken);
        }
    }

    /// <summary>
    /// Runs once, just before the commit of the first transaction that inserted contact grants:
    /// the accept's, the only writer of them.
    /// </summary>
    private sealed class BeforeAcceptCommit(Func<Task>? act) : DbTransactionInterceptor
    {
        private readonly Once? _once = act is null ? null : new Once(act);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (_once is not null
                && eventData.Context is { } db
                && db.ChangeTracker.Entries<AcceptGrant>().Any())
            {
                await _once.RunAsync();
            }

            return result;
        }
    }
}

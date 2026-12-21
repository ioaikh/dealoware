using Dealoware.Api.Negotiations;
using Dealoware.Domain.Events;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.EventTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17-06 (task document 2.1): the 24-hour warning is written once per end time, also by two
/// passes at once, and not at all when a move claims the negotiation first. In the PostgreSQL
/// job's filter; the single-pass behaviour runs on both databases in
/// <see cref="EventWriteTests"/>.
/// </summary>
[Collection("WebAppTests")]
public class ExpiryWarningPostgresTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public ExpiryWarningPostgresTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [PostgresOnlyFact]
    public async Task T17_06_TwoPassesAtOnce_WriteTheWarningOnce()
    {
        for (var round = 0; round < 5; round++)
        {
            var deal = await DealAsync(_factory);
            await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddHours(2));

            await Task.WhenAll(
                ReadAsync(_factory, db => NegotiationExpiryPass.WarnAsync(db, DateTimeOffset.UtcNow)),
                ReadAsync(_factory, db => NegotiationExpiryPass.WarnAsync(db, DateTimeOffset.UtcNow)),
                ReadAsync(_factory, db => NegotiationExpiryPass.WarnAsync(db, DateTimeOffset.UtcNow)));

            Assert.Single(
                await EventsOfNegotiationAsync(_factory, deal.Negotiation),
                e => e.Type == EngineEvent.NegotiationExpiring);
        }
    }

    [PostgresOnlyFact]
    public async Task T17_06_AMoveThatClaimsTheNegotiationFirst_LeavesNoWarning()
    {
        var deal = await DealAsync(_factory);
        await SetEndsAtAsync(_factory, deal.Negotiation, DateTimeOffset.UtcNow.AddHours(2));

        // A close that holds the row, as a party's close does, until it commits.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        Assert.Equal(1, await db.Negotiations
            .Where(n => n.Id == deal.Negotiation)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.Status, NegotiationStatus.Closed)
                .SetProperty(n => n.Version, n => n.Version + 1)));

        var warning = ReadAsync(_factory, other => NegotiationExpiryPass.WarnAsync(other, DateTimeOffset.UtcNow));
        await WaitUntilARequestWaitsOnARowLockAsync(_factory);
        await transaction.CommitAsync();
        await warning;

        Assert.DoesNotContain(
            await EventsOfNegotiationAsync(_factory, deal.Negotiation),
            e => e.Type == EngineEvent.NegotiationExpiring);
    }
}

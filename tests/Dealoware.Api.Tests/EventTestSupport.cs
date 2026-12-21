using Dealoware.Domain.Events;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T17: reading the events a test wrote. Events are read per listing (its own events and those
/// of its negotiations), so tests that share a database never see each other's.
/// </summary>
internal static class EventTestSupport
{
    /// <summary>What a test compares of an event: everything but its IDs and times.</summary>
    public sealed record Ev(
        string Type,
        Guid? Negotiation,
        Guid? Offer,
        Guid? Listing,
        string? Reason,
        string Actor,
        decimal? Amount = null,
        string? Currency = null,
        Guid? Replaces = null);

    public static Ev Of(EngineEvent e) => new(
        e.Type,
        e.NegotiationId,
        e.OfferId,
        e.ArtifactId,
        e.Reason,
        e.ActorKind == EngineEvent.ActorParticipant ? e.ActorSub! : e.ActorKind,
        e.Amount,
        e.Currency,
        e.ReplacesOfferId);

    /// <summary>The highest event number so far (0 when there is none).</summary>
    public static Task<long> MarkAsync(WebApplicationFactory<Program> host)
        => ReadAsync(host, async db => await db.EngineEvents.MaxAsync(e => (long?)e.Sequence) ?? 0);

    /// <summary>The events of the listing and of its negotiations after <paramref name="mark"/>, in number order.</summary>
    public static Task<List<EngineEvent>> EventsOfListingAsync(WebApplicationFactory<Program> host, Guid listing, long mark = 0)
        => ReadAsync(host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.Sequence > mark
                        && (e.ArtifactId == listing
                            || db.Negotiations.Any(n => n.Id == e.NegotiationId && n.ArtifactId == listing)))
            .OrderBy(e => e.Sequence)
            .ToListAsync());

    /// <summary>The events of one negotiation, in number order.</summary>
    public static Task<List<EngineEvent>> EventsOfNegotiationAsync(WebApplicationFactory<Program> host, Guid negotiation)
        => ReadAsync(host, db => db.EngineEvents.AsNoTracking()
            .Where(e => e.NegotiationId == negotiation)
            .OrderBy(e => e.Sequence)
            .ToListAsync());

    /// <summary>
    /// The events are exactly <paramref name="expected"/>: their types in this order, and the same
    /// events as a whole (several of one type in a row, such as the offers one statement
    /// cancelled, may come in any order among themselves).
    /// </summary>
    public static void AssertEvents(IReadOnlyList<EngineEvent> actual, params Ev[] expected)
    {
        var got = actual.Select(Of).Select(Plain).ToList();
        expected = expected.Select(Plain).ToArray();
        var shown = string.Join("\n", got);
        Assert.True(
            expected.Select(e => e.Type).SequenceEqual(got.Select(e => e.Type)),
            $"Expected types {string.Join(", ", expected.Select(e => e.Type))}; got:\n{shown}");
        Assert.True(
            expected.Order(EvOrder.Instance).SequenceEqual(got.Order(EvOrder.Instance)),
            $"Expected:\n{string.Join("\n", expected)}\nGot:\n{shown}");
    }

    /// <summary>The amount without trailing zeros, so 500 and 500.00 read the same.</summary>
    private static Ev Plain(Ev e) => e with { Amount = e.Amount / 1.0000000000000000000000000000m };

    private sealed class EvOrder : IComparer<Ev>
    {
        public static readonly EvOrder Instance = new();

        public int Compare(Ev? x, Ev? y) => string.CompareOrdinal(x?.ToString(), y?.ToString());
    }
}

using System.Net;
using Dealoware.Domain.Negotiations;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;
using static Dealoware.Api.Tests.PlatformTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T20-20 (task document 2.7), PostgreSQL: the Platform's contact set for a participant, racing a
/// start and an accept by that participant, takes no lock in an order that deadlocks with T18's
/// participant hold; each call ends with its own answer.
/// </summary>
public class VerifiedEmailRulePostgresTests
{
    [PostgresOnlyFact("Needs PostgreSQL's row locks.")]
    public async Task T20_20_AContactSet_RacingAStartAndAnAccept_NeverDeadlocks_EachEndsWithItsOwnAnswer()
    {
        await using var host = new PlatformTestHost();
        var owner = await PlatformPartyAsync(host);
        var buyer = await PlatformPartyAsync(host);

        for (var round = 0; round < 5; round++)
        {
            var side = await SideAsync(owner, buyer, await CreateIdAsync(owner.Client));
            var another = await CreateIdAsync(owner.Client);
            var buyerEmail = NewEmail();
            var ownerEmail = NewEmail();

            var calls = new[]
            {
                SignedAsync(host, HttpMethod.Put, $"/platform/participants/{buyer.Sub}/contact", new { contactEmail = buyerEmail }),
                SignedAsync(host, HttpMethod.Put, $"/platform/participants/{owner.Sub}/contact", new { contactEmail = ownerEmail }),
                NegotiationStartHelper.StartAsync(buyer.Client, another, "buy"),
                AcceptAsync(buyer.Client, side.Offer),
            };
            var answers = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(60));

            var expected = new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.OK };
            for (var i = 0; i < answers.Length; i++)
            {
                var text = await answers[i].Content.ReadAsStringAsync();
                Assert.True(answers[i].StatusCode == expected[i], $"call {i}, round {round}: {(int)answers[i].StatusCode} {text}");
                answers[i].Dispose();
            }

            Assert.Equal(OfferStatus.Accepted, (await OfferAsync(host, side.Offer)).Status);
        }
    }
}

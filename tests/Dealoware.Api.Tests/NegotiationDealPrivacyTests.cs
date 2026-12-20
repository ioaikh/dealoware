using System.Net;
using System.Text.Json;
using Dealoware.Domain.Negotiations;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §12, "What no refusal holds" (T13-37): with marker values in every participant's
/// names and emails, no answer and no refusal of T13 holds them, beyond the counterparty's
/// contact the accept's answer gives as built (spec §4.1), and the same contact on a party's later
/// read of the Agreed negotiation (T14, HLS E4.3); and the refusals of rows 3 to 6 hold
/// no participant ID and no reservation ID. Rows 7 and 8 are T13b's.
/// </summary>
[Collection("WebAppTests")]
public class NegotiationDealPrivacyTests
{
    private readonly IsolatedWebApplicationFactory _factory;

    public NegotiationDealPrivacyTests(IsolatedWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task T13_37_NoAnswerOrRefusalOfT13_HoldsAMarker_AndRows3To6HoldNoParticipantId()
    {
        var marker = $"MarkerT13x{Guid.NewGuid():N}";
        var owner = await MarkedAsync("owner", marker);
        var buyer = await MarkedAsync("buyer", marker);
        var paused = await MarkedAsync("paused", marker);
        var other = await MarkedAsync("other", marker);
        var participants = new[] { owner, buyer, paused, other };
        var markers = participants
            .SelectMany(p => new[] { $"login-{Role(p)}-{marker}", $"contact-{Role(p)}-{marker}" })
            .Append(marker)
            .ToArray();

        var listing = await CreateIdAsync(owner.Client);
        var deal = new Deal(owner, listing, await SideAsync(owner, buyer, listing));
        var pausedSide = await SideAsync(owner, paused, listing);

        var answers = new List<(string Row, string Body)>();
        async Task<string> SendAsync(string row, Task<HttpResponseMessage> sending, HttpStatusCode status)
        {
            using var response = await sending;
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == status, $"{row}: {(int)response.StatusCode}: {text}");
            answers.Add((row, text));
            return text;
        }

        // The accept's answer: the counterparty's contact, as built, and no other marker.
        var accept = await SendAsync("accept", AcceptAsync(buyer.Client, deal.Offer), HttpStatusCode.OK);
        Assert.Contains($"contact-owner-{marker}", accept, StringComparison.OrdinalIgnoreCase);
        foreach (var m in markers.Where(m => m != $"contact-owner-{marker}" && m != marker))
            Assert.DoesNotContain(m, accept, StringComparison.OrdinalIgnoreCase);
        answers.RemoveAt(answers.Count - 1);

        // Row 3, in the Paused negotiation; row 4, in the Agreed one.
        var row3 = await SendAsync("row 3", AcceptAsync(paused.Client, pausedSide.Offer), HttpStatusCode.Conflict);
        await SendAsync("row 3, place", PlaceAsync(paused.Client, pausedSide.Negotiation, 300m), HttpStatusCode.Conflict);
        await SendAsync("row 4", CloseAsync(buyer.Client, deal.Negotiation), HttpStatusCode.Conflict);
        await SendAsync("row 4, owner", PlaceAsync(owner.Client, deal.Negotiation, 300m), HttpStatusCode.Conflict);
        Assert.Contains(JsonEncodedText.Encode(PausedRefusal).ToString(), row3, StringComparison.Ordinal);

        // Row 5: the listing Reserved, seen inside the accept (a Paused negotiation set back to
        // Open in the database, as the reopen of T13b would leave it).
        await SetNegotiationStatusAsync(_factory, pausedSide.Negotiation, NegotiationStatus.Open);
        await SendAsync("row 5", AcceptAsync(paused.Client, pausedSide.Offer), HttpStatusCode.Conflict);

        // Row 6: a single deal on a Held listing.
        var held = await CreateIdAsync(owner.Client);
        var heldSide = await SideAsync(owner, other, held);
        await ReadAsync(_factory, db => db.Artifacts
            .Where(a => a.Id == held)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StoredStatus, Dealoware.Domain.Artifacts.ListingStatus.Held)));
        await SendAsync("row 6", AcceptAsync(other.Client, heldSide.Offer), HttpStatusCode.Conflict);

        // The reads of the new statuses.
        // T14 (E4.3): the owner's read of the Agreed negotiation carries the buyer's contact
        // email, and no other marker. The Paused read and the list stay under the strict check.
        var readAgreed = await SendAsync("read Agreed", owner.Client.GetAsync($"/negotiations/{deal.Negotiation}"), HttpStatusCode.OK);
        Assert.Contains($"contact-buyer-{marker}", readAgreed, StringComparison.OrdinalIgnoreCase);
        foreach (var m in markers.Where(m => m != $"contact-buyer-{marker}" && m != marker))
            Assert.DoesNotContain(m, readAgreed, StringComparison.OrdinalIgnoreCase);
        answers.RemoveAt(answers.Count - 1);
        await SendAsync("read Paused", paused.Client.GetAsync($"/negotiations/{pausedSide.Negotiation}"), HttpStatusCode.OK);
        await SendAsync("list", owner.Client.GetAsync("/negotiations"), HttpStatusCode.OK);

        var reservation = Assert.Single(await ReservationsAsync(_factory, listing));
        Assert.DoesNotContain(reservation.Id.ToString(), readAgreed, StringComparison.OrdinalIgnoreCase);
        foreach (var (row, body) in answers)
        {
            foreach (var m in markers)
                Assert.False(body.Contains(m, StringComparison.OrdinalIgnoreCase), $"{row} holds a marker: {body}");
            Assert.False(body.Contains(reservation.Id.ToString(), StringComparison.OrdinalIgnoreCase), $"{row} holds the reservation's ID: {body}");
            if (!row.StartsWith("row ", StringComparison.Ordinal))
                continue;
            foreach (var p in participants)
            {
                Assert.False(body.Contains(p.Sub, StringComparison.OrdinalIgnoreCase), $"{row} holds a participant ID: {body}");
                Assert.False(body.Contains(p.Sub["participant:".Length..], StringComparison.OrdinalIgnoreCase), $"{row} holds a participant ID: {body}");
            }
        }

        Assert.Equal(8, answers.Count);
    }

    // ---- Support ----

    private readonly Dictionary<string, string> _roles = new(StringComparer.Ordinal);

    private string Role(ListingParty party) => _roles[party.Sub];

    /// <summary>A participant with the marker in its display name and both its emails.</summary>
    private async Task<ListingParty> MarkedAsync(string role, string marker)
    {
        var client = _factory.CreateClient();
        using var response = await PostJsonAsync(
            client, "/auth/register", JsonSerializer.Serialize(new { displayName = $"{role} {marker}" }));
        Assert.True(response.IsSuccessStatusCode, $"register: {(int)response.StatusCode}");
        var registered = await JsonAsync(response);
        var sub = registered.GetProperty("sub").GetString()!;
        var key = registered.GetProperty("apiKey").GetString()!;
        client.DefaultRequestHeaders.Add("Authorization", $"ApiKey {key}");
        await ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s
                .SetProperty(p => p.LoginEmail, $"login-{role}-{marker}@example.test")
                .SetProperty(p => p.ContactEmail, $"contact-{role}-{marker}@example.test")));
        _roles[sub] = role;
        return new ListingParty(client, sub, key);
    }
}

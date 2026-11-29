using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Negotiations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.Api.Tests;

/// <summary>
/// T10c's shared steps: the owner's pause, resume and removal through the
/// real calls, negotiations with an end time, the admin console's delete of
/// a listing, and what may be left open on a removed listing.
/// </summary>
internal static partial class ListingTestHarness
{
    /// <summary>The owner's pause, <c>POST /artifacts/{id}/pause</c>, no body.</summary>
    public static Task<HttpResponseMessage> PauseAsync(HttpClient owner, Guid id)
        => owner.PostAsync($"/artifacts/{id}/pause", null);

    /// <summary>The owner's resume, <c>POST /artifacts/{id}/resume</c>, no body.</summary>
    public static Task<HttpResponseMessage> ResumeAsync(HttpClient owner, Guid id)
        => owner.PostAsync($"/artifacts/{id}/resume", null);

    /// <summary>The owner's removal, <c>DELETE /artifacts/{id}</c>, no body.</summary>
    public static Task<HttpResponseMessage> RemoveAsync(HttpClient owner, Guid id)
        => owner.DeleteAsync($"/artifacts/{id}");

    /// <summary>A pause that answers 200, or the test fails. The answer's body.</summary>
    public static async Task<JsonElement> PauseOkAsync(HttpClient owner, Guid id)
    {
        using var response = await PauseAsync(owner, id);
        return await OkBodyAsync(response, "pause");
    }

    /// <summary>A resume that answers 200, or the test fails. The answer's body.</summary>
    public static async Task<JsonElement> ResumeOkAsync(HttpClient owner, Guid id)
    {
        using var response = await ResumeAsync(owner, id);
        return await OkBodyAsync(response, "resume");
    }

    /// <summary>A removal that answers 204 with no body, or the test fails.</summary>
    public static async Task RemoveOkAsync(HttpClient owner, Guid id)
    {
        using var response = await RemoveAsync(owner, id);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, $"remove: {(int)response.StatusCode} {text}");
        Assert.Equal(string.Empty, text);
    }

    private static async Task<JsonElement> OkBodyAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{what}: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Starts a negotiation that ends at <paramref name="endsAt"/>; 201 or the test fails. Its id.</summary>
    public static async Task<Guid> StartEndingAsync(HttpClient caller, Guid artifactId, string counterpartySub, DateTimeOffset endsAt)
    {
        using var response = await caller.PostAsJsonAsync("/negotiations", new
        {
            artifactId,
            counterpartyParticipantId = counterpartySub,
            callerIntent = "sell",
            counterpartyIntent = "buy",
            endsAt
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"start: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Moves a negotiation's end time in the database, as time passing would; nothing else on it changes.</summary>
    public static Task SetEndsAtAsync(WebApplicationFactory<Program> host, Guid negotiationId, DateTimeOffset endsAt)
        => ReadAsync(host, db => db.Negotiations
            .Where(n => n.Id == negotiationId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.EndsAt, endsAt)));

    public static Task<HttpResponseMessage> CloseAsync(HttpClient party, Guid negotiationId)
        => party.PostAsync($"/negotiations/{negotiationId}/close", null);

    public static Task<Negotiation> NegotiationAsync(WebApplicationFactory<Program> host, Guid id)
        => ReadAsync(host, db => db.Negotiations.AsNoTracking().SingleAsync(n => n.Id == id));

    /// <summary>Every negotiation row on the listing, deleted or not, by id.</summary>
    public static Task<List<Negotiation>> NegotiationsOfListingAsync(WebApplicationFactory<Program> host, Guid artifactId)
        => ReadAsync(host, db => db.Negotiations.AsNoTracking()
            .Where(n => n.ArtifactId == artifactId)
            .OrderBy(n => n.Id)
            .ToListAsync());

    /// <summary>
    /// One negotiation row as stored: every column the end of a negotiation
    /// must leave alone, as one string, and apart from it the three it may
    /// change (status, version, time of last change).
    /// </summary>
    public static (string AsStarted, NegotiationStatus Status, uint Version, DateTimeOffset? UpdatedAt) NegotiationRowOf(Negotiation n)
        => (string.Join(
                '|',
                n.Id.ToString("N"),
                n.ArtifactId.ToString("N"),
                n.PartyAParticipantId,
                n.PartyBParticipantId,
                n.PartyAIntent,
                n.PartyBIntent,
                n.StartsAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                n.EndsAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "(null)",
                n.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
                n.DeletedAt?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "(null)"),
            n.Status,
            n.Version,
            n.UpdatedAt);

    /// <summary>
    /// Spec §6.3 and table 11.5: no Open negotiation and no Open offer is left
    /// on a removed listing.
    /// </summary>
    public static async Task AssertNothingOpenOnTheListingAsync(WebApplicationFactory<Program> host, Guid artifactId)
    {
        Assert.NotNull((await ListingAsync(host, artifactId)).DeletedAt);
        var open = (await NegotiationsOfListingAsync(host, artifactId))
            .Where(n => n.Status == NegotiationStatus.Open && n.DeletedAt == null)
            .Select(n => n.Id)
            .ToList();
        Assert.True(open.Count == 0, "Open negotiations on a removed listing: " + string.Join(", ", open));
        var openOffers = (await OffersOfListingAsync(host, artifactId))
            .Where(o => o.Status == OfferStatus.Open && o.DeletedAt == null)
            .Select(o => o.Id)
            .ToList();
        Assert.True(openOffers.Count == 0, "Open offers on a removed listing: " + string.Join(", ", openOffers));
    }

    /// <summary>The admin console's delete intent of a listing (A7 step 10): its confirm token.</summary>
    public static async Task<string> AdminDeleteIntentAsync(WebApplicationFactory<Program> host, Guid session, Guid artifactId)
    {
        using var response = await AdminSendAsync(host, HttpMethod.Post, $"/admin/api/artifacts/{artifactId}/delete-intent", session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"delete intent: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("confirmToken").GetString()!;
    }

    /// <summary>The admin console's delete of a listing, with the confirm token of its intent.</summary>
    public static Task<HttpResponseMessage> AdminDeleteAsync(
        WebApplicationFactory<Program> host, Guid session, Guid artifactId, string confirmToken)
        => AdminSendAsync(host, HttpMethod.Delete, $"/admin/api/artifacts/{artifactId}", session,
            headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = confirmToken });

    /// <summary>The admin console's delete audit rows of one record.</summary>
    public static Task<int> AdminDeleteAuditCountAsync(WebApplicationFactory<Program> host, Guid entityId)
        => ReadAsync(host, db => db.AdminAuditLog.AsNoTracking()
            .CountAsync(a => a.EntityId == entityId && a.Action == AdminAuditActions.EntityDelete));
}

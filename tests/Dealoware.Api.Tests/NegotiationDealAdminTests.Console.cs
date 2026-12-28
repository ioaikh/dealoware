using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Admin;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.NegotiationDealHelper;

namespace Dealoware.Api.Tests;

/// <summary>
/// T13 spec §11.1, §11.2 and §11.4: the operator's part in T13b. The pause-limit setting (A6),
/// built as the listing limit's (T13-25); the lists' Paused and Agreed, the close of a Paused
/// negotiation, the refusals on Paused and Agreed, the refused cancel of a frozen offer, the soft
/// delete as built, the delete screen's counts and the edit page's actions (T13-32).
/// </summary>
public partial class NegotiationDealAdminTests
{
    private const string GenericDeny = """{"error":"BadRequest"}""";
    private const string PauseLimitPath = AdminEngineSettingsEndpoints.PauseLimitPath;
    private const string PauseLimitHint =
        "How many days a negotiation may stay paused after another negotiation agreed the item, before it is closed. A whole number from 1 to 90.";

    // ---- T13-25: the pause-limit setting -------------------------------------------------------

    [Fact]
    public async Task T13_25_TheRead_Shows7FromTheMigrationsRow_WithItsEditTokenInETag()
    {
        await ResetPauseLimitAsync(_factory);
        var session = await AdminSessionAsync(_factory);

        using var response = await AdminSendAsync(_factory, HttpMethod.Get, PauseLimitPath, session);

        var body = await AdminOkAsync(response);
        Assert.Equal(["id", "key", "value", "updatedAt", "version"], body.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(EngineSetting.PauseLimitId, body.GetProperty("id").GetGuid());
        Assert.Equal("negotiation-pause-limit-days", body.GetProperty("key").GetString());
        Assert.Equal(JsonValueKind.Number, body.GetProperty("value").ValueKind);
        Assert.Equal(7, body.GetProperty("value").GetInt32());
        Assert.Equal(0u, body.GetProperty("version").GetUInt32());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("updatedAt").ValueKind);
        Assert.Matches("^\"0-[0-9a-f]{16}\"$", ETagOf(response));
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task T13_25_AChange_200WithANewETag_OneEntityEditAuditRowOfTypeEngineSetting()
    {
        await ResetPauseLimitAsync(_factory);
        try
        {
            var session = await AdminSessionAsync(_factory);
            var etag = await ReadPauseLimitETagAsync(session);
            var earlier = (await AuditOfAsync(EngineSetting.PauseLimitId)).Select(a => a.Id).ToHashSet();
            var auditBefore = await AuditCountAsync();

            using var response = await PatchPauseLimitAsync("""{"value":14}""", session, etag);

            var body = await AdminOkAsync(response);
            Assert.Equal(14, body.GetProperty("value").GetInt32());
            Assert.Equal(1u, body.GetProperty("version").GetUInt32());
            var newTag = ETagOf(response);
            Assert.Matches("^\"1-[0-9a-f]{16}\"$", newTag);
            Assert.Equal(newTag, await ReadPauseLimitETagAsync(session));
            var row = await PauseLimitRowAsync();
            Assert.Equal(("14", 1u), (row.Value, row.Version));
            Assert.NotNull(row.UpdatedAt);

            Assert.Equal(auditBefore + 1, await AuditCountAsync());
            var audit = Assert.Single((await AuditOfAsync(EngineSetting.PauseLimitId)).Where(a => !earlier.Contains(a.Id)));
            Assert.Equal(AdminAuditActions.EntityEdit, audit.Action);
            Assert.Equal("EngineSetting", audit.EntityType);
            Assert.Equal(TestCoreOwner.Email, audit.ActorEmail);
            AssertSnapshot(audit.BeforeSnapshot, ("EngineSettingValue", "7"), ("EntityVersion", "0"));
            AssertSnapshot(audit.AfterSnapshot, ("EngineSettingValue", "14"), ("EntityVersion", "1"));

            // The listing limit is not touched.
            var listingLimit = await ReadAsync(_factory, db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Id == EngineSetting.ListingLimitId));
            Assert.Equal("100", listingLimit.Value);
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    [Fact]
    public async Task T13_25_WithoutIfMatch428_AStaleChange409_NothingWritten_NoAuditRow()
    {
        await ResetPauseLimitAsync(_factory);
        try
        {
            var session = await AdminSessionAsync(_factory);
            var etag = await ReadPauseLimitETagAsync(session);
            var auditBefore = await AuditCountAsync();

            using (var none = await PatchPauseLimitAsync("""{"value":10}""", session, ifMatch: null))
                Assert.Equal((HttpStatusCode)428, none.StatusCode);
            Assert.Equal(("7", 0u), await PauseLimitValueAsync());
            Assert.Equal(auditBefore, await AuditCountAsync());

            using (var first = await PatchPauseLimitAsync("""{"value":10}""", session, etag))
                await AdminOkAsync(first);
            using (var stale = await PatchPauseLimitAsync("""{"value":11}""", session, etag))
                await AssertAdminConflictAsync(stale);
            Assert.Equal(("10", 1u), await PauseLimitValueAsync());
            Assert.Equal(auditBefore + 1, await AuditCountAsync());
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("91")]
    [InlineData("1.5")]
    [InlineData("\"7\"")]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("true")]
    [InlineData("[7]")]
    public async Task T13_25_AValueThatBreaksTheRule_400WithTheMessage_NothingWritten(string value)
    {
        await ResetPauseLimitAsync(_factory);
        var session = await AdminSessionAsync(_factory);
        var etag = await ReadPauseLimitETagAsync(session);
        var auditBefore = await AuditCountAsync();

        using var response = await PatchPauseLimitAsync($$"""{"value":{{value}}}""", session, etag);

        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("BadRequest", body.GetProperty("error").GetString());
        var only = Assert.Single(body.GetProperty("fields").EnumerateObject());
        Assert.Equal(("value", PauseLimitRule), (only.Name, only.Value.GetString()));
        Assert.Equal(("7", 0u), await PauseLimitValueAsync());
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(90)]
    public async Task T13_25_TheBounds_AreSaved(int days)
    {
        await ResetPauseLimitAsync(_factory);
        try
        {
            var session = await AdminSessionAsync(_factory);
            using var response = await PatchPauseLimitAsync($$"""{"value":{{days}}}""", session, await ReadPauseLimitETagAsync(session));
            Assert.Equal(days, (await AdminOkAsync(response)).GetProperty("value").GetInt32());
            Assert.Equal(days.ToString(System.Globalization.CultureInfo.InvariantCulture), (await PauseLimitRowAsync()).Value);
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    // A missing row and a value that is not a whole number from 1 to 90 give 7; the console shows
    // what the engine uses.
    [Fact]
    public void T13_25_AMissingRowOrABadValue_Gives7()
    {
        foreach (var bad in new string?[] { null, "", "abc", "0", "91", "1.5", " 7", "-3", "7 days" })
            Assert.Equal(7, EngineSetting.PauseLimitDaysFrom(bad));
        Assert.Equal(1, EngineSetting.PauseLimitDaysFrom("1"));
        Assert.Equal(90, EngineSetting.PauseLimitDaysFrom("90"));
        Assert.Equal(("negotiation-pause-limit-days", 7, 1, 90), (EngineSetting.PauseLimitKey, EngineSetting.PauseLimitDefaultDays, EngineSetting.PauseLimitMinDays, EngineSetting.PauseLimitMaxDays));
    }

    [Fact]
    public async Task T13_25_ABadStoredValue_IsReadAs7()
    {
        await SetPauseLimitAsync(_factory, "12abc");
        try
        {
            var session = await AdminSessionAsync(_factory);
            using var response = await AdminSendAsync(_factory, HttpMethod.Get, PauseLimitPath, session);
            Assert.Equal(7, (await AdminOkAsync(response)).GetProperty("value").GetInt32());
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    // Both live: one change holds the row and has not committed; the other, sent with the same
    // token, waits on the row, then finds it changed: 409.
    [PostgresOnlyFact]
    public async Task T13_25_PostgresLive_OneChangeHoldsTheRow_TheOtherWaitsThen409()
    {
        await ResetPauseLimitAsync(_factory);
        try
        {
            var session = await AdminSessionAsync(_factory);
            var etag = await ReadPauseLimitETagAsync(session);
            var auditBefore = await AuditCountAsync();
            Task<HttpResponseMessage>? second = null;
            await using var host = WithAdminAfterClaim(_factory, async () =>
            {
                second = PatchPauseLimitAsync("""{"value":21}""", session, etag);
                await WaitUntilARequestWaitsOnARowLockAsync(_factory);
                Assert.False(second.IsCompleted);
            });

            using (var first = await PatchPauseLimitAsync("""{"value":20}""", session, etag, host))
                await AdminOkAsync(first);

            using (var lost = await second!)
                await AssertAdminConflictAsync(lost);
            Assert.Equal(("20", 1u), await PauseLimitValueAsync());
            Assert.Equal(auditBefore + 1, await AuditCountAsync());
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    // S-E1 shows both rows, each a record of its own in the console's edit pattern, with the read's
    // own token: the listing limit as built (#record), and the pause limit (#record-pause), whose
    // parts' ids end in "-pause", with its hint under its input.
    [Fact]
    public async Task T13_25_S_E1_ShowsBothRows_EachARecordInTheEditPattern()
    {
        await ResetPauseLimitAsync(_factory);
        var session = await AdminSessionAsync(_factory);

        var html = await AdminPageAsync(AdminSignedInPage.EngineSettings, session);
        Assert.Contains("<dt>Listing limit</dt>", html, StringComparison.Ordinal);
        Assert.Contains("<dt>Pause limit</dt>", html, StringComparison.Ordinal);
        Assert.Equal(EngineSetting.ListingLimitId.ToString("D"), Attribute(html, "record", "data-id"));
        // The two records of T10 and T13, since T18 the five speed limits (AdminSpeedSettingsTests),
        // since T20 the Platform's speed limit (PlatformSpeedTests), since T22 the assistant's four
        // settings (AdminAssistantSettingsTests; T22 task document 2.9), since T47 its fifth,
        // "private additions wait" (AdminKnowledgeSettingTests), since T61 the three of the field
        // checks (AdminFieldChecksPageTests; T61 task document 3.3; two went with T23's D1), and since
        // T23 the new photos in 24 hours (AdminSpeedSettingsTests).
        var records = 2 + Dealoware.Domain.Speed.SpeedLimit.Keys.Count + AssistantSetting.Keys.Count + FieldCheckSetting.Keys.Count;
        Assert.Equal(17, records);
        Assert.Equal(records, Regex.Matches(html, "<div class=\"edit\" hidden>").Count);
        Assert.Equal(Enumerable.Repeat("value", records).ToArray(), Regex.Matches(html, "data-key=\"([A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToArray());

        Assert.Equal(EngineSetting.PauseLimitId.ToString("D"), Attribute(html, "record-pause", "data-id"));
        Assert.Equal("-pause", Attribute(html, "record-pause", "data-record-suffix"));
        Assert.Equal(PauseLimitPath, Attribute(html, "record-pause", "data-api"));
        Assert.Equal(await ReadPauseLimitETagAsync(session), WebUtility.HtmlDecode(Attribute(html, "record-pause", "data-etag")));
        Assert.Equal(AdminConsoleCopy.ChangesSaved, Attribute(html, "record-pause", "data-note-saved"));
        Assert.Contains("<div class=\"view\">7 days</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"record-actions-pause\" class=\"record-actions\" hidden><button type=\"button\" id=\"edit-button-pause\" aria-label=\"Edit pause limit\">Edit</button></div>", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"edit-value-pause\">Pause limit</label>", html, StringComparison.Ordinal);
        Assert.Contains($"<p id=\"edit-value-hint-pause\" class=\"hint\">{WebUtility.HtmlEncode(PauseLimitHint)}</p>", html, StringComparison.Ordinal);
        Assert.Contains(
            "<input type=\"text\" id=\"edit-value-pause\" data-key=\"value\" data-number inputmode=\"numeric\" maxlength=\"5\" autocomplete=\"off\" spellcheck=\"false\""
            + " aria-describedby=\"edit-value-hint-pause edit-value-error-pause\" value=\"7\">",
            html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"edit-value-error-pause\" class=\"field-error\"></p>", html, StringComparison.Ordinal);
        Assert.Contains("<form id=\"edit-form-pause\" class=\"edit-form\" autocomplete=\"off\" novalidate>", html, StringComparison.Ordinal);
        Assert.Contains("<dialog id=\"discard-dialog-pause\"", html, StringComparison.Ordinal);

        // Every id once: the two records' parts never share one.
        var ids = Regex.Matches(html, " id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Single(Regex.Matches(html, "/admin/assets/console-edit.js"));
        Assert.DoesNotContain(AdminSignedInPage.EngineSettings + "/pause-limit", html, StringComparison.Ordinal);
        foreach (var banned in new[] { "<style", " style=", " onclick=", " onsubmit=", " onload=", "javascript:" })
            Assert.DoesNotContain(banned, html, StringComparison.OrdinalIgnoreCase);

        // After a change the row shows the new value and the new token.
        using (var saved = await PatchPauseLimitAsync("""{"value":12}""", session, await ReadPauseLimitETagAsync(session)))
            await AdminOkAsync(saved);
        try
        {
            var after = await AdminPageAsync(AdminSignedInPage.EngineSettings, session);
            Assert.Contains("<div class=\"view\">12 days</div>", after, StringComparison.Ordinal);
            Assert.Equal(await ReadPauseLimitETagAsync(session), WebUtility.HtmlDecode(Attribute(after, "record-pause", "data-etag")));
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    // With the pause limit's row missing, S-E1 says the default is in use and offers no change of
    // it; the listing limit's record stays as built.
    [Fact]
    public async Task T13_25_WithThePauseLimitsRowMissing_S_E1_SaysTheDefaultIsInUse_AndOffersNoChangeOfIt()
    {
        await ReadAsync(_factory, db => db.EngineSettings.Where(s => s.Key == EngineSetting.PauseLimitKey).ExecuteDeleteAsync());
        try
        {
            var session = await AdminSessionAsync(_factory);
            var html = await AdminPageAsync(AdminSignedInPage.EngineSettings, session);
            Assert.Contains(
                "<p id=\"pause-limit-missing\" class=\"hint\">No pause limit setting is stored, so the default of 7 days is in use.</p>",
                html, StringComparison.Ordinal);
            Assert.Contains("<dt>Pause limit</dt><dd>7 days</dd>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("id=\"record-pause\"", html, StringComparison.Ordinal);
            Assert.DoesNotContain("edit-button-pause", html, StringComparison.Ordinal);
            Assert.Equal(EngineSetting.ListingLimitId.ToString("D"), Attribute(html, "record", "data-id"));
            using (var get = await AdminSendAsync(_factory, HttpMethod.Get, PauseLimitPath, session))
                Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        }
        finally
        {
            await ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
                "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") VALUES ({0}, {1}, {2}, 0)",
                EngineSetting.PauseLimitId, EngineSetting.PauseLimitKey, "7"));
        }
    }

    [Fact]
    public async Task T13_25_TheAuditViewer_LinksThePauseLimitsEntries_ToS_E1()
    {
        await ResetPauseLimitAsync(_factory);
        try
        {
            var session = await AdminSessionAsync(_factory);
            using (var saved = await PatchPauseLimitAsync("""{"value":9}""", session, await ReadPauseLimitETagAsync(session)))
                await AdminOkAsync(saved);
            var entry = (await AuditOfAsync(EngineSetting.PauseLimitId)).OrderByDescending(a => a.Timestamp).First();

            var page = await AdminPageAsync($"/admin/audit/{entry.Id:D}", session);
            Assert.Contains($"<a class=\"id\" href=\"/admin/settings/engine\">{EngineSetting.PauseLimitId:D}</a>", page, StringComparison.Ordinal);
        }
        finally
        {
            await ResetPauseLimitAsync(_factory);
        }
    }

    // ---- T13-32: the operator and the new statuses ---------------------------------------------

    [Fact]
    public async Task T13_32_TheListFilters_PausedAndAgreed()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        Assert.Equal([other.Negotiation], await ListedAsync(session, deal.Listing, "Paused"));
        Assert.Equal([deal.Negotiation], await ListedAsync(session, deal.Listing, "Agreed"));
        Assert.Empty(await ListedAsync(session, deal.Listing, "Open"));
    }

    [Fact]
    public async Task T13_32_TheOperatorClosesAPausedNegotiation_ItsFrozenOffersCancelled_PausedAtKept_Audited()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var own = await CreatedIdAsync(PlaceAsync(other.Buyer.Client, other.Negotiation, 300m));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await NegotiationAsync(_factory, other.Negotiation);
        var auditBefore = await AuditCountAsync();

        using var close = await AdminNegotiationStatusAsync(_factory, session, other.Negotiation, "Closed");

        Assert.Equal("Closed", (await AdminOkAsync(close)).GetProperty("status").GetString());
        var after = await NegotiationAsync(_factory, other.Negotiation);
        Assert.Equal((NegotiationStatus.Closed, before.Version + 1), (after.Status, after.Version));
        Assert.Equal(before.PausedAt, after.PausedAt);
        Assert.All(new[] { other.Offer, own }, id => Assert.Equal(OfferStatus.Cancelled, OfferAsync(_factory, id).GetAwaiter().GetResult().Status));
        Assert.Equal(auditBefore + 3, await AuditCountAsync());
        var audits = await ReadAsync(_factory, db => db.AdminAuditLog.AsNoTracking()
            .Where(a => a.EntityId == other.Negotiation || a.EntityId == other.Offer || a.EntityId == own)
            .ToListAsync());
        Assert.Equal(3, audits.Count);
        Assert.Single(audits.Select(a => a.CorrelationId).Distinct());
        Assert.NotNull(audits[0].CorrelationId);
        // The deal is not touched.
        Assert.Equal(NegotiationStatus.Agreed, (await NegotiationAsync(_factory, deal.Negotiation)).Status);
    }

    [Fact]
    public async Task T13_32_OnPaused_TheCloseOfALapsedOne_TheExpireAndANewEndTime_AreRefused_NothingChanged()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var lapsedBuyer = await RegisterAsync(_factory, "lapsed");
        var lapsed = await StartEndingAsync(lapsedBuyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-5));
        var before = await SnapshotAsync(_factory, deal.Listing);
        var auditBefore = await AuditCountAsync();

        using (var closeLapsed = await AdminNegotiationStatusAsync(_factory, session, lapsed, "Closed"))
            await AssertGenericDenyAsync(closeLapsed);
        using (var expire = await AdminNegotiationStatusAsync(_factory, session, other.Negotiation, "Expired"))
            await AssertGenericDenyAsync(expire);
        using (var expireLapsed = await AdminNegotiationStatusAsync(_factory, session, lapsed, "Expired"))
            await AssertGenericDenyAsync(expireLapsed);
        using (var endsAt = await AdminEndsAtAsync(session, other.Negotiation, DateTimeOffset.UtcNow.AddDays(30)))
            await AssertGenericDenyAsync(endsAt);

        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T13_32_OnAgreed_EveryStatusAndEveryEndTime_Refused_NothingChanged()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await SnapshotAsync(_factory, deal.Listing);
        var auditBefore = await AuditCountAsync();

        foreach (var status in new[] { "Closed", "Expired", "Open", "Paused", "Agreed" })
        {
            using var refused = await AdminNegotiationStatusAsync(_factory, session, deal.Negotiation, status);
            await AssertGenericDenyAsync(refused);
        }

        using (var endsAt = await AdminEndsAtAsync(session, deal.Negotiation, DateTimeOffset.UtcNow.AddDays(30)))
            await AssertGenericDenyAsync(endsAt);
        using (var noEnd = await AdminEndsAtAsync(session, deal.Negotiation, null))
            await AssertGenericDenyAsync(noEnd);

        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T13_32_TheCancelOfAFrozenOffer_Refused_NothingChanged()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        var before = await SnapshotAsync(_factory, deal.Listing);
        var auditBefore = await AuditCountAsync();

        using var cancel = await AdminCancelOfferAsync(_factory, session, other.Offer);

        await AssertGenericDenyAsync(cancel);
        Assert.Equal(before, await SnapshotAsync(_factory, deal.Listing));
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    // The pause lands between the cancel's read and its transaction: the cancel's claim on the
    // negotiation while Open matches nothing, and it loses with the console's 409.
    // Spec §2: every T13 statement on negotiations skips soft-deleted rows. The cancel's claim on its
    // negotiation is one: a negotiation soft-deleted after the cancel's read (its offer left as it
    // was, as a race leaves it) makes the cancel lose with 409, and nothing is written.
    [Fact]
    public async Task T13_32_AnOfferCancel_WhoseNegotiationIsSoftDeletedAfterItsRead_Loses409_NothingWritten()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var etag = await AdminETagOfAsync(_factory, session, $"/admin/api/offers/{deal.Offer}");
        await using var host = WithAdminBeforeTransaction(() => SoftDeleteNegotiationAsync(_factory, deal.Negotiation));
        var auditBefore = await AuditCountAsync();

        using var cancel = await AdminCancelOfferAsync(host, session, deal.Offer, etag);

        await AssertAdminConflictAsync(cancel);
        var offer = await OfferAsync(_factory, deal.Offer);
        Assert.Equal((OfferStatus.Open, 0u), (offer.Status, offer.Version));
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    [Fact]
    public async Task T13_32_AnOfferCancel_WhoseNegotiationIsPausedAfterItsRead_Loses409_TheOfferStaysFrozen()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var etag = await AdminETagOfAsync(_factory, session, $"/admin/api/offers/{other.Offer}");
        await using var host = WithAdminBeforeTransaction(async () =>
        {
            await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
            Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
        });
        var auditBefore = await AuditCountAsync();

        using var cancel = await AdminCancelOfferAsync(host, session, other.Offer, etag);

        await AssertAdminConflictAsync(cancel);
        var offer = await OfferAsync(_factory, other.Offer);
        Assert.Equal((OfferStatus.Open, 0u), (offer.Status, offer.Version));
        Assert.Equal(auditBefore, await AuditCountAsync());
    }

    // On PostgreSQL, live: the accept holds the negotiation it paused; the cancel, which read it
    // Open, waits on its claim, then loses.
    [PostgresOnlyFact]
    public async Task T13_32_PostgresLive_AnOfferCancelRacingAPause_WaitsThenLoses409()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var etag = await AdminETagOfAsync(_factory, session, $"/admin/api/offers/{other.Offer}");
        Task<HttpResponseMessage>? cancelling = null;
        await using var host = WithAcceptHooks(_factory, beforeCommit: async () =>
        {
            cancelling = AdminCancelOfferAsync(_factory, session, other.Offer, etag);
            await WaitUntilARequestWaitsOnARowLockAsync(_factory);
            Assert.False(cancelling.IsCompleted);
        });
        using var buyer = ClientOf(host, deal.Buyer);

        await OkAsync(AcceptAsync(buyer, deal.Offer));

        using (var cancel = await cancelling!)
            await AssertAdminConflictAsync(cancel);
        var offer = await OfferAsync(_factory, other.Offer);
        Assert.Equal((OfferStatus.Open, 0u), (offer.Status, offer.Version));
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
    }

    // The soft delete of a Paused negotiation, and of a frozen offer, stays as built: moderation,
    // not a party move. Each is marked deleted and keeps its status.
    [Fact]
    public async Task T13_32_TheSoftDeleteOfAFrozenOfferAndOfAPausedNegotiation_AsBuilt()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var third = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        await AdminDeleteAsync(session, "offers", other.Offer);
        var offer = await OfferAsync(_factory, other.Offer);
        Assert.NotNull(offer.DeletedAt);
        Assert.Equal(OfferStatus.Open, offer.Status);

        await AdminDeleteAsync(session, "negotiations", third.Negotiation);
        var negotiation = await NegotiationAsync(_factory, third.Negotiation);
        Assert.NotNull(negotiation.DeletedAt);
        Assert.Equal(NegotiationStatus.Paused, negotiation.Status);
        Assert.Equal(NegotiationStatus.Paused, (await NegotiationAsync(_factory, other.Negotiation)).Status);
    }

    // The delete screen counts a Paused negotiation as live: its own intent says open (isOpen), and
    // a participant's intent counts it among its open ones; an Agreed one is not.
    [Fact]
    public async Task T13_32_TheDeleteScreen_CountsAPausedNegotiationAsLive_AndAnAgreedOneNot()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));

        var paused = await IntentAsync(session, "negotiations", other.Negotiation);
        Assert.Equal("Paused", paused.GetProperty("identity").GetProperty("status").GetString());
        Assert.True(paused.GetProperty("identity").GetProperty("isOpen").GetBoolean());
        Assert.True(paused.GetProperty("identity").GetProperty("isPaused").GetBoolean());

        var agreed = await IntentAsync(session, "negotiations", deal.Negotiation);
        Assert.False(agreed.GetProperty("identity").GetProperty("isOpen").GetBoolean());
        Assert.False(agreed.GetProperty("identity").GetProperty("isPaused").GetBoolean());

        var buyerId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == other.Buyer.Sub).Select(p => p.Id).SingleAsync());
        var participant = await IntentAsync(session, "participants", buyerId);
        Assert.Equal(1, participant.GetProperty("cascade").GetProperty("openNegotiations").GetInt32());
        var dealBuyerId = await ReadAsync(_factory, db => db.Participants.Where(p => p.Sub == deal.Buyer.Sub).Select(p => p.Id).SingleAsync());
        Assert.Equal(0, (await IntentAsync(session, "participants", dealBuyerId)).GetProperty("cascade").GetProperty("openNegotiations").GetInt32());
    }

    // The edit page offers Close on a Paused negotiation that has not lapsed, and nothing else to
    // change; nothing on an Agreed one; no Cancel on a frozen offer. Open stays as built.
    [Fact]
    public async Task T13_32_TheEditPages_CloseOnPaused_NothingOnAgreed_NoCancelOfAFrozenOffer()
    {
        var session = await AdminSessionAsync(_factory);
        var deal = await DealAsync(_factory);
        var other = await AnotherSideAsync(_factory, deal);
        var lapsedBuyer = await RegisterAsync(_factory, "lapsed");
        var lapsed = await StartEndingAsync(lapsedBuyer.Client, deal.Listing, DateTimeOffset.UtcNow.AddDays(1));
        var open = await DealAsync(_factory);

        var openPage = await AdminPageAsync($"/admin/negotiations/{open.Negotiation:D}", session);
        Assert.Contains("id=\"close-button\"", openPage, StringComparison.Ordinal);
        Assert.Contains("id=\"expire-button\"", openPage, StringComparison.Ordinal);
        Assert.Contains("id=\"cancel-offer-button\"", await AdminPageAsync($"/admin/offers/{open.Offer:D}", session), StringComparison.Ordinal);

        await OkAsync(AcceptAsync(deal.Buyer.Client, deal.Offer));
        await SetEndsAtAsync(_factory, lapsed, DateTimeOffset.UtcNow.AddMinutes(-5));

        var pausedPage = await AdminPageAsync($"/admin/negotiations/{other.Negotiation:D}", session);
        Assert.Contains("id=\"close-button\"", pausedPage, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"expire-button\"", pausedPage, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"edit-button\"", pausedPage, StringComparison.Ordinal);

        var lapsedPage = await AdminPageAsync($"/admin/negotiations/{lapsed:D}", session);
        Assert.DoesNotContain("id=\"close-button\"", lapsedPage, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"expire-button\"", lapsedPage, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"edit-button\"", lapsedPage, StringComparison.Ordinal);

        var agreedPage = await AdminPageAsync($"/admin/negotiations/{deal.Negotiation:D}", session);
        foreach (var button in new[] { "close-button", "expire-button", "edit-button" })
            Assert.DoesNotContain($"id=\"{button}\"", agreedPage, StringComparison.Ordinal);

        Assert.DoesNotContain("id=\"cancel-offer-button\"", await AdminPageAsync($"/admin/offers/{other.Offer:D}", session), StringComparison.Ordinal);
    }

    // ---- Support ----

    private async Task<JsonElement> AdminOkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string ETagOf(HttpResponseMessage response)
    {
        Assert.True(response.Headers.TryGetValues("ETag", out var values), "The reply has no ETag.");
        return Assert.Single(values!);
    }

    private async Task<string> ReadPauseLimitETagAsync(Guid session)
    {
        using var response = await AdminSendAsync(_factory, HttpMethod.Get, PauseLimitPath, session);
        await AdminOkAsync(response);
        return ETagOf(response);
    }

    private Task<HttpResponseMessage> PatchPauseLimitAsync(string body, Guid session, string? ifMatch, WebApplicationFactory<Program>? host = null)
        => AdminSendAsync(host ?? _factory, HttpMethod.Patch, PauseLimitPath, session, body, ifMatch);

    private Task<EngineSetting> PauseLimitRowAsync()
        => ReadAsync(_factory, db => db.EngineSettings.AsNoTracking().SingleAsync(s => s.Id == EngineSetting.PauseLimitId));

    private async Task<(string Value, uint Version)> PauseLimitValueAsync()
    {
        var row = await PauseLimitRowAsync();
        return (row.Value, row.Version);
    }

    private Task<List<AdminAuditEntry>> AuditOfAsync(Guid entityId)
        => ReadAsync(_factory, db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId == entityId).ToListAsync());

    private async Task<string> AdminPageAsync(string path, Guid session)
    {
        using var response = await AdminSendAsync(_factory, HttpMethod.Get, path, session);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
        return text;
    }

    private async Task<List<Guid>> ListedAsync(Guid session, Guid listing, string status)
    {
        using var response = await AdminSendAsync(_factory, HttpMethod.Get, $"/admin/api/negotiations?artifactId={listing}&status={status}", session);
        var body = await AdminOkAsync(response);
        return body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
    }

    private async Task<HttpResponseMessage> AdminEndsAtAsync(Guid session, Guid negotiation, DateTimeOffset? endsAt)
        => await AdminSendAsync(_factory, HttpMethod.Patch, $"/admin/api/negotiations/{negotiation}", session,
            JsonSerializer.Serialize(new { endsAt }), await AdminNegotiationETagAsync(_factory, session, negotiation));

    private static async Task<HttpResponseMessage> AdminCancelOfferAsync(
        WebApplicationFactory<Program> host, Guid session, Guid offer, string? etag = null)
        => await AdminSendAsync(host, HttpMethod.Patch, $"/admin/api/offers/{offer}", session,
            JsonSerializer.Serialize(new { status = "Cancelled" }), etag ?? await AdminETagOfAsync(host, session, $"/admin/api/offers/{offer}"));

    private async Task<JsonElement> IntentAsync(Guid session, string type, Guid id)
    {
        using var response = await AdminSendAsync(_factory, HttpMethod.Post, $"/admin/api/{type}/{id}/delete-intent", session);
        return await AdminOkAsync(response);
    }

    private async Task AdminDeleteAsync(Guid session, string type, Guid id)
    {
        var intent = await IntentAsync(session, type, id);
        using var response = await AdminSendAsync(_factory, HttpMethod.Delete, $"/admin/api/{type}/{id}", session,
            headers: new Dictionary<string, string> { [AdminDeleteEndpoints.ConfirmTokenHeader] = intent.GetProperty("confirmToken").GetString()! });
        await AdminOkAsync(response);
    }

    private static async Task AssertGenericDenyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        Assert.Equal(GenericDeny, text);
    }

    private static async Task AssertAdminConflictAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("Conflict", body.GetProperty("error").GetString());
        Assert.Equal(AdminEditCopy.Conflict, body.GetProperty("message").GetString());
    }

    private static void AssertSnapshot(string? snapshot, params (string Field, string? Value)[] expected)
    {
        Assert.NotNull(snapshot);
        var root = JsonDocument.Parse(snapshot).RootElement;
        Assert.Equal(expected.Select(e => e.Field).Order(), root.EnumerateObject().Select(p => p.Name).Order());
        foreach (var (field, value) in expected)
        {
            var actual = root.GetProperty(field);
            Assert.Equal(value, actual.ValueKind == JsonValueKind.String ? actual.GetString() : actual.GetRawText());
        }
    }

    private static string Attribute(string html, string id, string name)
    {
        var element = Regex.Match(html, $"<[a-z]+ id=\"{id}\"[^>]*>");
        Assert.True(element.Success, $"No element #{id}");
        var attribute = Regex.Match(element.Value, $" {name}=\"([^\"]*)\"");
        Assert.True(attribute.Success, $"#{id} has no {name}");
        return attribute.Groups[1].Value;
    }

    /// <summary>The console's write, with <paramref name="beforeTransaction"/> run once after its read and token check, before its transaction.</summary>
    private WebApplicationFactory<Program> WithAdminBeforeTransaction(Func<Task> beforeTransaction)
    {
        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IAdminAuditUnitOfWork>();
            services.AddScoped<IAdminAuditUnitOfWork>(sp => new BeforeTransactionAdminUnitOfWork(
                new AdminAuditUnitOfWork(
                    sp.GetRequiredService<DealowareDbContext>(),
                    sp.GetRequiredService<IAdminAuditRepository>()),
                beforeTransaction));
        }));
        host.Services.GetRequiredService<FakeAdminClock>().UtcNow = _factory.Services.GetRequiredService<FakeAdminClock>().UtcNow;
        return host;
    }

    private sealed class BeforeTransactionAdminUnitOfWork(IAdminAuditUnitOfWork inner, Func<Task> beforeTransaction) : IAdminAuditUnitOfWork
    {
        public Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            AdminAuditEntry auditEntry,
            CancellationToken cancellationToken = default)
            => ExecutePairedAsync(mutateAsync, [auditEntry], cancellationToken);

        public async Task ExecutePairedAsync(
            Func<CancellationToken, Task> mutateAsync,
            IReadOnlyList<AdminAuditEntry> auditEntries,
            CancellationToken cancellationToken = default)
        {
            await beforeTransaction();
            await inner.ExecutePairedAsync(mutateAsync, auditEntries, cancellationToken);
        }
    }
}

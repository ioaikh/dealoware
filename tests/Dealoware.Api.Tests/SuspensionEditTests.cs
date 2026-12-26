using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.SpeedTestSupport;
using static Dealoware.Api.Tests.SuspensionTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T24-01 and T24-02 (A4, task document 3.1, 4.1): the operator suspends and reinstates in the
/// console's participant edit, always with a reason; one save is one change; the change has an audit
/// row of its own that holds the reason whole. The two saves at once run on PostgreSQL (the CI
/// PostgreSQL job runs this class by its name).
/// </summary>
[Collection("WebAppTests")]
public sealed class SuspensionEditTests
{
    [Fact]
    public async Task T24_01_Suspending_AndReinstating_EachNeedAReason_AndEachLimitOfTheReasonHolds()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var session = await AdminSessionAsync(host);

        foreach (var active in new[] { false, true })
        {
            var etag = await ETagAsync(host, session, party.Id);
            var before = await RowAsync(host, party.Sub);

            // No reason, null, empty and blank.
            await AssertFieldAsync(PatchAsync(host, session, party.Id, new { isActive = active }, etag), "reason", AdminEditCopy.ReasonRequired);
            foreach (var none in new[] { null, string.Empty, "  \r\n\t " })
                await AssertFieldAsync(PatchAsync(host, session, party.Id, new { isActive = active, reason = none }, etag), "reason", AdminEditCopy.ReasonRequired);

            // One character too many, and the one character that PostgreSQL does not store.
            await AssertFieldAsync(PatchAsync(host, session, party.Id, new { isActive = active, reason = new string('r', 501) }, etag), "reason", AdminEditCopy.ReasonTooLong);
            await AssertFieldAsync(PatchAsync(host, session, party.Id, new { isActive = active, reason = "a\0b" }, etag), "reason", AdminEditCopy.ReasonHasNul);

            // A reason with no change of the state: alone, with the state it has, and with another field.
            foreach (object body in new object[]
                     {
                         new { reason = "Why" },
                         new { isActive = !active, reason = "Why" },
                         new { displayName = "Another name", reason = "Why" },
                         new { isActive = !active, displayName = "Another name", reason = (string?)null },
                     })
                await AssertFieldAsync(PatchAsync(host, session, party.Id, body, etag), "reason", AdminEditCopy.ReasonWithoutChange);

            // Every refusal wrote nothing.
            var after = await RowAsync(host, party.Sub);
            Assert.Equal((before.IsActive, before.Version, before.DisplayName, before.SuspensionReason, before.SuspendedAt), (after.IsActive, after.Version, after.DisplayName, after.SuspensionReason, after.SuspendedAt));

            // 500 characters after the trim are taken: the state for the next round.
            var body500 = await ConsoleAsync(host, party.Id, active, "\n " + new string('r', 500) + " \n", session);
            Assert.Equal(active, body500.GetProperty("isActive").GetBoolean());
        }
    }

    [Fact]
    public async Task T24_01_TheReasonAndTheTime_AreSetByTheSuspension_AndClearedByTheReinstatement()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var start = await RowAsync(host, party.Sub);
        Assert.True(start.IsActive);
        Assert.Null(start.SuspensionReason);
        Assert.Null(start.SuspendedAt);

        // Trimmed, its line break kept, and nothing in it changed.
        await ConsoleAsync(host, party.Id, active: false, "  " + OddReason + "\n");
        var suspended = await RowAsync(host, party.Sub);
        Assert.False(suspended.IsActive);
        Assert.Equal(OddReason, suspended.SuspensionReason);
        Assert.NotNull(suspended.SuspendedAt);
        Assert.Equal(suspended.UpdatedAt, suspended.SuspendedAt);
        Assert.Equal(start.Version + 1, suspended.Version);

        await ConsoleAsync(host, party.Id, active: true, "Looked into, in order.");
        var reinstated = await RowAsync(host, party.Sub);
        Assert.True(reinstated.IsActive);
        Assert.Null(reinstated.SuspensionReason);
        Assert.Null(reinstated.SuspendedAt);
        Assert.Equal(start.Version + 2, reinstated.Version);
    }

    [Fact]
    public async Task T24_01_OneSaveOfTheNameAndTheState_SavesBoth_OrOnAVersionConflictNeither()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var session = await AdminSessionAsync(host);
        var stale = await ETagAsync(host, session, party.Id);
        var name = (await RowAsync(host, party.Sub)).DisplayName;

        // Another edit in between: the first token no longer matches, and neither change is saved.
        using (var between = await PatchAsync(host, session, party.Id, new { listingLimitOverride = 7 }, stale))
            Assert.Equal(HttpStatusCode.OK, between.StatusCode);
        using (var refused = await PatchAsync(host, session, party.Id, new { displayName = "New name", isActive = false, reason = Reason }, stale))
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var kept = await RowAsync(host, party.Sub);
        Assert.Equal((true, name, null, null, 1u), (kept.IsActive, kept.DisplayName, kept.SuspensionReason, kept.SuspendedAt, kept.Version));
        Assert.Single(await AuditAsync(host, party.Id));
        Assert.Empty(await EventsAsync(host, party.Sub));

        using (var saved = await PatchAsync(host, session, party.Id, new { displayName = "New name", isActive = false, reason = Reason }, await ETagAsync(host, session, party.Id)))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var both = await RowAsync(host, party.Sub);
        Assert.Equal((false, "New name", Reason, 2u), (both.IsActive, both.DisplayName, both.SuspensionReason, both.Version));

        // One row for the change of the state, one for the name, tied to each other.
        var rows = (await AuditAsync(host, party.Id)).Where(a => a.CorrelationId is not null).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows.Select(r => r.CorrelationId).Distinct());
        var state = Assert.Single(rows, r => FieldsOf(r.AfterSnapshot).Contains("ParticipantActive"));
        var other = Assert.Single(rows, r => FieldsOf(r.AfterSnapshot).Contains("DisplayName"));
        Assert.Equal(["EntityVersion", "ParticipantActive", "ParticipantSuspensionReason"], FieldsOf(state.BeforeSnapshot));
        Assert.Equal(["EntityVersion", "ParticipantActive", "ParticipantSuspensionReason"], FieldsOf(state.AfterSnapshot));
        Assert.Equal(["DisplayName", "EntityVersion"], FieldsOf(other.BeforeSnapshot));
        Assert.Equal(["DisplayName", "EntityVersion"], FieldsOf(other.AfterSnapshot));
        Assert.Equal((name, "New name"), (ValueOf(other.BeforeSnapshot, "DisplayName"), ValueOf(other.AfterSnapshot, "DisplayName")));
        Assert.All(rows, r => Assert.Equal(("1", "2"), (ValueOf(r.BeforeSnapshot, "EntityVersion"), ValueOf(r.AfterSnapshot, "EntityVersion"))));
    }

    [Fact]
    public async Task T24_02_EachChange_HasOneAuditRow_WithTheStateAndTheReason_AndTheVersionIsChecked()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var session = await AdminSessionAsync(host);
        var first = await ETagAsync(host, session, party.Id);

        // No token: 428. Nothing written.
        using (var none = await PatchAsync(host, session, party.Id, new { isActive = false, reason = Reason }, etag: null))
            Assert.Equal(HttpStatusCode.PreconditionRequired, none.StatusCode);
        Assert.Empty(await AuditAsync(host, party.Id));

        using (var saved = await PatchAsync(host, session, party.Id, new { isActive = false, reason = Reason }, first))
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var suspended = Assert.Single(await AuditAsync(host, party.Id));
        Assert.Equal((AdminAuditActions.EntityEdit, "Participant", TestCoreOwner.Email, null), (suspended.Action, suspended.EntityType, suspended.ActorEmail, suspended.CorrelationId));
        Assert.Equal(["EntityVersion", "ParticipantActive", "ParticipantSuspensionReason"], FieldsOf(suspended.AfterSnapshot));
        Assert.Equal(("true", null), (ValueOf(suspended.BeforeSnapshot, "ParticipantActive"), ValueOf(suspended.BeforeSnapshot, "ParticipantSuspensionReason")));
        Assert.Equal(("false", Reason), (ValueOf(suspended.AfterSnapshot, "ParticipantActive"), ValueOf(suspended.AfterSnapshot, "ParticipantSuspensionReason")));

        // The first token again: 409, for a second suspension and for a reinstatement. Nothing written.
        foreach (var active in new[] { false, true })
        {
            using var stale = await PatchAsync(host, session, party.Id, new { isActive = active, reason = "Another reason" }, first);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        }

        Assert.Single(await AuditAsync(host, party.Id));
        Assert.Equal(Reason, (await RowAsync(host, party.Sub)).SuspensionReason);

        await ConsoleAsync(host, party.Id, active: true, "Looked into, in order.", session);
        var rows = await AuditAsync(host, party.Id);
        Assert.Equal(2, rows.Count);
        var reinstated = Assert.Single(rows, r => r.Id != suspended.Id);
        Assert.Equal(("false", Reason), (ValueOf(reinstated.BeforeSnapshot, "ParticipantActive"), ValueOf(reinstated.BeforeSnapshot, "ParticipantSuspensionReason")));
        Assert.Equal(("true", "Looked into, in order."), (ValueOf(reinstated.AfterSnapshot, "ParticipantActive"), ValueOf(reinstated.AfterSnapshot, "ParticipantSuspensionReason")));
    }

    /// <summary>
    /// The longest reason there is, no character of it ASCII but its line breaks, saved together with
    /// the longest name: it reads back whole from the page of its audit entry, for a suspension and
    /// for a reinstatement. The name is in the other row, under the rule every other text has: whole
    /// in its room there, and past it (here, no letter of it ASCII) its beginning with its length.
    /// </summary>
    [Fact]
    public async Task T24_02_TheLongestReason_WithTheLongestName_IsReadBackWhole_FromTheAuditPages()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var session = await AdminSessionAsync(host);

        foreach (var (active, letter, name) in new[]
                 {
                     (false, 'ж', string.Concat(Enumerable.Repeat("«名前»", 64))),
                     (true, 'я', string.Concat(Enumerable.Repeat("Name ", 51)) + "!"),
                 })
        {
            var reason = string.Join('\n', Enumerable.Range(0, 5).Select(i => new string((char)(letter - i), i == 4 ? 100 : 99)));
            Assert.Equal((500, 256), (reason.Length, name.Length));
            var seen = (await AuditAsync(host, party.Id)).Select(a => a.Id).ToHashSet();
            using (var saved = await PatchAsync(host, session, party.Id, new { displayName = name, isActive = active, reason }, await ETagAsync(host, session, party.Id)))
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

            var rows = (await AuditAsync(host, party.Id)).Where(a => !seen.Contains(a.Id)).ToList();
            Assert.Equal(2, rows.Count);
            var state = Assert.Single(rows, r => FieldsOf(r.AfterSnapshot).Contains("ParticipantActive"));
            var other = Assert.Single(rows, r => r.Id != state.Id);
            Assert.Equal(reason, ValueOf(state.AfterSnapshot, "ParticipantSuspensionReason"));
            Assert.All(rows, r => Assert.True(r.AfterSnapshot!.Length <= 4096, $"{r.AfterSnapshot!.Length}"));

            Assert.Contains(reason, await AuditPageAsync(host, session, state.Id), StringComparison.Ordinal);
            var page = await AuditPageAsync(host, session, other.Id);
            Assert.DoesNotContain(reason, page, StringComparison.Ordinal);
            var stored = JsonDocument.Parse(other.AfterSnapshot!).RootElement.GetProperty("DisplayName");
            if (active)
            {
                Assert.Equal(name, stored.GetString());
                Assert.Contains(name, page, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(256, stored.GetProperty("length").GetInt32());
                Assert.StartsWith(name[..240], stored.GetProperty("truncated").GetString(), StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// Two saves at once with the same edit token, many times: one is saved and one gets 409, with one
    /// audit row, one version and one event for the pair.
    /// </summary>
    [PostgresOnlyFact]
    public async Task T24_02_TwoSavesAtOnce_GiveOneChange()
    {
        await using var host = new SpeedWebApplicationFactory();
        var party = await RegisterAsync(host);
        var session = await AdminSessionAsync(host);
        var suspensions = 0;
        for (var round = 1; round <= 20; round++)
        {
            var active = round % 2 == 0;
            var etag = await ETagAsync(host, session, party.Id);
            var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
                Task.Run(() => PatchAsync(host, session, party.Id, new { isActive = active, reason = $"Save {round}-{i}" }, etag))));
            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
            foreach (var answer in answers)
                answer.Dispose();

            suspensions += active ? 0 : 1;
            var row = await RowAsync(host, party.Sub);
            Assert.Equal((active, (uint)round), (row.IsActive, row.Version));
            Assert.Equal(round, (await AuditAsync(host, party.Id)).Count);
            Assert.Equal(suspensions, (await EventsAsync(host, party.Sub)).Count);
        }
    }

    // ---- Steps ----

    private static async Task AssertFieldAsync(Task<HttpResponseMessage> sending, string field, string message)
    {
        using var response = await sending;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {text}");
        var only = Assert.Single(JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject());
        Assert.Equal((field, message), (only.Name, only.Value.GetString()));
    }

    /// <summary>The page of one audit entry as a person reads it: its text, decoded.</summary>
    private static async Task<string> AuditPageAsync(SpeedWebApplicationFactory host, Guid session, Guid entry)
    {
        using var page = await AdminSendAsync(host, HttpMethod.Get, $"/admin/audit/{entry:D}", session);
        var html = Encoding.UTF8.GetString(await page.Content.ReadAsByteArrayAsync());
        Assert.True(page.StatusCode == HttpStatusCode.OK, $"{(int)page.StatusCode}: {html}");
        return WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", string.Empty)).ReplaceLineEndings("\n");
    }

    private static string[] FieldsOf(string? snapshot)
        => JsonDocument.Parse(snapshot!).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private static string? ValueOf(string? snapshot, string field)
    {
        var value = JsonDocument.Parse(snapshot!).RootElement.GetProperty(field);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => null,
            _ => value.GetRawText()
        };
    }
}

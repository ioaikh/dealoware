using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Settings;
using Microsoft.EntityFrameworkCore;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-14 (task document 2.5, 3.3): the operator's edit of a listing's name or description. A text
/// that the rules, a list or an end rule refuses is a field's error in the console's own fixed words,
/// which repeat neither the text nor the word, with nothing stored; a text the check is not sure of
/// passes, since a hold waits for the operator; a text sent as it is stored is not checked. Runs on
/// SQLite, and in the PostgreSQL CI job, which runs this class by its name.
/// </summary>
[Collection("WebAppTests")]
public class AdminFieldChecksTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private readonly FieldCheckHost _host;

    public AdminFieldChecksTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    private async Task<(Guid Session, Guid Listing)> ListingAsync(string name = "TEST lamp")
    {
        var owner = await RegisterAsync(_host, "owner");
        return (await AdminSessionAsync(_host), await CreateIdAsync(owner.Client, Body(name)));
    }

    private async Task<HttpResponseMessage> PatchAsync(Guid session, Guid listing, object body)
        => await AdminSendAsync(_host, HttpMethod.Patch, $"/admin/api/artifacts/{listing}", session,
            JsonSerializer.Serialize(body), await AdminETagAsync(_host, session, listing));

    private async Task AssertRefusedAsync(Guid session, Guid listing, object body, params (string Field, string Sentence)[] expected)
    {
        var before = await StoredAsync(listing);
        using (var response = await PatchAsync(session, listing, body))
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
            Assert.Equal(
                expected.Order(),
                JsonDocument.Parse(text).RootElement.GetProperty("fields").EnumerateObject().Select(p => (p.Name, p.Value.GetString()!)).Order());
        }

        Assert.Equal(before, await StoredAsync(listing));
        Assert.Equal(0, await ReadAsync(_host, db => db.AdminAuditLog.CountAsync(a => a.EntityId == listing)));
    }

    private Task<(string Name, string? Description, uint Version, ListingStatus Status)> StoredAsync(Guid listing)
        => ReadAsync(_host, async db =>
        {
            var row = await db.Artifacts.AsNoTracking().Include(a => a.Entities).SingleAsync(a => a.Id == listing);
            var subject = Assert.Single(row.Entities);
            return (subject.Name, subject.Description, row.Version, row.Status);
        });

    [Fact]
    public async Task T61_14_ARefusedText_IsAFieldsError_InFixedWords_NothingStored()
    {
        var (session, listing) = await ListingAsync();
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "zyxw");

        await AssertRefusedAsync(session, listing, new { name = "call 202-555-0143" }, ("name", AdminEditCopy.TextHasContactDetails));
        await AssertRefusedAsync(session, listing, new { description = "see www.example.org" }, ("description", AdminEditCopy.TextHasContactDetails));
        await AssertRefusedAsync(session, listing, new { name = "a zyxw" }, ("name", AdminEditCopy.TextHasRefusedWord));
        await AssertRefusedAsync(
            session, listing, new { name = "me@example.com", description = "me@example.com" },
            ("name", AdminEditCopy.TextHasContactDetails), ("description", AdminEditCopy.TextHasContactDetails));
        // The contact rules come first, and a write they refuse goes no further.
        await AssertRefusedAsync(session, listing, new { name = "a zyxw", description = "me@example.com" }, ("description", AdminEditCopy.TextHasContactDetails));
        Assert.DoesNotContain("zyxw", AdminEditCopy.TextHasRefusedWord, StringComparison.Ordinal);

        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Refuse);
        await AssertRefusedAsync(session, listing, new { description = "A plain text" }, ("description", AdminEditCopy.TextNotAccepted));
    }

    /// <summary>With an end rule of hold the operator's text is stored and nothing is put on hold.</summary>
    [Fact]
    public async Task T61_14_ADoubt_Passes_AndHoldsNothing()
    {
        var (session, listing) = await ListingAsync();
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold);
        await SetChainAsync(_host, FieldKinds.Description, FieldCheckEndRules.Hold);

        using (var response = await PatchAsync(session, listing, new { name = "TEST lamp two", description = "A plain text" }))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var stored = await StoredAsync(listing);
        Assert.Equal(("TEST lamp two", "A plain text", ListingStatus.Active), (stored.Name, stored.Description, stored.Status));
        Assert.Empty(await HoldsAsync(_host, listing));
    }

    /// <summary>A stored text that a later rule would refuse is not read again when another field is edited.</summary>
    [Fact]
    public async Task T61_14_OnlyAChangedText_IsChecked()
    {
        await SetAsync(_host, FieldCheckSetting.ListingContactCheckKey, FieldCheckSetting.Off);
        var (session, listing) = await ListingAsync("write to me@example.com");
        await UnsetAsync(_host, FieldCheckSetting.ListingContactCheckKey);

        using (var response = await PatchAsync(session, listing, new { name = "write to me@example.com", description = "A new text" }))
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.Equal(("write to me@example.com", "A new text"), ((await StoredAsync(listing)).Name, (await StoredAsync(listing)).Description));
    }
}

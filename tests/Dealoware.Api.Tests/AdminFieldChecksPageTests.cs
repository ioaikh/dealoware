using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.FieldCheckTestSupport;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-18 (task document 3.3): what the server writes into the console's pages: screen S-E3 "Field
/// checks" with its chains, word lists and queue, which without JavaScript only reads; the five
/// settings under "Field checks" on S-E1, with what an outside service is sent and to whom; the
/// Status column, the status filter and "Has an open hold" on the listings' list; the status, the
/// hold and the Release button on a listing's page; the audit viewer's record types and links. The
/// menu entry is <c>AdminConsoleShellTests</c>', the way back after sign-in
/// <c>AdminReturnPathTests</c>', and what the browser adds <c>e2e/console/field-checks.spec.ts</c>'.
/// </summary>
[Collection("WebAppTests")]
public class AdminFieldChecksPageTests : IClassFixture<FieldCheckHost>, IAsyncLifetime
{
    private const string PagePath = AdminSignedInPage.FieldChecks;

    private readonly FieldCheckHost _host;

    public AdminFieldChecksPageTests(FieldCheckHost host)
    {
        _host = host;
    }

    public Task InitializeAsync() => ResetAsync(_host);

    public Task DisposeAsync() => ResetAsync(_host);

    // ---- S-E3 ------------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_18_ThePage_ShowsTheSixStartingChains_EmptyLists_TheIntents_AndEveryControlHidden()
    {
        var session = await AdminSessionAsync(_host);

        var html = await PageAsync(PagePath, session);

        Assert.Contains("<title>Field checks · Dealoware admin</title>", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains(">Field checks</h1>", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"{PagePath}\" aria-current=\"page\"", html, StringComparison.Ordinal);

        // A block for each kind, in order, with its steps, its end rule and the API's token.
        using var api = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.BasePath, session);
        var chains = (await JsonOfAsync(api, HttpStatusCode.OK)).GetProperty("chains").EnumerateArray().ToList();
        var blocks = Regex.Matches(html, "<section id=\"(fc-[0-9a-f-]{36})\" class=\"fc-chain\".*?</section>", RegexOptions.Singleline).ToList();
        Assert.Equal(FieldKinds.All.Select(k => AdminFieldChecksPage.RowId(FieldCheckChain.RowIds[k])), blocks.Select(b => b.Groups[1].Value));
        foreach (var (block, chain) in blocks.Select(b => b.Value).Zip(chains))
        {
            var kind = chain.GetProperty("kind").GetString()!;
            Assert.Contains($"data-kind=\"{kind}\" data-etag=\"{WebUtility.HtmlEncode(chain.GetProperty("etag").GetString())}\"", block, StringComparison.Ordinal);
            Assert.Contains($"-heading\">{AdminFieldChecksCopy.KindName(kind)}</h3>", block, StringComparison.Ordinal);
            Assert.Contains("<span class=\"badge\">Starting setup</span>", block, StringComparison.Ordinal);
            Assert.Contains("<ol class=\"fc-steps\"><li>Word lists <span class=\"sub\">allowed: stop; refused: stop; not sure: next step</span></li></ol>", block, StringComparison.Ordinal);
            Assert.Contains("<dd class=\"fc-end-rule\">Allow</dd>", block, StringComparison.Ordinal);
            // No outside service is asked, so the warning about texts not checked is not there.
            Assert.DoesNotContain(AdminFieldChecksCopy.Unchecked, block, StringComparison.Ordinal);
            // The form holds the chain in force: the first step the word lists, the other four none.
            Assert.Equal(5, Regex.Matches(block, "<fieldset class=\"fc-step\">").Count);
            Assert.Single(Regex.Matches(block, "<option value=\"terms\" selected>"));
        }

        foreach (var name in FieldCheckAdapters.Outside)
            Assert.Contains($"id=\"fc-outside-{name}\" data-state=\"no-key\">{AdminFieldChecksCopy.OutsideNoKey}</dd>", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"fc-list-refuse\">No refused entries.</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"fc-list-accept\">No accepted entries.</p>", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"fc-proposals\">No proposed words.</p>", html, StringComparison.Ordinal);
        var intents = Regex.Match(html, "<ul id=\"fc-intents\".*?</ul>", RegexOptions.Singleline).Value;
        Assert.Equal(IntentComplement.GetAllIntents(), Regex.Matches(intents, "<li>([^<]+)</li>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));

        // Without JavaScript the page only reads: every form and every block of buttons starts hidden.
        Assert.Equal(6, Regex.Matches(html, "<div class=\"record-actions fc-actions\" hidden>").Count);
        var forms = Regex.Matches(html, "<form id=\"fc-[^>]+>").Select(m => m.Value).ToList();
        Assert.Equal(7, forms.Count);
        Assert.All(forms, form => Assert.EndsWith(" hidden>", form, StringComparison.Ordinal));
        Assert.Contains("<div id=\"fc-add\" hidden>", html, StringComparison.Ordinal);
        Assert.Contains($"<script src=\"{AdminFieldChecksPage.ScriptPath}\"", html, StringComparison.Ordinal);
        Assert.Contains(LiveRegion("live live-reserved"), html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T61_18_ThePage_ShowsAChangedChain_TheEntries_TheQueue_AndAServiceThatIsOn()
    {
        var session = await AdminSessionAsync(_host);
        await SetChainAsync(_host, FieldKinds.Subject, FieldCheckEndRules.Hold, TermsStep, Step(FieldCheckAdapters.Jev), Step(FieldCheckAdapters.AlwaysDeny, "next", "stop", "stop"));
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "zyxw");
        await AddTermAsync(_host, FieldKinds.Location, FieldTermLists.Accept, "züri west");
        var proposal = await AddProposalAsync(_host, "yxwv");
        await SetAsync(_host, FieldCheckSetting.JevKey, FieldCheckSetting.On);
        await SetAsync(_host, FieldCheckSetting.ModelKey, FieldCheckSetting.On);
        await using var withKey = WithServices(_host, FieldCheckAdapters.Jev);

        var html = WebUtility.HtmlDecode(await PageAsync(PagePath, session, withKey));

        var subject = ChainBlock(html, FieldKinds.Subject);
        Assert.Contains("<span class=\"badge\">Changed by you</span>", subject, StringComparison.Ordinal);
        Assert.Contains(
            "<li>Word lists <span class=\"sub\">allowed: stop; refused: stop; not sure: next step</span></li>"
            + "<li>Jev (TypeSafe AI) <span class=\"sub\">allowed: stop; refused: stop; not sure: next step</span></li>"
            + "<li>Always refuse <span class=\"sub\">allowed: next step; refused: stop; not sure: stop</span></li>",
            subject, StringComparison.Ordinal);
        Assert.Contains("<dd class=\"fc-end-rule\">Hold for you</dd>", subject, StringComparison.Ordinal);
        Assert.Contains("<option value=\"hold\" selected>", subject, StringComparison.Ordinal);
        // The sentence stands where the end rule is allow while a service is on, and only there.
        Assert.DoesNotContain("fc-unchecked", subject, StringComparison.Ordinal);
        foreach (var kind in FieldKinds.All.Where(k => k != FieldKinds.Subject))
            Assert.Contains("<p class=\"hint fc-unchecked\">Texts too long or not checked are accepted.</p>", ChainBlock(html, kind), StringComparison.Ordinal);
        Assert.Contains("id=\"fc-outside-jev\" data-state=\"ready\">On</dd>", html, StringComparison.Ordinal);
        // Its switch says on, but the engine has no key for it: it is not asked.
        Assert.Contains("id=\"fc-outside-model\" data-state=\"no-key\">", html, StringComparison.Ordinal);

        var terms = await ReadAsync(_host, db => db.FieldCheckTerms.AsNoTracking().ToListAsync());
        Assert.Contains($"<tr id=\"fc-{terms.Single(t => t.List == FieldTermLists.Refuse).Id:D}\" class=\"fc-term\"", TableOf(html, "fc-list-refuse"), StringComparison.Ordinal);
        Assert.Contains("<td class=\"fc-word\">zyxw</td><td>Every kind of field</td>", TableOf(html, "fc-list-refuse"), StringComparison.Ordinal);
        Assert.Contains("<td class=\"fc-word\">züri west</td><td>Location</td>", TableOf(html, "fc-list-accept"), StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(html, "<div class=\"row-actions\" hidden><button type=\"button\" class=\"secondary fc-delete\">").Count);

        var queue = TableOf(html, "fc-proposals");
        Assert.Contains($"<tr id=\"fc-{proposal.Id:D}\" class=\"fc-proposal\" data-id=\"{proposal.Id:D}\" data-etag=\"{AdminEditToken.ToHeader(AdminEditToken.For(proposal))}\">", queue, StringComparison.Ordinal);
        Assert.Contains("<td class=\"fc-word\">yxwv</td><td>Description and facts</td><td>Refused</td><td>AI model (Anthropic)</td>", queue, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(queue, "<div class=\"row-actions\" hidden><button type=\"button\" class=\"fc-approve\">Approve"));
        Assert.Contains("id=\"fc-delete-dialog\"", html, StringComparison.Ordinal);
    }

    /// <summary>A stored chain that a hand edit of the database broke: the page says so and shows the one in use.</summary>
    [Fact]
    public async Task T61_18_AChainThatCannotBeRead_IsSaidSo()
    {
        var session = await AdminSessionAsync(_host);
        await SetChainAsync(_host, FieldKinds.Intent, FieldCheckEndRules.Refuse);
        await ReadAsync(_host, db => db.FieldCheckChains.ExecuteUpdateAsync(s => s.SetProperty(c => c.Steps, "broken")));

        var block = ChainBlock(await PageAsync(PagePath, session), FieldKinds.Intent);

        Assert.Contains($"<p class=\"hint fc-unreadable\">{AdminFieldChecksCopy.Unreadable}</p>", block, StringComparison.Ordinal);
        Assert.Contains("<dd class=\"fc-end-rule\">Allow</dd>", block, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T61_18_WithoutTheWrite_ThePageOnlyReads_WithNoScript_AndWithoutTheRead_ItShowsNothingOfTheSetup()
    {
        var session = await AdminSessionAsync(_host);
        await AddTermAsync(_host, FieldKinds.Every, FieldTermLists.Refuse, "zyxw");
        await AddProposalAsync(_host, "yxwv");

        await using (var readOnly = WithPolicy(FieldAction.Write, FieldClass.FieldCheckSetup))
        {
            var html = await PageAsync(PagePath, session, readOnly);
            Assert.Contains("<td class=\"fc-word\">zyxw</td>", html, StringComparison.Ordinal);
            Assert.Contains("<td class=\"fc-word\">yxwv</td>", html, StringComparison.Ordinal);
            foreach (var control in new[] { "data-etag=", "<form id=\"fc-", "fc-actions", "row-actions", "fc-delete", "fc-add", AdminFieldChecksPage.ScriptPath })
                Assert.DoesNotContain(control, html, StringComparison.Ordinal);
            Assert.Contains(LiveRegion("live"), html, StringComparison.Ordinal);
        }

        await using (var none = WithPolicy(FieldAction.Read, FieldClass.FieldCheckSetup))
        {
            var html = await PageAsync(PagePath, session, none);
            Assert.DoesNotContain("fc-root", html, StringComparison.Ordinal);
            Assert.DoesNotContain("zyxw", html, StringComparison.Ordinal);
        }
    }

    // ---- S-E1 ------------------------------------------------------------------------------------------

    [Fact]
    public async Task T61_18_TheEngineSettingsPage_HasTheFiveUnderFieldChecks_WithWhatIsSentAndToWhom()
    {
        var session = await AdminSessionAsync(_host);

        var html = WebUtility.HtmlDecode(await PageAsync(AdminSignedInPage.EngineSettings, session));

        var at = html.IndexOf($"<h2 id=\"{AdminEngineSettingsPage.FieldChecksHeadingId}\">Field checks</h2>", StringComparison.Ordinal);
        Assert.True(at > html.IndexOf("<h2 id=\"assistant-heading\">", StringComparison.Ordinal), "The heading does not come after the assistant's.");
        foreach (var key in FieldCheckSetting.Keys)
        {
            var x = AdminEngineSettingsPage.FieldCheckSuffix(key);
            var about = html.IndexOf($"<p id=\"field-check-about{x}\">{AdminConsoleCopy.FieldCheckSettingAbout(key)}</p>", StringComparison.Ordinal);
            var record = html.IndexOf($"id=\"record{x}\"", StringComparison.Ordinal);
            Assert.True(about > at && record > about, $"{key} is not under the heading, in order, its words first.");
            at = record;
            Assert.Contains($"id=\"field-check-missing{x}\"", html, StringComparison.Ordinal);
            Assert.Contains($"data-api=\"{AdminEngineSettingsEndpoints.FieldCheckPaths[key]}\"", html, StringComparison.Ordinal);
            Assert.Contains($"<dt>{AdminConsoleCopy.FieldCheckSettingName(key)}</dt>", html, StringComparison.Ordinal);
        }

        // What each outside service is sent, and to whom, and what turning the listings' check off also turns off.
        foreach (var (key, company) in new[] { (FieldCheckSetting.JevKey, "TypeSafe AI"), (FieldCheckSetting.ModelKey, "Anthropic") })
        {
            var about = AdminConsoleCopy.FieldCheckSettingAbout(key);
            // T47: public notes too, and an assistant's suggestion for them before its owner has approved it.
            Assert.Contains(
                "The words of a listing, its locations included, the intent of a start and the text of public notes are sent to " + company + ", another company. "
                + "What an assistant suggests for public notes is sent before its owner approves it. ",
                about,
                StringComparison.Ordinal);
            // What stays here is what the engine's own rules find, and no more: he decides on these words.
            Assert.EndsWith(
                "Nothing of the account, no price and no date is sent with them. "
                + "A text in which the engine's own rules find an email address, a link or a phone number is never sent. "
                + "A contact detail written another way, such as a number in words or a handle, can be sent, because finding it is what the service is for.",
                about,
                StringComparison.Ordinal);
        }

        Assert.Contains(
            "Off also turns off the search for hidden contact details by the outside services, in public notes too. "
            + "Public notes themselves can never hold an email address, a link or a phone number, whatever this says.",
            AdminConsoleCopy.FieldCheckSettingAbout(FieldCheckSetting.ListingContactCheckKey),
            StringComparison.Ordinal);

        // The contact checks are on and the services off, with no row; the cap is 1,000.
        foreach (var (key, on) in new[]
                 {
                     (FieldCheckSetting.OfferTermsContactCheckKey, true), (FieldCheckSetting.ListingContactCheckKey, true),
                     (FieldCheckSetting.JevKey, false), (FieldCheckSetting.ModelKey, false)
                 })
        {
            var x = AdminEngineSettingsPage.FieldCheckSuffix(key);
            Assert.Contains($"<div class=\"view\">{(on ? "On" : "Off")}</div>", DetailsOf(html, x), StringComparison.Ordinal);
            Assert.Contains($"id=\"edit-value-{(on ? "on" : "off")}{x}\" name=\"value{x}\" value=\"{(on ? "on" : "off")}\" checked", html, StringComparison.Ordinal);
            Assert.Contains($"the default, {(on ? "on" : "off")}, is in use", html, StringComparison.Ordinal);
        }

        Assert.Contains("<div class=\"view\">1,000</div>", DetailsOf(html, AdminEngineSettingsPage.FieldCheckSuffix(FieldCheckSetting.DailyCallsKey)), StringComparison.Ordinal);

        // Stored, the page shows what is in force and says nothing of a default.
        await SetAsync(_host, FieldCheckSetting.ListingContactCheckKey, FieldCheckSetting.Off);
        html = await PageAsync(AdminSignedInPage.EngineSettings, session);
        var listing = AdminEngineSettingsPage.FieldCheckSuffix(FieldCheckSetting.ListingContactCheckKey);
        Assert.Contains("<div class=\"view\">Off</div>", DetailsOf(html, listing), StringComparison.Ordinal);
        Assert.DoesNotContain($"id=\"field-check-missing{listing}\"", html, StringComparison.Ordinal);
    }

    // ---- The listings ----------------------------------------------------------------------------------

    [Fact]
    public async Task T61_18_TheListingsList_HasTheStatusColumn_TheStatusFilter_AndTheHoldFilter()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var tag = "TESTpage" + Guid.NewGuid().ToString("N")[..12];
        var active = await CreateIdAsync(owner.Client, Body(tag));
        var held = await CreateIdAsync(owner.Client, Body(tag));
        await HoldByEditAsync(_host, owner.Client, held, name: tag);
        var paused = await CreateIdAsync(owner.Client, Body(tag));
        await MoveOkAsync(owner.Client, paused, "pause");
        await HoldByEditAsync(_host, owner.Client, paused, name: tag);

        var html = await PageAsync($"/admin/artifacts?q={tag}", session);

        Assert.Contains("<span class=\"badge badge-active\">Active</span></span>", RowOf(html, active), StringComparison.Ordinal);
        Assert.Contains("<span class=\"badge badge-held\">Held</span></span>", RowOf(html, held), StringComparison.Ordinal);
        // A listing in another status with an open hold says both.
        Assert.Contains("<span class=\"badge badge-paused\">Paused</span><span class=\"badge badge-on-hold\">On hold</span>", RowOf(html, paused), StringComparison.Ordinal);
        Assert.Contains("<input type=\"checkbox\" id=\"onHold\" name=\"onHold\" value=\"true\" data-auto><label for=\"onHold\">Has an open hold</label>", html, StringComparison.Ordinal);

        html = await PageAsync($"/admin/artifacts?q={tag}&onHold=true", session);
        Assert.DoesNotContain($"/admin/artifacts/{active:D}", html, StringComparison.Ordinal);
        Assert.Contains($"/admin/artifacts/{held:D}", html, StringComparison.Ordinal);
        Assert.Contains($"/admin/artifacts/{paused:D}", html, StringComparison.Ordinal);
        Assert.Contains("value=\"true\" checked data-auto><label for=\"onHold\">", html, StringComparison.Ordinal);
        Assert.Contains($"<li class=\"chip\"><span>Hold: Open</span><a href=\"/admin/artifacts?q={tag}\" aria-label=\"Remove Hold filter\"", html, StringComparison.Ordinal);

        html = await PageAsync($"/admin/artifacts?q={tag}&onHold=true&status=Paused", session);
        Assert.DoesNotContain($"/admin/artifacts/{held:D}", html, StringComparison.Ordinal);
        Assert.Contains($"/admin/artifacts/{paused:D}", html, StringComparison.Ordinal);
        Assert.Contains("<li class=\"chip\"><span>Status: Paused</span>", html, StringComparison.Ordinal);

        // The other lists have no such filter, and drop the key from the address.
        // T23e: looked for in the page itself, since the nav's Held listings has the key in its address.
        html = await PageAsync("/admin/negotiations?onHold=true", session);
        Assert.DoesNotContain("onHold", html[html.IndexOf("<main ", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task T61_18_AListingsPage_ShowsItsStatusAndHold_AndOffersReleaseOnlyThen()
    {
        var session = await AdminSessionAsync(_host);
        var owner = await RegisterAsync(_host, "owner");
        var listing = await CreateIdAsync(owner.Client);
        var html = await PageAsync($"/admin/artifacts/{listing:D}", session);
        Assert.Contains("<dt>Status</dt><dd><span class=\"badges\"><span class=\"badge badge-active\">Active</span></span></dd>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<dt>Hold</dt>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("release-button", html, StringComparison.Ordinal);

        await HoldByEditAsync(_host, owner.Client, listing);
        html = await PageAsync($"/admin/artifacts/{listing:D}", session);
        Assert.Contains("<span class=\"badge badge-held\">Held</span>", html, StringComparison.Ordinal);
        Assert.Contains("<dt>Hold</dt><dd><span id=\"hold-why\">Field check, Location: the text is on no list</span> <span class=\"sub\">since <time class=\"ts\"", html, StringComparison.Ordinal);
        Assert.Contains($"<div id=\"record-actions\" class=\"record-actions\" hidden>", html, StringComparison.Ordinal);
        AssertRelease(html, "Active", AdminConsoleCopy.ReleaseHeldBody);
        Assert.Contains("data-note-released=\"Listing released.\"", html, StringComparison.Ordinal);

        // Held with no hold row, which no route makes: it can be released all the same.
        await ReadAsync(_host, db => db.ListingHolds.Where(h => h.ArtifactId == listing).ExecuteDeleteAsync());
        html = await PageAsync($"/admin/artifacts/{listing:D}", session);
        Assert.DoesNotContain("<dt>Hold</dt>", html, StringComparison.Ordinal);
        AssertRelease(html, "Active", AdminConsoleCopy.ReleaseHeldBody);

        await ReleaseOkAsync(_host, listing);
        Assert.DoesNotContain("release-button", await PageAsync($"/admin/artifacts/{listing:D}", session), StringComparison.Ordinal);

        // Paused with an open hold: it keeps its status.
        await MoveOkAsync(owner.Client, listing, "pause");
        await HoldByEditAsync(_host, owner.Client, listing);
        html = await PageAsync($"/admin/artifacts/{listing:D}", session);
        Assert.Contains("<span class=\"badge badge-paused\">Paused</span><span class=\"badge badge-on-hold\">On hold</span>", html, StringComparison.Ordinal);
        AssertRelease(html, "Paused", AdminConsoleCopy.ReleaseKeepsStatusBody("Paused"));

        await using var noWrite = WithPolicy(FieldAction.Write, FieldClass.ListingHold);
        Assert.DoesNotContain("release-button", await PageAsync($"/admin/artifacts/{listing:D}", session, noWrite), StringComparison.Ordinal);
    }

    /// <summary>The button's words and what its script sends: a POST to the release, and the status it then expects.</summary>
    private static void AssertRelease(string html, string status, string body)
        => Assert.Contains(
            $"<button type=\"button\" id=\"release-button\" class=\"secondary record-action\" data-status=\"{status}\" data-post=\"/release\""
            + $" data-title=\"Release this listing?\" data-body=\"{WebUtility.HtmlEncode(body)}\" data-confirm=\"Release listing\" data-cancel=\"Keep on hold\"",
            html, StringComparison.Ordinal);

    /// <summary>Every reason code a hold can have is said in words, and an unknown one (T23's) as it is.</summary>
    [Fact]
    public void T61_18_EveryReasonOfAHold_IsSaidInWords()
    {
        foreach (var code in FieldCheckReasons.All.Except(
                     [FieldCheckReasons.AcceptedWord, FieldCheckReasons.Fits, FieldCheckReasons.Always, FieldCheckReasons.RefusedWord, FieldCheckReasons.WrongKind]))
        {
            var why = AdminConsoleCopy.HoldWhy(ListingHold.SourceFieldCheck, FieldKinds.Subject, code);
            Assert.StartsWith("Field check, Name: ", why, StringComparison.Ordinal);
            Assert.DoesNotContain(code, why, StringComparison.Ordinal);
        }

        // This code says that the call was full, which a short text meets too: never that the text is long.
        Assert.Equal(
            "Field check, Description and facts: the text did not fit in the call to the outside service",
            AdminConsoleCopy.HoldWhy(ListingHold.SourceFieldCheck, FieldKinds.Description, FieldCheckReasons.OverLimit));

        Assert.Equal("another, photo: other", AdminConsoleCopy.HoldWhy("another", "photo", "other"));
    }

    // ---- The audit viewer ------------------------------------------------------------------------------

    [Fact]
    public async Task T61_18_TheAuditViewer_OffersTheThreeRecordTypes_AndLinksThemToTheirRowOnThePage()
    {
        var session = await AdminSessionAsync(_host);
        var chain = FieldCheckChain.RowIds[FieldKinds.Property];
        using (var api = await AdminSendAsync(_host, HttpMethod.Get, AdminFieldChecksEndpoints.BasePath, session))
        {
            var etag = (await JsonOfAsync(api, HttpStatusCode.OK)).GetProperty("chains").EnumerateArray()
                .Single(c => c.GetProperty("kind").GetString() == FieldKinds.Property).GetProperty("etag").GetString();
            using var put = await AdminSendAsync(_host, HttpMethod.Put, $"{AdminFieldChecksEndpoints.ChainsPath}/property", session,
                JsonSerializer.Serialize(new { steps = new[] { TermsStep }, endRule = "hold" }), etag);
            await JsonOfAsync(put, HttpStatusCode.OK);
        }

        Guid entry;
        using (var add = await AdminSendAsync(_host, HttpMethod.Post, AdminFieldChecksEndpoints.TermsPath, session, """{"kind":"all","list":"refuse","term":"zyxw"}"""))
            entry = (await JsonOfAsync(add, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var proposal = await AddProposalAsync(_host, "yxwv");
        using (var reject = await AdminSendAsync(_host, HttpMethod.Post, $"{AdminFieldChecksEndpoints.ProposalsPath}/{proposal.Id:D}/reject", session,
                   ifMatch: AdminEditToken.ToHeader(AdminEditToken.For(proposal))))
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        foreach (var (type, id, linked) in new[] { ("FieldCheckChain", chain, true), ("FieldCheckTerm", entry, true), ("FieldTermProposal", proposal.Id, false) })
        {
            var html = await PageAsync($"/admin/audit?entityType={type}&limit=200", session);
            Assert.Contains($"<option value=\"{type}\" selected>{type}</option>", html, StringComparison.Ordinal);
            Assert.Contains(id.ToString("D"), html, StringComparison.Ordinal);
            // A decided word is no longer on the page, so its entries name it without a link.
            Assert.Equal(linked, html.Contains($"<a class=\"id\" href=\"{PagePath}#{AdminFieldChecksPage.RowId(id)}\">{id:D}</a>", StringComparison.Ordinal));
        }

        // Nor is a deleted entry.
        using (var delete = await AdminSendAsync(_host, HttpMethod.Delete, $"{AdminFieldChecksEndpoints.TermsPath}/{entry:D}", session))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.DoesNotContain($"href=\"{PagePath}#{AdminFieldChecksPage.RowId(entry)}\"", await PageAsync("/admin/audit?entityType=FieldCheckTerm&limit=200", session), StringComparison.Ordinal);
    }

    // ---- The scripts, read as text ---------------------------------------------------------------------

    [Fact]
    public void T61_18_TheFieldChecksScript_KeepsToTheHouseRules()
    {
        var script = Script("console-field-checks.js");
        foreach (var banned in new[]
                 {
                     "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "localStorage", "sessionStorage",
                     "indexedDB", "document.cookie", "mode:", "eval(", "new Function", "setInterval", "XMLHttpRequest",
                     ".submit()", "confirm(", "alert(", "prompt(", "beforeunload"
                 })
        {
            Assert.DoesNotContain(banned, script, StringComparison.Ordinal);
        }

        // One place sends: with the anti-forgery token, the row's token in If-Match, following no redirect.
        Assert.Single(Regex.Matches(script, @"fetch\("));
        Assert.Contains("\"X-CSRF-TOKEN\": csrfToken()", script, StringComparison.Ordinal);
        Assert.Contains("headers[\"If-Match\"] = etag;", script, StringComparison.Ordinal);
        Assert.Contains("redirect: \"error\"", script, StringComparison.Ordinal);
        Assert.Contains("var SESSION_ENDED = \"" + AdminSignInPages.SessionEndedLocation + "\";", script, StringComparison.Ordinal);

        // Every word it shows comes from the page, and the page sends none it does not show.
        var used = Regex.Matches(script, @"copy\.([A-Za-z]+)").Select(m => m.Groups[1].Value)
            .Concat(Regex.Match(script, "var NOTES = \\[([^\\]]+)\\]").Groups[1].Value.Split(',').Select(n => n.Trim(' ', '"')))
            .Distinct().Order();
        Assert.Equal(AdminFieldChecksPage.Copy().Keys.Order(), used);
    }

    /// <summary>The Release goes through the record pages' one send, as a POST with the record's token and no body.</summary>
    [Fact]
    public void T61_18_TheEditScript_SendsTheReleaseThroughItsOnePlace()
    {
        var script = Script("console-edit.js");
        Assert.Contains("(asked.post ? send(\"POST\", api + asked.post) : patch(asked.body))", script, StringComparison.Ordinal);
        Assert.Contains("var headers = { \"X-CSRF-TOKEN\": csrfToken(), \"If-Match\": etag };", script, StringComparison.Ordinal);
        Assert.Contains("\"released\"", script, StringComparison.Ordinal);
    }

    private static string Script(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dealoware.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir.FullName, "src", "Dealoware.Api", AdminSignedInPage.AssetFolder, name)).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    // ---- harness ---------------------------------------------------------------------------------------

    private WebApplicationFactory<Program> WithPolicy(FieldAction denied, FieldClass fieldClass)
        => _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), denied, fieldClass));
        }));

    private async Task<string> PageAsync(string path, Guid session, WebApplicationFactory<Program>? host = null)
    {
        using var response = await AdminSendAsync(host ?? _host, HttpMethod.Get, path, session);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {path}");
        return await response.Content.ReadAsStringAsync();
    }

    private static string ChainBlock(string html, string kind)
        => Cut(html, $"<section id=\"{AdminFieldChecksPage.RowId(FieldCheckChain.RowIds[kind])}\"", "</section>");

    private static string TableOf(string html, string id) => Cut(html, $"<table id=\"{id}\"", "</table>");

    private static string DetailsOf(string html, string suffix) => Cut(html, $"<dl id=\"details{suffix}\"", "</dl>");

    private static string RowOf(string html, Guid id)
        => Assert.Single(Regex.Matches(html, "<tr[ >].*?</tr>", RegexOptions.Singleline), m => m.Value.Contains($"/admin/artifacts/{id:D}", StringComparison.Ordinal)).Value;

    private static string Cut(string html, string from, string to)
    {
        var start = html.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"No {from} on the page.");
        return html[start..html.IndexOf(to, start, StringComparison.Ordinal)];
    }

    private static string LiveRegion(string classes)
        => $"<p id=\"{AdminSignedInPage.LiveRegionId}\" class=\"{classes}\" role=\"status\" aria-live=\"polite\"></p>";
}

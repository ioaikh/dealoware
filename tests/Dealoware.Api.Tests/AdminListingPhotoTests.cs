using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dealoware.Api.Admin;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Photos;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Dealoware.Api.Tests.ListingTestHarness;
using static Dealoware.Api.Tests.PhotoTestSupport;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23-55, and T23-54 for the pictures (A2, task document 3.10): the photos on a listing's own page,
/// on hold or not; the small picture through the engine; and the operator's removal of one photo. That
/// no visitor, participant or bad session reaches either route is AdminRouteDenialTests', which knows
/// them by the route table. Runs on both databases; in CI's PostgreSQL list by name.
/// </summary>
[Collection("WebAppTests")]
public sealed class AdminListingPhotoTests(PhotoHost host) : IClassFixture<PhotoHost>
{
    private static string PathOf(Guid photo) => $"{AdminListingPhotoEndpoints.BasePath}/{photo}";

    private static Task<HttpResponseMessage> RemoveAsync(Guid session, Guid photo, WebApplicationFactory<Program> on, string query = "")
        => AdminSendAsync(on, HttpMethod.Post, PathOf(photo) + "/remove" + query, session);

    private async Task<string> PageAsync(Guid session, Guid listing, string query = "", WebApplicationFactory<Program>? on = null)
    {
        using var response = await AdminSendAsync(on ?? host, HttpMethod.Get, $"/admin/artifacts/{listing:D}{query}", session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // The console's pages load no image from anywhere, a listing's photos included.
        Assert.DoesNotContain("img-src", string.Join(' ', response.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>The photos the page names, in their order, each with its name.</summary>
    private static (Guid Photo, string Name)[] PhotosOn(string html)
        => Regex.Matches(html, "<li class=\"photo\" data-src=\"/admin/api/photos/([0-9a-f-]{36})\"><canvas role=\"img\" aria-label=\"([^\"]+)\" hidden></canvas>")
            .Select(m => (Guid.Parse(m.Groups[1].Value), m.Groups[2].Value)).ToArray();

    private Task<List<AdminAuditEntry>> AuditAsync(params Guid[] ids)
        => host.ReadAsync(db => db.AdminAuditLog.AsNoTracking().Where(a => a.EntityId != null && ids.Contains(a.EntityId.Value)).ToListAsync());

    private WebApplicationFactory<Program> Without(FieldAction action)
        => host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IFieldPolicy>();
            services.AddSingleton<IFieldPolicy>(new DenyingPolicy(new FieldPolicy(), action, FieldClass.ListingPhoto));
        }));

    // ---- T23-55: the removal ----------------------------------------------------------------------------------

    /// <summary>A listing in search with an offer on it, and one on hold: the operator's removal is the same for both.</summary>
    [Theory]
    [InlineData(ListingStatus.Active)]
    [InlineData(ListingStatus.Held)]
    public async Task T23_55_TheOperatorRemovesOnePhoto_GoneForEverybody_TheNextIsTheCover_AndTheListingAndItsOffersStay(ListingStatus status)
    {
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await RegisterAsync(host, "owner");
        var other = await RegisterAsync(host, "other");
        var listing = await CreateIdAsync(owner.Client, Body("TESTphotos kept out of the log"));
        var (first, second) = (await AddAsync(host, owner.Client, listing), await AddAsync(host, owner.Client, listing, Picture(300, 400)));
        var offer = await CreatedIdAsync(PlaceAsync(other.Client, await StartIdAsync(other.Client, listing), 10m));
        if (status != ListingStatus.Active)
            await SetStatusAsync(host, listing, status);
        var before = await ListingAsync(host, listing);
        var events = await host.ReadAsync(db => db.EngineEvents.CountAsync());
        Assert.Equal([(first, "Photo 1 of 2, the cover"), (second, "Photo 2 of 2")], PhotosOn(await PageAsync(session, listing)));

        using (var removed = await RemoveAsync(session, first, host))
            Assert.Equal((HttpStatusCode.NoContent, true), (removed.StatusCode, removed.Headers.CacheControl?.NoStore));

        // Gone from the owner's answers, the other's, the console's page and the picture's address, all at once.
        var left = Assert.Single(await ListAsync(owner.Client, listing));
        Assert.Equal((second, true), (left.GetProperty("photoId").GetGuid(), left.GetProperty("cover").GetBoolean()));
        if (status == ListingStatus.Active)
            Assert.Equal([second], await ListedAsync(other.Client, listing));
        Assert.Equal([(second, "Photo 1 of 1, the cover")], PhotosOn(await PageAsync(session, listing)));
        using (var gone = await AdminSendAsync(host, HttpMethod.Get, PathOf(first), session))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        // The listing keeps its status, its versions and its offer; nobody is told.
        var after = await ListingAsync(host, listing);
        Assert.Equal((status, before.Version, before.UpdatedAt), (after.Status, after.Version, after.UpdatedAt));
        Assert.Equal(OfferStatus.Open, await host.ReadAsync(db => db.Offers.Where(o => o.Id == offer).Select(o => o.Status).SingleAsync()));
        Assert.Equal(events, await host.ReadAsync(db => db.EngineEvents.CountAsync()));

        // The row is marked, and moved as every write of it does; one audit row names the listing and holds none of its text.
        var row = await RowAsync(host, first);
        Assert.NotNull(row.DeletedAt);
        Assert.Equal((row.DeletedAt!.Value, 2u), (row.UpdatedAt, row.Version));
        var audit = Assert.Single(await AuditAsync(first, listing));
        Assert.Equal(
            (AdminAuditActions.EntityDelete, AdminListingPhotoEndpoints.AuditEntityType, (Guid?)first, TestCoreOwner.Email),
            (audit.Action, audit.EntityType, audit.EntityId, audit.ActorEmail));
        foreach (var (snapshot, version, deleted) in new[] { (audit.BeforeSnapshot!, 1, false), (audit.AfterSnapshot!, 2, true) })
        {
            var said = JsonDocument.Parse(snapshot).RootElement;
            var photo = said.GetProperty("ListingPhoto");
            Assert.Equal(
                (version, listing, deleted),
                (said.GetProperty("EntityVersion").GetInt32(), photo.GetProperty("listing").GetGuid(), photo.GetProperty("deletedAt").ValueKind == JsonValueKind.String));
            Assert.DoesNotContain("TESTphotos", snapshot, StringComparison.Ordinal);
        }

        // Again: 204, and nothing moves or is written. So too for one its owner deleted.
        using (var again = await RemoveAsync(session, first, host))
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(row.Version, (await RowAsync(host, first)).Version);
        Assert.Single(await AuditAsync(first));
        using (var byOwner = await DeleteAsync(owner.Client, listing, second))
            Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
        using (var late = await RemoveAsync(session, second, host))
            Assert.Equal(HttpStatusCode.NoContent, late.StatusCode);
        Assert.Empty(await AuditAsync(second));
        Assert.Contains("<p>This listing has no photos.</p>", await PageAsync(session, listing), StringComparison.Ordinal);

        // The clean-up takes its files as it takes any deleted photo's; the audit pages show the entry with no link.
        host.Clock.Move(ListingPhoto.SweepAfterDelete + TimeSpan.FromMinutes(1));
        await CleanUpAsync(host);
        Assert.Empty(FilesOf(host, first));
        using var entry = await AdminSendAsync(host, HttpMethod.Get, $"/admin/audit/{audit.Id}", session);
        Assert.Contains($"<span class=\"id\">{first:D}</span> <span class=\"badge", await entry.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>The owner deletes the photo between the operator's check and the write.</summary>
    [Fact]
    public async Task T23_55_AnOwnersDelete_BetweenTheCheckAndTheWrite_Is204_AndWritesNoAuditRow()
    {
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body("Road bike"));
        var photo = await AddAsync(host, owner.Client, listing);
        ListingPhoto? byOwner = null;
        await using var hooked = ReportTestSupport.WithAdminBeforeWrite(host, async () =>
        {
            using var deleted = await DeleteAsync(owner.Client, listing, photo);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            byOwner = await RowAsync(host, photo);
        });

        using (var response = await RemoveAsync(session, photo, hooked))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        // The write was reached, and the row is as the owner's delete left it.
        Assert.NotNull(byOwner?.DeletedAt);
        var row = await RowAsync(host, photo);
        Assert.Equal((byOwner!.DeletedAt, byOwner.UpdatedAt, byOwner.Version), (row.DeletedAt, row.UpdatedAt, row.Version));
        Assert.Empty(await AuditAsync(photo, listing));
    }

    [Fact]
    public async Task T23_55_WhatIsNoShownPhoto_AQuery_AndAMissingRight_RemoveNothing()
    {
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body("Road bike"));
        var photo = await AddAsync(host, owner.Client, listing);
        var slot = (await SlotAsync(owner.Client, listing)).Photo;
        await using var denied = Without(FieldAction.Write);

        foreach (var (id, query, on, expected) in new (Guid, string, WebApplicationFactory<Program>, HttpStatusCode)[]
                 {
                     (Guid.NewGuid(), "", host, HttpStatusCode.NotFound),
                     (slot, "", host, HttpStatusCode.NotFound),
                     (photo, "?force=true", host, HttpStatusCode.BadRequest),
                     (photo, "", denied, HttpStatusCode.BadRequest)
                 })
        {
            using var response = await RemoveAsync(session, id, on, query);
            Assert.Equal(expected, response.StatusCode);
        }

        // Without the right the page shows the photos and offers no button.
        var html = await PageAsync(session, listing, on: denied);
        Assert.Equal([photo], PhotosOn(html).Select(p => p.Photo));
        Assert.DoesNotContain("photo-remove", html, StringComparison.Ordinal);
        Assert.DoesNotContain("report-photo-dialog", html, StringComparison.Ordinal);

        // A removed listing's photos are on no page, and there is nothing left to remove.
        await SetRemovedAsync(host, listing);
        using (var response = await RemoveAsync(session, photo, host))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("id=\"photos\"", await PageAsync(session, listing, "?includeDeleted=true"), StringComparison.Ordinal);
        Assert.Null((await RowAsync(host, photo)).DeletedAt);
        Assert.Null((await RowAsync(host, slot)).DeletedAt);
        Assert.Empty(await AuditAsync(photo, slot));
    }

    // ---- T23-54: the picture, and the page -----------------------------------------------------------------------

    [Fact]
    public async Task T23_54_ThePicture_IsTheSmallOne_ThroughTheEngine_AndNeverKept()
    {
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body("Road bike"));
        var photo = await AddAsync(host, owner.Client, listing, Picture(3000, 1500));
        var slot = (await SlotAsync(owner.Client, listing)).Photo;
        await using var denied = Without(FieldAction.Read);

        // A listing on hold or paused has its photos on its page too.
        foreach (var status in new[] { ListingStatus.Active, ListingStatus.Held, ListingStatus.Paused })
        {
            await SetStatusAsync(host, listing, status);
            using var response = await AdminSendAsync(host, HttpMethod.Get, PathOf(photo), session);
            Assert.Equal((HttpStatusCode.OK, "image/jpeg"), (response.StatusCode, response.Content.Headers.ContentType?.ToString()));
            Assert.Equal(("no-store", "nosniff"), (response.Headers.CacheControl?.ToString(), Assert.Single(response.Headers.GetValues("X-Content-Type-Options"))));
            Assert.Equal(await host.Store.Files.GetAsync(PhotoFiles.Small(photo)), await response.Content.ReadAsByteArrayAsync());
            Assert.Equal([photo], PhotosOn(await PageAsync(session, listing)).Select(p => p.Photo));
        }

        async Task RefusedAsync(HttpStatusCode expected, Guid id, WebApplicationFactory<Program>? on = null)
        {
            using var response = await AdminSendAsync(on ?? host, HttpMethod.Get, PathOf(id), session);
            Assert.Equal(expected, response.StatusCode);
            Assert.DoesNotContain(id.ToString(), await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        }

        await RefusedAsync(HttpStatusCode.NotFound, Guid.NewGuid());
        await RefusedAsync(HttpStatusCode.NotFound, slot);
        await RefusedAsync(HttpStatusCode.BadRequest, photo, denied);
        Assert.DoesNotContain("id=\"photos\"", await PageAsync(session, listing, on: denied), StringComparison.Ordinal);
        try
        {
            host.Store.Before = (call, _, _) => call == HookedPhotoStore.Get ? throw Down() : Task.CompletedTask;
            await RefusedAsync(HttpStatusCode.ServiceUnavailable, photo);
            // The page itself asks the store for nothing.
            Assert.Equal([photo], PhotosOn(await PageAsync(session, listing)).Select(p => p.Photo));
        }
        finally
        {
            host.Store.Before = null;
        }

        await host.Store.Files.DeleteAsync(PhotoFiles.Small(photo));
        await RefusedAsync(HttpStatusCode.NotFound, photo);
        await SetRemovedAsync(host, listing);
        await RefusedAsync(HttpStatusCode.NotFound, photo);
    }

    /// <summary>The page's part: a name, a place and a hidden button for each photo, and one dialog for all.</summary>
    [Fact]
    public async Task T23_54_ThePage_GivesEachPhotoItsNameAndItsButton_AndOneConfirmation()
    {
        var session = await ListingTestHarness.AdminSessionAsync(host);
        var owner = await RegisterAsync(host, "owner");
        var listing = await CreateIdAsync(owner.Client, Body("Road bike"));
        var empty = await PageAsync(session, listing);
        Assert.Contains("<h2 id=\"photos-title\">Photos</h2><p>This listing has no photos.</p></section>", empty, StringComparison.Ordinal);
        foreach (var part in new[] { AdminListPages.PhotosScriptPath, "photo-remove", "report-photo-dialog" })
            Assert.DoesNotContain(part, empty, StringComparison.Ordinal);

        await AddAsync(host, owner.Client, listing);
        var second = await AddAsync(host, owner.Client, listing);
        var html = WebUtility.HtmlDecode(await PageAsync(session, listing));
        Assert.Contains(
            $"<li class=\"photo\" data-src=\"/admin/api/photos/{second:D}\"><canvas role=\"img\" aria-label=\"Photo 2 of 2\" hidden></canvas>"
            + "<p class=\"photo-fault\" hidden>This photo could not be loaded. Reload the page to try again.</p><p class=\"photo-name\">Photo 2 of 2</p>"
            + $"<button type=\"button\" class=\"secondary photo-remove\" data-id=\"{second:D}\" data-api=\"/admin/api/photos\" data-name=\"Photo 2 of 2\" aria-label=\"Remove photo 2\" hidden>Remove photo</button></li>",
            html, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(html, "<dialog id=\"report-photo-dialog\""));
        Assert.Contains(
            "<h2 id=\"report-photo-title\">Remove this photo?</h2><p id=\"report-photo-about\" class=\"delete-id\"></p>"
            + "<p id=\"report-photo-body\">It disappears from the listing at once, for good. The listing stays as it is, and its owner is not told.</p>",
            html, StringComparison.Ordinal);
        foreach (var script in new[] { AdminReportsPage.ScriptPath, AdminListPages.PhotosScriptPath })
            Assert.Contains($"<script src=\"{script}\"", html, StringComparison.Ordinal);
    }
}

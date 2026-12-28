using System.Net;
using System.Text.Json;
using Dealoware.Api.Admin;
using Dealoware.Domain;
using Dealoware.Domain.Admin;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Events;
using Dealoware.Domain.Prohibited;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23: the prohibited list as a test changes it, written to the host's store as the console writes
/// it, so the next write reads it; and a photo's doubt, by the call the photo worker makes. The
/// starting rows stay as they are, and <see cref="ResetAsync"/> takes the rest away.
/// </summary>
internal static class ProhibitedTestSupport
{
    private static readonly HashSet<Guid> StartingIds = ProhibitedListStart.Rows.Select(r => r.Id).ToHashSet();

    /// <summary>The console's time, which its changes of the list and its releases are written with; it stands still in a test host.</summary>
    private static DateTimeOffset Now(WebApplicationFactory<Program> host)
        => AdminEditEndpoints.EditTime(host.Services.GetRequiredService<IAdminClock>());

    /// <summary>The console's next change comes after its last one.</summary>
    public static void Later(WebApplicationFactory<Program> host)
        => ((TestAdminClock)host.Services.GetRequiredService<IAdminClock>()).Advance(TimeSpan.FromSeconds(1));

    public static Task<ProhibitedEntry> AddWordAsync(
        WebApplicationFactory<Program> host, string word, string? outcome = ProhibitedOutcome.Hold, Guid? category = null)
        => AddAsync(host, ProhibitedEntry.Term(word, category, outcome, Now(host)));

    public static Task<ProhibitedEntry> AddCategoryAsync(WebApplicationFactory<Program> host, string name, string outcome)
        => AddAsync(host, ProhibitedEntry.Category(name, outcome, Now(host)));

    private static Task<ProhibitedEntry> AddAsync(WebApplicationFactory<Program> host, ProhibitedEntry entry) => ReadAsync(host, async db =>
    {
        db.ProhibitedEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry;
    });

    /// <summary>Changes a row's outcome, as the console's edit does.</summary>
    public static Task SetOutcomeAsync(WebApplicationFactory<Program> host, Guid id, string? outcome) => ReadAsync(host, async db =>
    {
        var row = await db.ProhibitedEntries.SingleAsync(e => e.Id == id);
        row.Change(row.Text, row.CategoryId, outcome, Now(host));
        return await db.SaveChangesAsync();
    });

    public static Task DeleteAsync(WebApplicationFactory<Program> host, Guid id) => ReadAsync(host, async db =>
    {
        (await db.ProhibitedEntries.SingleAsync(e => e.Id == id)).Delete(Now(host));
        return await db.SaveChangesAsync();
    });

    public static Task ResetAsync(WebApplicationFactory<Program> host) => ReadAsync(host, async db =>
    {
        await db.ProhibitedEntries.Where(e => e.Kind == ProhibitedEntry.KindTerm && !StartingIds.Contains(e.Id)).ExecuteDeleteAsync();
        return await db.ProhibitedEntries.Where(e => !StartingIds.Contains(e.Id)).ExecuteDeleteAsync();
    });

    /// <summary>A photo's check is in doubt, as the photo worker records it: in one transaction, by the one call for it.</summary>
    public static Task PhotoInDoubtAsync(WebApplicationFactory<Program> host, Guid listing, Guid photo, string reason = "listed-word")
        => InTransactionAsync(host, listing, async (holds, stored, events, ct) =>
        {
            await holds.PhotoInDoubtAsync(stored, photo, reason, events, DateTimeOffset.UtcNow, ct);
            return true;
        });

    /// <summary>A photo is decided or deleted: whether a hold named it.</summary>
    public static Task<bool> PhotoSettledAsync(WebApplicationFactory<Program> host, Guid listing, Guid photo)
        => InTransactionAsync(host, listing, (holds, stored, _, ct) => holds.PhotoSettledAsync(stored, photo, DateTimeOffset.UtcNow, ct));

    private static async Task<bool> InTransactionAsync(
        WebApplicationFactory<Program> host, Guid listing, Func<IListingHoldRepository, Artifact, IEngineEventLog, CancellationToken, Task<bool>> write)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DealowareDbContext>();
        var answer = false;
        await scope.ServiceProvider.GetRequiredService<IEngineUnitOfWork>().ExecuteAsync(async ct =>
        {
            var stored = await db.Artifacts.SingleAsync(a => a.Id == listing, ct);
            answer = await write(
                scope.ServiceProvider.GetRequiredService<IListingHoldRepository>(), stored, scope.ServiceProvider.GetRequiredService<IEngineEventLog>(), ct);
            await db.SaveChangesAsync(ct);
            return true;
        });
        return answer;
    }

    // ---- The owner's answer ----

    /// <summary>One finding as the owner reads it, in one line: source, kind of field, reason, and the word or the photo.</summary>
    public static string Line(JsonElement finding)
    {
        Assert.Equal(["source", "field", "reason", "word", "photoId"], finding.EnumerateObject().Select(p => p.Name));
        return string.Join(' ', new[] { "source", "field", "reason", "word", "photoId" }
            .Select(name => finding.GetProperty(name).GetString()).Where(value => value is not null));
    }

    /// <summary>The findings of the owner's answer, in its order; the hold must be there.</summary>
    public static string[] FindingsOf(JsonElement listing)
        => listing.GetProperty("hold").GetProperty("findings").EnumerateArray().Select(Line).ToArray();

    public static string WordLine(string kind, string word) => $"prohibited-list {kind} listed-word {word}";

    public static string PhotoLine(Guid photo, string reason = "listed-word") => $"photo-check photo {reason} {photo}";

    public static async Task<JsonElement> ReadListingAsync(HttpClient owner, Guid listing)
    {
        using var response = await owner.GetAsync($"/artifacts/{listing}");
        return await PlatformTestSupport.JsonOf(response, HttpStatusCode.OK);
    }

    public static (string? Status, bool OnHold) StateOf(JsonElement listing)
        => (listing.GetProperty("status").GetString(), listing.GetProperty("hold").ValueKind != JsonValueKind.Null);
}

/// <summary>T23's host for the tests that change the prohibited list: a PostgreSQL database of its own, so no other class sees a changed list.</summary>
public sealed class ProhibitedListHost : FieldCheckHost
{
    protected override string? PostgresDatabaseName => "dealoware_ci_prohibited_list";
}

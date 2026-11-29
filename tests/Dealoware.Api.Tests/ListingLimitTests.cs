using System.Net;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Settings;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Dealoware.Api.Tests.ListingTestHarness;

namespace Dealoware.Api.Tests;

/// <summary>
/// A host of its own for the listing-limit tests, which change the engine
/// setting and delete its row: on its own PostgreSQL database when DB_HOST is
/// set, so no other class sees those changes.
/// </summary>
public sealed class ListingLimitWebApplicationFactory : IsolatedWebApplicationFactory
{
    protected override string? PostgresDatabaseName => "dealoware_ci_listing_limit";
}

/// <summary>
/// T10 spec §7 (E1.7): the listing limit, through the real create call.
/// T10-23 and T10-24. The setting is written directly in the database here;
/// its edit in the admin console is <see cref="AdminEngineSettingsTests"/>.
/// Statuses no T10d call reaches (Paused, Held, Reserved, Completed) and the
/// removal are set in the database, as T10c's calls will set them.
/// </summary>
[Collection("WebAppTests")]
public class ListingLimitTests : IClassFixture<ListingLimitWebApplicationFactory>
{
    private readonly ListingLimitWebApplicationFactory _factory;

    public ListingLimitTests(ListingLimitWebApplicationFactory factory)
    {
        _factory = factory;
    }

    public static string LimitReason(int limit)
        => $"You have reached your limit of {limit} listings. Listings that are not completed or removed count toward it. Remove one to add another.";

    // ---- T10-23: the default of 100 ---------------------------------------------------------

    [Fact]
    public async Task T10_23_AtTheDefaultOf100_OneHundredCreatesSucceed_AndThe101stIs409NamingIt_NothingStored()
    {
        await SetSettingAsync("100");
        var owner = await RegisterAsync(_factory, "owner");

        for (var i = 0; i < 100; i++)
            await CreateIdAsync(owner.Client, Body($"Listing {i}"));

        using var refused = await PostJsonAsync(owner.Client, "/artifacts", Body("One too many"));

        await AssertAtLimitAsync(refused, 100);
        Assert.Equal(100, await CountAsync(owner.Sub));
        Assert.False(await ReadAsync(_factory, db => db.Artifacts.AnyAsync(a => a.Entities.Any(e => e.Name == "One too many"))));
    }

    [Fact]
    public async Task T10_23_PausedHeldAndReservedCount_CompletedAndRemovedDoNot_AfterARemovalACreateSucceeds()
    {
        await SetSettingAsync("100");
        var owner = await RegisterAsync(_factory, "owner");
        var ids = await AddListingsAsync(owner.Sub, 100);
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);

        // Paused, Held and Reserved still count: the owner is still at the limit.
        await SetStatusAsync(_factory, ids[0], ListingStatus.Paused);
        await SetStatusAsync(_factory, ids[1], ListingStatus.Held);
        await SetStatusAsync(_factory, ids[2], ListingStatus.Reserved);
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);

        // Completed does not count: one place is free, and only one.
        await SetStatusAsync(_factory, ids[3], ListingStatus.Completed);
        await CreateIdAsync(owner.Client);
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);

        // A removed listing does not count: after one removal, a create succeeds.
        await SetRemovedAsync(_factory, ids[4]);
        await CreateIdAsync(owner.Client);
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);

        // 101 listings not removed, one of them Completed: 100 count.
        Assert.Equal(101, await CountAsync(owner.Sub));
        Assert.Equal(100, await ReadAsync(_factory, db => db.Artifacts.CountAsync(
            a => a.OwnerParticipantId == owner.Sub && a.DeletedAt == null && a.StoredStatus != ListingStatus.Completed)));
    }

    [Fact]
    public async Task T10_23_WithTheSettingRowDeleted_TheLimitIs100()
    {
        var owner = await RegisterAsync(_factory, "owner");
        await AddListingsAsync(owner.Sub, 99);
        await SetSettingAsync("3");
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 3);

        await DeleteSettingAsync();
        try
        {
            await CreateIdAsync(owner.Client);
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);
            Assert.Equal(100, await CountAsync(owner.Sub));
        }
        finally
        {
            await RestoreSettingAsync();
        }
    }

    // A value the engine cannot read as a limit is not a limit: the default holds.
    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("10001")]
    [InlineData("12abc")]
    public async Task T10_23_ASettingValueThatIsNotALimit_GivesTheDefaultOf100(string value)
    {
        var owner = await RegisterAsync(_factory, "owner");
        await AddListingsAsync(owner.Sub, 100);
        await SetSettingAsync(value);
        try
        {
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 100);
        }
        finally
        {
            await SetSettingAsync("100");
        }
    }

    // ---- T10-24: the override and a changed setting -----------------------------------------

    [Fact]
    public async Task T10_24_AnOverrideOf2_RefusesTheThirdCreate_AndClearingItBringsBackTheSetting()
    {
        await SetSettingAsync("100");
        var owner = await RegisterAsync(_factory, "owner");
        await SetOverrideAsync(owner.Sub, 2);

        await CreateIdAsync(owner.Client);
        await CreateIdAsync(owner.Client);
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 2);
        Assert.Equal(2, await CountAsync(owner.Sub));

        await SetOverrideAsync(owner.Sub, null);
        await CreateIdAsync(owner.Client);
        Assert.Equal(3, await CountAsync(owner.Sub));

        // An override above the setting gives more room than the setting does.
        await SetSettingAsync("3");
        try
        {
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 3);
            await SetOverrideAsync(owner.Sub, 4);
            await CreateIdAsync(owner.Client);
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 4);
        }
        finally
        {
            await SetSettingAsync("100");
        }
    }

    // An override that is not a limit (only a hand edit of the database can store one: the
    // console and the domain refuse it) is ignored, and the setting applies.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(10_001)]
    public async Task T10_24_AStoredOverrideThatIsNotALimit_IsIgnored_TheSettingApplies(int stored)
    {
        var owner = await RegisterAsync(_factory, "owner");
        await AddListingsAsync(owner.Sub, 3);
        await SetOverrideAsync(owner.Sub, stored);
        await SetSettingAsync("3");
        try
        {
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 3);
            Assert.Equal(3, await CountAsync(owner.Sub));
        }
        finally
        {
            await SetSettingAsync("100");
        }
    }

    [Theory]
    [InlineData(null, "100", 100)]
    [InlineData(null, "7", 7)]
    [InlineData(null, null, 100)]
    [InlineData(5, "100", 5)]
    [InlineData(1, "100", 1)]
    [InlineData(10_000, "100", 10_000)]
    [InlineData(0, "7", 7)]
    [InlineData(-1, "7", 7)]
    [InlineData(10_001, "7", 7)]
    [InlineData(0, null, 100)]
    public void T10_24_TheLimitInForce_IsAValidOverride_ElseTheSetting_ElseTheDefault(int? participantOverride, string? setting, int expected)
        => Assert.Equal(expected, EngineSetting.ListingLimitFor(participantOverride, setting));

    [Fact]
    public async Task T10_24_ANewSetting_AppliesAtTheNextCreate()
    {
        var owner = await RegisterAsync(_factory, "owner");
        await AddListingsAsync(owner.Sub, 2);
        try
        {
            await SetSettingAsync("2");
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 2);

            await SetSettingAsync("3");
            await CreateIdAsync(owner.Client);
            await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 3);
            Assert.Equal(3, await CountAsync(owner.Sub));
        }
        finally
        {
            await SetSettingAsync("100");
        }
    }

    // A lowered limit removes nothing (spec §7.5): the listings above it stay as they are, the
    // owner reads and lists them, and a negotiation still starts on them. Only a create is refused.
    [Fact]
    public async Task T10_24_ListingsAboveALoweredLimit_Stay_AndOnlyTheCreateIsRefused()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var buyer = await RegisterAsync(_factory, "buyer");
        var first = await CreateIdAsync(owner.Client);
        await CreateIdAsync(owner.Client);
        await CreateIdAsync(owner.Client);
        var before = await ReadAsync(_factory, db => db.Artifacts.AsNoTracking()
            .Where(a => a.OwnerParticipantId == owner.Sub)
            .Select(a => new { a.Id, a.StoredStatus, a.Version, a.UpdatedAt, a.DeletedAt })
            .OrderBy(a => a.Id)
            .ToListAsync());

        await SetOverrideAsync(owner.Sub, 1);

        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 1);
        var after = await ReadAsync(_factory, db => db.Artifacts.AsNoTracking()
            .Where(a => a.OwnerParticipantId == owner.Sub)
            .Select(a => new { a.Id, a.StoredStatus, a.Version, a.UpdatedAt, a.DeletedAt })
            .OrderBy(a => a.Id)
            .ToListAsync());
        Assert.Equal(before, after);

        using (var read = await owner.Client.GetAsync($"/artifacts/{first}"))
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using (var list = await owner.Client.GetAsync("/artifacts"))
            Assert.Equal(3, (await JsonAsync(list)).GetArrayLength());
        using (var start = await StartAsync(buyer.Client, first, owner.Sub))
            Assert.Equal(HttpStatusCode.Created, start.StatusCode);
    }

    // T10-24's last clause: over a lowered limit, the owner's pause, edit (T10b) and resume (T10c)
    // all still succeed, through the real calls. Only a create is refused.
    [Fact]
    public async Task T10_24_OverALoweredLimit_TheOwnersPauseEditAndResumeStillSucceed()
    {
        var owner = await RegisterAsync(_factory, "owner");
        var id = await CreateIdAsync(owner.Client);
        await CreateIdAsync(owner.Client);
        await SetOverrideAsync(owner.Sub, 1);

        using (var paused = await owner.Client.PostAsync($"/artifacts/{id}/pause", null))
        {
            Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
            Assert.Equal("Paused", (await JsonAsync(paused)).GetProperty("status").GetString());
        }

        var edited = await EditOkAsync(owner.Client, id, Body("Edited over the limit"), version: 1);
        Assert.Equal("Paused", edited.GetProperty("status").GetString());
        Assert.Equal("Edited over the limit", edited.GetProperty("entities")[0].GetProperty("name").GetString());

        using (var resumed = await owner.Client.PostAsync($"/artifacts/{id}/resume", null))
        {
            Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
            Assert.Equal("Active", (await JsonAsync(resumed)).GetProperty("status").GetString());
        }

        Assert.Equal(ListingStatus.Active, (await ListingAsync(_factory, id)).StoredStatus);
        Assert.Equal(2, await CountAsync(owner.Sub));
        await AssertAtLimitAsync(await PostJsonAsync(owner.Client, "/artifacts", Body()), 1);
    }

    // ---- harness ----------------------------------------------------------------------------

    private static async Task AssertAtLimitAsync(HttpResponseMessage response, int limit)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {text}");
            var body = await JsonAsync(response);
            Assert.Equal(LimitReason(limit), body.GetProperty("error").GetString());
            Assert.Single(body.EnumerateObject());
        }
    }

    private Task<int> CountAsync(string owner)
        => ReadAsync(_factory, db => db.Artifacts.CountAsync(a => a.OwnerParticipantId == owner && a.DeletedAt == null));

    /// <summary>Listings of the owner written straight to the store: the count does not ask how they came.</summary>
    private Task<List<Guid>> AddListingsAsync(string owner, int count)
        => ReadAsync(_factory, async db =>
        {
            var listings = Enumerable.Range(0, count)
                .Select(i => Artifact.Create(owner, [SubjectEntity.Create($"Stored {i}", "stored")], "sell"))
                .ToList();
            db.Artifacts.AddRange(listings);
            await db.SaveChangesAsync();
            return listings.Select(a => a.Id).ToList();
        });

    private Task SetSettingAsync(string value)
        => ReadAsync(_factory, db => db.EngineSettings
            .Where(s => s.Key == EngineSetting.ListingLimitKey)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, value)));

    private Task SetOverrideAsync(string sub, int? value)
        => ReadAsync(_factory, db => db.Participants
            .Where(p => p.Sub == sub)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ListingLimitOverride, value)));

    private Task DeleteSettingAsync()
        => ReadAsync(_factory, db => db.EngineSettings
            .Where(s => s.Key == EngineSetting.ListingLimitKey)
            .ExecuteDeleteAsync());

    /// <summary>Puts the seeded row back as the migration writes it.</summary>
    private Task RestoreSettingAsync()
        => ReadAsync(_factory, db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"EngineSettings\" (\"Id\", \"Key\", \"Value\", \"Version\") VALUES ({0}, {1}, '100', 0)",
            EngineSetting.ListingLimitId, EngineSetting.ListingLimitKey));
}

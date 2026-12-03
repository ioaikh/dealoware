using Dealoware.Infrastructure;
using Dealoware.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Dealoware.Api.Tests;

/// <summary>
/// T11-60 (spec §10.2, T11g): the search's two engine settings, the places and work_mem. Their
/// defaults are production's (1 place, 16 MB); each is read at start-up, and a value out of
/// range, or not a whole number, refuses the start. The gate and the store take theirs from
/// the settings the engine read.
/// </summary>
public class ListingSearchOptionsTests
{
    [Fact]
    public void T11g_TheDefaults_AreProductions_AndTheRangesAreTheNamedOnes()
    {
        var options = new ListingSearchOptions();
        Assert.Equal(1, options.Places);
        Assert.Equal(16, options.WorkMemMegabytes);
        Assert.Equal(9, ListingSearchOptions.MostStepsOfASearch);
        Assert.Equal(144, options.MostMegabytesPerEngineTask);
        Assert.Equal((1, 16), (ListingSearchOptions.LeastPlaces, ListingSearchOptions.MostPlaces));
        Assert.Equal((16, 64), (ListingSearchOptions.LeastWorkMemMegabytes, ListingSearchOptions.MostWorkMemMegabytes));
        Assert.Equal(864, new ListingSearchOptions { Places = 3, WorkMemMegabytes = 32 }.MostMegabytesPerEngineTask);
        Assert.Equal(1, new ListingSearchGate().Places);
        Assert.Equal(1, ListingSearchGate.Default.Places);

        // The rule (spec §10.2): both cases at most a quarter of their server's memory.
        Assert.True(new ListingSearchOptions().MostMegabytesPerEngineTask <= 1024 / 4);
        Assert.True(new ListingSearchOptions { Places = 3, WorkMemMegabytes = 32 }.MostMegabytesPerEngineTask <= 4096 / 4);
    }

    [Fact]
    public void T11g_Read_TakesTheDefaults_WhenNothingIsSet()
    {
        var options = ListingSearchOptionsValidator.Read(_ => null);
        Assert.Equal((1, 16), (options.Places, options.WorkMemMegabytes));
        options = ListingSearchOptionsValidator.Read(_ => " ");
        Assert.Equal((1, 16), (options.Places, options.WorkMemMegabytes));
    }

    [Theory]
    [InlineData("1", "16", 1, 16)]
    [InlineData("16", "64", 16, 64)]
    [InlineData("4", "32", 4, 32)]
    [InlineData(" 4 ", "32", 4, 32)]
    public void T11g_Read_AcceptsWholeNumbersInRange(string places, string workMem, int expectedPlaces, int expectedWorkMem)
    {
        var options = ListingSearchOptionsValidator.Read(Settings(places, workMem));
        Assert.Equal((expectedPlaces, expectedWorkMem), (options.Places, options.WorkMemMegabytes));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("17")]
    [InlineData("-1")]
    [InlineData("+2")]
    [InlineData("2.5")]
    [InlineData("two")]
    [InlineData("99999999999")]
    public void T11g_Read_RefusesPlacesOutOfRange_NamingTheSetting(string places)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Read(Settings(places, null)));
        Assert.Equal(ListingSearchOptionsValidator.PlacesMessage, thrown.Message);
        Assert.Contains("Search:Places", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("1 to 16", thrown.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("15")]
    [InlineData("65")]
    [InlineData("0")]
    [InlineData("16MB")]
    [InlineData("32.0")]
    public void T11g_Read_RefusesWorkMemOutOfRange_NamingTheSetting(string workMem)
    {
        var thrown = Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Read(Settings(null, workMem)));
        Assert.Equal(ListingSearchOptionsValidator.WorkMemMessage, thrown.Message);
        Assert.Contains("Search:WorkMemMegabytes", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("16 to 64", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void T11g_Validate_RefusesOptionsMadeInCodeOutOfRange()
    {
        Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Validate(new ListingSearchOptions { Places = 0 }));
        Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Validate(new ListingSearchOptions { Places = 17 }));
        Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Validate(new ListingSearchOptions { WorkMemMegabytes = 15 }));
        Assert.Throws<InvalidOperationException>(() => ListingSearchOptionsValidator.Validate(new ListingSearchOptions { WorkMemMegabytes = 65 }));
    }

    [Fact]
    public void T11g_TheInfrastructure_SizesTheGateAndTheStore_FromTheSettings_OrTheDefaults()
    {
        using (var provider = Services(null))
        {
            Assert.Equal(1, provider.GetRequiredService<ListingSearchGate>().Places);
            using var scope = provider.CreateScope();
            Assert.Equal(ListingSearchStore.SearchSettingsSql(16), scope.ServiceProvider.GetRequiredService<ListingSearchStore>().SettingsSql);
        }

        using (var provider = Services(new ListingSearchOptions { Places = 5, WorkMemMegabytes = 32 }))
        {
            Assert.Equal(5, provider.GetRequiredService<ListingSearchGate>().Places);
            Assert.Same(provider.GetRequiredService<ListingSearchGate>(), provider.GetRequiredService<ListingSearchGate>());
            using var scope = provider.CreateScope();
            Assert.Equal(ListingSearchStore.SearchSettingsSql(32), scope.ServiceProvider.GetRequiredService<ListingSearchStore>().SettingsSql);
            Assert.Contains("work_mem = '32MB'", scope.ServiceProvider.GetRequiredService<ListingSearchStore>().SettingsSql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void T11g_TheEngine_ReadsTheSettingsAtStartUp()
    {
        using var factory = new SearchSettingsWebApplicationFactory(builder =>
        {
            builder.UseSetting(ListingSearchOptions.PlacesKey, "5");
            builder.UseSetting(ListingSearchOptions.WorkMemMegabytesKey, "32");
        });
        using var client = factory.CreateClient();

        Assert.Equal(5, factory.Services.GetRequiredService<ListingSearchGate>().Places);
        var options = factory.Services.GetRequiredService<ListingSearchOptions>();
        Assert.Equal((5, 32), (options.Places, options.WorkMemMegabytes));
        using var scope = factory.Services.CreateScope();
        Assert.Equal(ListingSearchStore.SearchSettingsSql(32), scope.ServiceProvider.GetRequiredService<ListingSearchStore>().SettingsSql);
        Assert.Contains(factory.LogCollector.Lines, m => m.Contains("[Search] Places: 5, WorkMemMegabytes: 32, at most 1440 MB per engine task", StringComparison.Ordinal));
    }

    [Fact]
    public void T11g_TheEngine_WithNothingSet_RunsTheDefaults()
    {
        using var factory = new SearchSettingsWebApplicationFactory();
        using var client = factory.CreateClient();

        Assert.Equal(1, factory.Services.GetRequiredService<ListingSearchGate>().Places);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(ListingSearchStore.SearchSettingsSql(16), scope.ServiceProvider.GetRequiredService<ListingSearchStore>().SettingsSql);
        Assert.Contains(factory.LogCollector.Lines, m => m.Contains("[Search] Places: 1, WorkMemMegabytes: 16, at most 144 MB per engine task", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ListingSearchOptions.PlacesKey, "0")]
    [InlineData(ListingSearchOptions.PlacesKey, "17")]
    [InlineData(ListingSearchOptions.WorkMemMegabytesKey, "8")]
    [InlineData(ListingSearchOptions.WorkMemMegabytesKey, "128")]
    public void T11g_TheEngine_RefusesToStart_OnASettingOutOfRange(string key, string value)
    {
        using var factory = new SearchSettingsWebApplicationFactory(builder => builder.UseSetting(key, value));

        var thrown = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(thrown);
        var expected = key == ListingSearchOptions.PlacesKey ? ListingSearchOptionsValidator.PlacesMessage : ListingSearchOptionsValidator.WorkMemMessage;
        Assert.Contains(Messages(thrown!), m => m == expected);
    }

    private static Func<string, string?> Settings(string? places, string? workMem)
        => key => key == ListingSearchOptions.PlacesKey ? places : key == ListingSearchOptions.WorkMemMegabytesKey ? workMem : null;

    private static ServiceProvider Services(ListingSearchOptions? options)
    {
        var services = new ServiceCollection();
        if (options is not null)
            services.AddSingleton(options);
        services.AddInfrastructure("Data Source=:memory:", _ => null, strictNonDevelopment: false);
        return services.BuildServiceProvider();
    }

    private static List<string> Messages(Exception exception)
    {
        var messages = new List<string>();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            messages.Add(e.Message);
            if (e is AggregateException aggregate)
                messages.AddRange(aggregate.InnerExceptions.SelectMany(Messages));
        }

        return messages;
    }
}

/// <summary>The isolated test host, in Development, with search settings of the test's choosing.</summary>
file sealed class SearchSettingsWebApplicationFactory(Action<IWebHostBuilder>? configure = null) : IsolatedWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment(Environments.Development);
        configure?.Invoke(builder);
    }
}

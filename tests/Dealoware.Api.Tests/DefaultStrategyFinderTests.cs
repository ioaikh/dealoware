using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63b (E5.8, E5.9, task document 2.3, 2.8, 2.11): the Domain code of a default copy, unit
/// tested: the default finder, the parameters of a default copy with "not set", the factory
/// <see cref="AttachedStrategy.DefaultCopy"/> and <see cref="AttachedStrategy.IsUnchangedCopyOf"/>'s
/// rule. Not yet wired into the start (T63f, whose <c>DefaultStrategyStartTests</c> prove T63-04,
/// T63-05 and T63-07 end to end); here the same rules on the code alone.
/// </summary>
public class DefaultStrategyFinderTests
{
    private const string Owner = "participant:side";

    private static readonly DateTimeOffset At = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static Strategy Original(
        string owner = Owner,
        int? endsAfterMinutes = null,
        decimal? lowest = null,
        decimal? highest = null,
        string? currency = null,
        int noLimit = 0,
        bool acceptNeedsOwner = false)
    {
        var guardrails = StrategyGuardrails.Default with
        {
            LowestValue = lowest,
            HighestValue = highest,
            Currency = currency,
            MaxRounds = 6,
            AcceptNeedsOwner = acceptNeedsOwner,
            AcceptedTerms = AcceptedTerms.FromStored("""["Pick-up only"]"""),
            StricterAfterDeal = true
        };
        var (strategy, errors) = Strategy.Create(owner, "TEST own default", "Hold at the asking price.", guardrails, At, endsAfterMinutes, noLimit);
        Assert.Empty(errors);
        return strategy!;
    }

    private static PlatformDefaultSource Platform(string type, uint version = 3, int minutes = 60)
        => new(Guid.NewGuid(), version, type, $"Edited {type}", $"Guidance for {type}", 5, """["Collection only"]""", true, minutes);

    private static ParameterDefaults Profile(int? end = null, decimal? lowest = null, decimal? highest = null, string? currency = null, int noLimit = 0)
        => new(end, lowest, highest, currency, noLimit);

    // ---- The finder (2.3) ------------------------------------------------------------------------

    [Fact]
    public void TheSidesOwnDefault_Wins_OverEveryPlatformDefault()
    {
        var own = Original();
        var chosen = DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Sale, own, Platform(NegotiationTypes.Sale), Platform(NegotiationTypes.Other));
        Assert.Equal(StrategyDefaultKind.Own, chosen.Kind);
        Assert.Same(own, chosen.Original);
        Assert.Null(chosen.Platform);
    }

    [Fact]
    public void AnOriginalOfAnotherParticipant_OrDeleted_IsNeverTheSidesDefault()
    {
        var sale = Platform(NegotiationTypes.Sale);
        var anothers = DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Sale, Original(owner: "participant:other"), sale, null);
        Assert.Equal((StrategyDefaultKind.Platform, sale), (anothers.Kind, anothers.Platform));

        var deleted = Original();
        typeof(Strategy).GetProperty(nameof(Strategy.IsActive))!.SetValue(deleted, false);
        var chosen = DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Sale, deleted, sale, null);
        Assert.Equal((StrategyDefaultKind.Platform, sale), (chosen.Kind, chosen.Platform));
    }

    [Fact]
    public void NoOwnDefault_ThePlatformDefaultInUseForTheType()
    {
        var rental = Platform(NegotiationTypes.Rental);
        var chosen = DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Rental, null, rental, Platform(NegotiationTypes.Other));
        Assert.Equal((StrategyDefaultKind.Platform, rental), (chosen.Kind, chosen.Platform));
        Assert.Null(chosen.Original);
    }

    [Fact]
    public void NoRowForTheType_TheGeneralOne_AndARowOfAnotherTypeIsNeverTaken()
    {
        var other = Platform(NegotiationTypes.Other);
        Assert.Same(other, DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Service, null, null, other).Platform);
        Assert.Same(other, DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Service, null, Platform(NegotiationTypes.Sale), other).Platform);

        // Neither read is usable: the built-in of the type from the code.
        var builtIn = DefaultStrategyFinder.Choose(Owner, NegotiationTypes.Service, null, Platform(NegotiationTypes.Sale), Platform(NegotiationTypes.Rental)).Platform!;
        Assert.Equal((PlatformDefaultBuiltIns.ServiceId, 0u), (builtIn.Id, builtIn.Version));
    }

    [Theory]
    [InlineData("sale", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101000")]
    [InlineData("rental", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101100")]
    [InlineData("service", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101200")]
    [InlineData("exchange", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101300")]
    [InlineData("other", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101400")]
    [InlineData("not a type", "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101400")]
    [InlineData(null, "5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101400")]
    public void NoRowAtAll_TheBuiltInFromTheCode_WithItsFixedId_AndVersion0(string? type, string id)
    {
        var chosen = DefaultStrategyFinder.Choose(Owner, type, null, null, null);
        Assert.Equal(StrategyDefaultKind.Platform, chosen.Kind);
        var source = chosen.Platform!;
        var builtIn = PlatformDefaultBuiltIns.All.Single(b => b.Id == Guid.Parse(id));
        Assert.Equal(
            (builtIn.Id, 0u, builtIn.NegotiationType, builtIn.Name, builtIn.StrategyBody, (int?)8, (string?)null, false, 20_160),
            (source.Id, source.Version, source.NegotiationType, source.Name, source.StrategyBody, source.MaxRounds, source.AcceptedTermsJson, source.StricterAfterDeal, source.EndsAfterMinutes));
    }

    [Fact]
    public void ARowIsASource_OnlyWhileInUseAndNotDeleted()
    {
        Assert.Null(PlatformDefaultSource.FromInUse(null));
        var row = Row(NegotiationTypes.Exchange, inUse: true, deleted: false);
        var source = PlatformDefaultSource.FromInUse(row)!;
        Assert.Equal(
            (row.Id, row.Version, row.NegotiationType, row.Name, row.StrategyBody, row.MaxRounds, row.AcceptedTermsJson, row.StricterAfterDeal, row.EndsAfterMinutes),
            (source.Id, source.Version, source.NegotiationType, source.Name, source.StrategyBody, source.MaxRounds, source.AcceptedTermsJson, source.StricterAfterDeal, source.EndsAfterMinutes));
        Assert.Null(PlatformDefaultSource.FromInUse(Row(NegotiationTypes.Exchange, inUse: false, deleted: false)));
        Assert.Null(PlatformDefaultSource.FromInUse(Row(NegotiationTypes.Exchange, inUse: true, deleted: true)));
    }

    // ---- The parameters (2.8) --------------------------------------------------------------------

    [Fact]
    public void Own_TheOriginalsDefaultWinsOverTheProfiles_EachParameter()
    {
        var original = Original(endsAfterMinutes: 90, lowest: 40, highest: 100, currency: "USD").Defaults;
        var found = DefaultCopyParameters.ForOwn(original, Profile(30, 10, 20, "USD"), At);
        Assert.Equal(new DefaultCopyParameters(At.AddMinutes(90), 40, 100, "USD", 0), found);
        Assert.Empty(found.NotSetNames);
    }

    [Fact]
    public void Own_TheProfilesTaken_WhenTheOriginalHasNone()
    {
        var found = DefaultCopyParameters.ForOwn(Original().Defaults, Profile(30, 10, 20, "EUR"), At);
        Assert.Equal(new DefaultCopyParameters(At.AddMinutes(30), 10, 20, "EUR", 0), found);
    }

    [Fact]
    public void Own_NoLimit_TakenFromEither_AndCountsAsGiven()
    {
        var fromOriginal = DefaultCopyParameters.ForOwn(Original(noLimit: StrategyParameters.AllBits).Defaults, Profile(30, 10, 20, "USD"), At);
        Assert.Equal(new DefaultCopyParameters(null, null, null, null, 0), fromOriginal);

        var fromProfile = DefaultCopyParameters.ForOwn(Original().Defaults, Profile(noLimit: StrategyParameters.AllBits), At);
        Assert.Equal(new DefaultCopyParameters(null, null, null, null, 0), fromProfile);

        // One price "no limit" from the original, the other a value from the profile.
        var mixed = DefaultCopyParameters.ForOwn(Original(noLimit: StrategyParameters.LowestValueBit).Defaults, Profile(highest: 70, currency: "GBP"), At);
        Assert.Equal(new DefaultCopyParameters(null, null, 70, "GBP", StrategyParameters.EndTimeBit), mixed);
    }

    [Theory]
    [InlineData(StrategyParameters.EndTimeBit, new[] { "endTime" })]
    [InlineData(StrategyParameters.LowestValueBit, new[] { "lowestValue" })]
    [InlineData(StrategyParameters.HighestValueBit, new[] { "highestValue" })]
    [InlineData(StrategyParameters.AllBits, new[] { "endTime", "lowestValue", "highestValue" })]
    public void Own_NoneFound_IsNotSet_EachBit(int missing, string[] names)
    {
        int? end = (missing & StrategyParameters.EndTimeBit) != 0 ? null : 60;
        decimal? lowest = (missing & StrategyParameters.LowestValueBit) != 0 ? null : 5;
        decimal? highest = (missing & StrategyParameters.HighestValueBit) != 0 ? null : 50;
        var currency = lowest is null && highest is null ? null : "USD";
        var found = DefaultCopyParameters.ForOwn(Original().Defaults, Profile(end, lowest, highest, currency), At);
        Assert.Equal(missing, found.NotSet);
        Assert.Equal(names, found.NotSetNames);
        Assert.Equal(end is null ? null : At.AddMinutes(60), found.LatestEndAt);
        Assert.Equal((lowest, highest, currency), (found.LowestValue, found.HighestValue, found.Currency));
    }

    [Fact]
    public void Own_ASetFailingT21sChecks_LeavesBothPricesAndTheCurrencyNotSet_TheEndTimeKept()
    {
        // The profile's lowest above the original's highest.
        var found = DefaultCopyParameters.ForOwn(Original(endsAfterMinutes: 45, highest: 100, currency: "USD").Defaults, Profile(lowest: 150, currency: "USD"), At);
        Assert.Equal(new DefaultCopyParameters(At.AddMinutes(45), null, null, null, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit), found);

        // A price stored with no currency.
        var noCurrency = DefaultCopyParameters.ForOwn(Original().Defaults, Profile(60, 10, null, null, StrategyParameters.HighestValueBit), At);
        Assert.Equal(new DefaultCopyParameters(At.AddMinutes(60), null, null, null, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit), noCurrency);
    }

    [Fact]
    public void Own_PricesFromSourcesOfDifferentCurrencies_LeaveBothPricesAndTheCurrencyNotSet()
    {
        // A lowest from the original in USD, a highest from the profile in EUR.
        var found = DefaultCopyParameters.ForOwn(Original(lowest: 40, currency: "USD").Defaults, Profile(highest: 100, currency: "EUR"), At);
        Assert.Equal(
            new DefaultCopyParameters(null, null, null, null, StrategyParameters.AllBits),
            found);

        // The same currency: both taken.
        var same = DefaultCopyParameters.ForOwn(Original(lowest: 40, currency: "USD").Defaults, Profile(highest: 100, currency: "USD"), At);
        Assert.Equal(new DefaultCopyParameters(null, 40, 100, "USD", StrategyParameters.EndTimeBit), same);

        // A "no limit" lowest from an original in USD, a highest from the profile in EUR: the
        // sources' currencies differ, so both prices and the currency are not set (2.8, point S).
        var noLimitFromUsd = DefaultCopyParameters.ForOwn(
            Original(currency: "USD", noLimit: StrategyParameters.LowestValueBit).Defaults, Profile(highest: 70, currency: "EUR"), At);
        Assert.Equal(new DefaultCopyParameters(null, null, null, null, StrategyParameters.AllBits), noLimitFromUsd);

        // The same with one currency: the "no limit" lowest and the profile's highest both taken.
        var noLimitSame = DefaultCopyParameters.ForOwn(
            Original(currency: "EUR", noLimit: StrategyParameters.LowestValueBit).Defaults, Profile(highest: 70, currency: "EUR"), At);
        Assert.Equal(new DefaultCopyParameters(null, null, 70, "EUR", StrategyParameters.EndTimeBit), noLimitSame);
    }

    [Fact]
    public void Own_TheCurrency_OnlyWhenAPriceIsFoundWithAValue()
    {
        var found = DefaultCopyParameters.ForOwn(
            Original(noLimit: StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit).Defaults,
            Profile(60, currency: "USD"),
            At);
        Assert.Equal(new DefaultCopyParameters(At.AddMinutes(60), null, null, null, 0), found);
    }

    [Fact]
    public void Platform_ThePricesAreNeverSet_EvenWithProfilePrices_TheEndTimeFromItsDuration()
    {
        var source = DefaultStrategySource.OfPlatform(Platform(NegotiationTypes.Sale, minutes: 20_160));
        var found = DefaultCopyParameters.Of(source, Profile(30, 10, 20, "USD"), At);
        Assert.Equal(new DefaultCopyParameters(At.AddDays(14), null, null, null, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit), found);
        Assert.Equal(["lowestValue", "highestValue"], found.NotSetNames);
    }

    // ---- The factory and the attach rule (2.2, 2.11, 2.17) ---------------------------------------

    [Fact]
    public void DefaultCopy_OfAnOwnDefault_CopiesItAsAnOriginalIsCopied_WithItsNotSetBits()
    {
        var own = Original(lowest: 40, currency: "USD", acceptNeedsOwner: false);
        var negotiation = Guid.NewGuid();
        var parameters = DefaultCopyParameters.ForOwn(own.Defaults, ParameterDefaults.None, At);
        var copy = AttachedStrategy.DefaultCopy(DefaultStrategySource.Own(own), Owner, negotiation, 2, At, parameters);

        Assert.Equal(
            (Owner, StrategyTargetKind.Negotiation, negotiation, own.Id, own.Version, (Guid?)null),
            (copy.OwnerParticipantId, copy.TargetKind, copy.TargetId, copy.SourceStrategyId, copy.SourceVersion, copy.SourceCopyId));
        Assert.Equal((own.Name, own.StrategyBody, own.MaxRounds, false, own.AcceptedTermsJson, true),
            (copy.Name, copy.StrategyBody, copy.MaxRounds, copy.AcceptNeedsOwner, copy.AcceptedTermsJson, copy.StricterAfterDeal));
        Assert.Equal(((decimal?)40, (decimal?)null, "USD", (DateTimeOffset?)null, (int?)null),
            (copy.LowestValue, copy.HighestValue, copy.Currency, copy.LatestEndAt, copy.EndsAfterMinutes));
        Assert.Equal((StrategyDefaultKind.Own, (string?)null, StrategyParameters.EndTimeBit | StrategyParameters.HighestValueBit),
            (copy.DefaultKind, copy.DefaultType, copy.NotSet));
        Assert.Equal((2u, At, (DateTimeOffset?)null, (DateTimeOffset?)null, (string?)null),
            (copy.Version, copy.AttachedAt, copy.UpdatedAt, copy.DetachedAt, copy.DetachReason));
    }

    [Fact]
    public void DefaultCopy_OfAPlatformDefault_TakesItsTextAndFixedGuardrails_ItsAcceptsAlwaysWait()
    {
        var platform = Platform(NegotiationTypes.Rental, version: 7, minutes: 120);
        var source = DefaultStrategySource.OfPlatform(platform);
        var negotiation = Guid.NewGuid();
        var copy = AttachedStrategy.DefaultCopy(source, Owner, negotiation, 0, At, DefaultCopyParameters.Of(source, Profile(30, 10, 20, "USD"), At));

        Assert.Equal((platform.Id, 7u, (Guid?)null), (copy.SourceStrategyId, copy.SourceVersion, copy.SourceCopyId));
        Assert.Equal((platform.Name, platform.StrategyBody, (int?)5, true, platform.AcceptedTermsJson, true),
            (copy.Name, copy.StrategyBody, copy.MaxRounds, copy.AcceptNeedsOwner, copy.AcceptedTermsJson, copy.StricterAfterDeal));
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null, (DateTimeOffset?)At.AddMinutes(120)),
            (copy.LowestValue, copy.HighestValue, copy.Currency, copy.LatestEndAt));
        Assert.Equal((StrategyDefaultKind.Platform, NegotiationTypes.Rental, StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit),
            (copy.DefaultKind, copy.DefaultType, copy.NotSet));
        Assert.Equal((Owner, negotiation, 0u), (copy.OwnerParticipantId, copy.TargetId, copy.Version));
    }

    [Fact]
    public void DefaultCopy_ANotSetParameterHoldsNoValue_WhateverIsPassed()
    {
        var source = DefaultStrategySource.OfPlatform(Platform(NegotiationTypes.Other));
        var copy = AttachedStrategy.DefaultCopy(source, Owner, Guid.NewGuid(), 0, At, new DefaultCopyParameters(At.AddDays(1), 5, 50, "USD", StrategyParameters.AllBits | 8));
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null, (DateTimeOffset?)null, StrategyParameters.AllBits),
            (copy.LowestValue, copy.HighestValue, copy.Currency, copy.LatestEndAt, copy.NotSet));
    }

    [Fact]
    public void DefaultCopy_OfAPlatformDefault_HoldsNoPrice_EvenWhenPricesArePassed()
    {
        // Parameters with no bit and prices (a caller's mistake, such as an own copy's): the copy
        // still holds no price and no currency, both price bits set, the end time kept (point I).
        var source = DefaultStrategySource.OfPlatform(Platform(NegotiationTypes.Sale));
        var copy = AttachedStrategy.DefaultCopy(source, Owner, Guid.NewGuid(), 0, At, new DefaultCopyParameters(At.AddDays(1), 5, 50, "USD", 0));
        Assert.Equal(((decimal?)null, (decimal?)null, (string?)null, (DateTimeOffset?)At.AddDays(1), StrategyParameters.LowestValueBit | StrategyParameters.HighestValueBit),
            (copy.LowestValue, copy.HighestValue, copy.Currency, copy.LatestEndAt, copy.NotSet));
    }

    [Fact]
    public void DefaultCopy_OfAnotherParticipantsOriginal_IsRefused()
        => Assert.Throws<ArgumentException>(() => AttachedStrategy.DefaultCopy(
            DefaultStrategySource.Own(Original(owner: "participant:other")), Owner, Guid.NewGuid(), 0, At, DefaultCopyParameters.ForOwn(ParameterDefaults.None, ParameterDefaults.None, At)));

    [Fact]
    public void T63_23_ADefaultCopy_IsNeverAnUnchangedCopyOfItsOriginal_ACopyMadeByAnAttachIs()
    {
        var own = Original(lowest: 40, highest: 90, currency: "USD", noLimit: StrategyParameters.EndTimeBit);
        var resolved = new ResolvedParameters(null, null, 40, 90, "USD", ParameterColumns.None, ParameterDefaults.None);
        var negotiation = Guid.NewGuid();

        var attached = AttachedStrategy.CopyOf(own, StrategyTargetKind.Negotiation, negotiation, 0, At, resolved);
        Assert.True(attached.IsUnchangedCopyOf(own, resolved));

        var byDefault = AttachedStrategy.DefaultCopy(DefaultStrategySource.Own(own), Owner, negotiation, 0, At, DefaultCopyParameters.ForOwn(own.Defaults, ParameterDefaults.None, At));
        Assert.Equal((attached.LowestValue, attached.HighestValue, attached.Currency, attached.LatestEndAt, 0),
            (byDefault.LowestValue, byDefault.HighestValue, byDefault.Currency, byDefault.LatestEndAt, byDefault.NotSet));
        Assert.False(byDefault.IsUnchangedCopyOf(own, resolved));
    }

    /// <summary>A platform default's row as the store gives it (the console's writes are T63c's).</summary>
    private static PlatformDefaultStrategy Row(string type, bool inUse, bool deleted)
    {
        var row = (PlatformDefaultStrategy)Activator.CreateInstance(typeof(PlatformDefaultStrategy), nonPublic: true)!;
        void Set(string name, object? value) => typeof(PlatformDefaultStrategy).GetProperty(name)!.SetValue(row, value);
        Set(nameof(PlatformDefaultStrategy.Id), Guid.NewGuid());
        Set(nameof(PlatformDefaultStrategy.NegotiationType), type);
        Set(nameof(PlatformDefaultStrategy.Name), "A draft");
        Set(nameof(PlatformDefaultStrategy.StrategyBody), "Be brief.");
        Set(nameof(PlatformDefaultStrategy.MaxRounds), 4);
        Set(nameof(PlatformDefaultStrategy.EndsAfterMinutes), 600);
        Set(nameof(PlatformDefaultStrategy.Version), 9u);
        Set(nameof(PlatformDefaultStrategy.InUse), inUse);
        Set(nameof(PlatformDefaultStrategy.DeletedAt), deleted ? At : null);
        return row;
    }
}

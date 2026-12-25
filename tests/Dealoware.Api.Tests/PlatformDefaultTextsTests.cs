using System.Globalization;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63-20 (E5.9, answer Q7, task document 2.5 and Appendix A): the five built-in platform default
/// strategies as the code holds them. Each name and guidance fits an original's sizes and holds
/// no contact details; no guidance names an amount (no digit) or a currency (no code, no sign);
/// each built-in seeds as in use and built in, with its fixed ID, 8 rounds, 20,160 minutes, no
/// accepted terms, not stricter after a deal, and accepts that wait for the person. The texts'
/// SHA-256 is pinned by T63f after the owner's OK, not here.
/// </summary>
public class PlatformDefaultTextsTests
{
    public static TheoryData<string> Types
    {
        get
        {
            var types = new TheoryData<string>();
            foreach (var type in NegotiationTypes.All)
                types.Add(type);
            return types;
        }
    }

    [Fact]
    public void T63_20_ThereIsOneBuiltInPerType_InTheTypesOrder_WithItsFixedId()
    {
        Assert.Equal(NegotiationTypes.All, PlatformDefaultBuiltIns.All.Select(b => b.NegotiationType).ToArray());
        Assert.Equal(
            [
                PlatformDefaultBuiltIns.SaleId, PlatformDefaultBuiltIns.RentalId, PlatformDefaultBuiltIns.ServiceId,
                PlatformDefaultBuiltIns.ExchangeId, PlatformDefaultBuiltIns.OtherId
            ],
            PlatformDefaultBuiltIns.All.Select(b => b.Id).ToArray());
        Assert.Equal("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101000", PlatformDefaultBuiltIns.SaleId.ToString("D"));
        Assert.Equal("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101400", PlatformDefaultBuiltIns.OtherId.ToString("D"));
        Assert.Equal(5, PlatformDefaultBuiltIns.All.Select(b => b.Id).Distinct().Count());
        Assert.Equal(5, PlatformDefaultBuiltIns.All.Select(b => b.Name).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void T63_20_EachText_FitsAnOriginalsSizes_AndHoldsNoContactDetails(string type)
    {
        var builtIn = PlatformDefaultBuiltIns.All.Single(b => b.NegotiationType == type);
        Assert.Equal(type, builtIn.NegotiationType);

        Assert.InRange(StrategyRules.CharacterCount(builtIn.Name), 1, 500);
        Assert.InRange(StrategyRules.CharacterCount(builtIn.StrategyBody), 1, 10_000);
        Assert.Empty(PlatformDefaultRules.NameFaults(builtIn.Name));
        Assert.Empty(PlatformDefaultRules.BodyFaults(builtIn.StrategyBody));
        Assert.False(OfferTerms.HasContactDetails(builtIn.Name));
        Assert.False(OfferTerms.HasContactDetails(builtIn.StrategyBody));
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void T63_20_NoText_NamesAnAmountOrACurrency(string type)
    {
        var builtIn = PlatformDefaultBuiltIns.All.Single(b => b.NegotiationType == type);
        foreach (var text in new[] { builtIn.Name, builtIn.StrategyBody })
        {
            // No digit at all, so no amount.
            Assert.DoesNotMatch("[0-9]", text);
            Assert.DoesNotContain(text, c => char.IsDigit(c));
            // No currency code (three capitals) and no currency sign.
            Assert.DoesNotMatch(new Regex(@"\b[A-Z]{3}\b", RegexOptions.CultureInvariant), text);
            Assert.DoesNotContain(text, c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol);
        }
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void T63_20_EachBuiltIn_SeedsInUse_WithTheFixedGuardrails(string type)
    {
        var builtIn = PlatformDefaultBuiltIns.All.Single(b => b.NegotiationType == type);
        var now = new DateTimeOffset(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

        var row = PlatformDefaultStrategy.FromBuiltIn(builtIn, now);

        Assert.Equal(builtIn.Id, row.Id);
        Assert.Equal(type, row.NegotiationType);
        Assert.Equal(builtIn.Name, row.Name);
        Assert.Equal(builtIn.StrategyBody, row.StrategyBody);
        Assert.True(row.InUse);
        Assert.True(row.IsBuiltIn);
        Assert.Equal(0u, row.Version);
        Assert.Equal(8, row.MaxRounds);
        Assert.Equal(20_160, row.EndsAfterMinutes);
        Assert.Null(row.AcceptedTermsJson);
        Assert.Empty(AcceptedTerms.FromStored(row.AcceptedTermsJson).Entries);
        Assert.False(row.StricterAfterDeal);
        Assert.Null(row.DeletedAt);
        Assert.Equal(now, row.CreatedAt);
        Assert.Equal(now, row.UpdatedAt);

        // The constants the copies read (2.8, 2.9).
        Assert.Equal(8, PlatformDefaultBuiltIns.MaxRounds);
        Assert.Equal(20_160, PlatformDefaultBuiltIns.EndsAfterMinutes);
        Assert.True(PlatformDefaultBuiltIns.AcceptNeedsOwner);
        Assert.Null(PlatformDefaultBuiltIns.AcceptedTermsJson);
        Assert.False(PlatformDefaultBuiltIns.StricterAfterDeal);
        Assert.Equal(0u, PlatformDefaultBuiltIns.Version);
    }
}

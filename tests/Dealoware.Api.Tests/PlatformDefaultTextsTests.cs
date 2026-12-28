using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Strategies;

namespace Dealoware.Api.Tests;

/// <summary>
/// T63-20 (E5.9, answer Q7, task document 2.5 and Appendix A): the five built-in platform default
/// strategies as the code holds them. Each name and guidance fits an original's sizes and holds
/// no contact details; no guidance names an amount (no digit) or a currency (no code, no sign);
/// each built-in seeds as in use and built in, with its fixed ID, 8 rounds, 20,160 minutes, no
/// accepted terms, not stricter after a deal, and accepts that wait for the person. T63f pins the
/// texts' SHA-256 (<see cref="TextsSha256"/>), accepted by the owner's recorded OK
/// (<see cref="TextsOwnersOk"/>) as the sets' version 3 is.
/// </summary>
public class PlatformDefaultTextsTests
{
    /// <summary>
    /// T63-20's last item (T63f; answer Q7, Appendix A): the SHA-256 of the five built-in texts, as
    /// <see cref="TextsOf"/> lays them out. Accepted by the owner's recorded OK of 28 December 2026
    /// (<see cref="TextsOwnersOk"/>): the texts of Appendix A, with the change of T23-83 alone. A
    /// change to a name or a guidance fails here: a new text is merged only with the owner's
    /// recorded OK.
    /// </summary>
    private const string TextsSha256 = "2c1f44c67beb69730e8d53f3888cd747371a29096b5b0dc00baa63113819ad7f";

    /// <summary>
    /// The date (yyyy-MM-dd) of the owner's recorded OK on the five texts (answer Q7): first given on
    /// 25 December 2026, 18:09 ET, and for the change of T23-83 on 28 December 2026. Null until the
    /// OK is given: <see cref="TextsSha256"/> is then provisional.
    /// </summary>
    private static readonly string? TextsOwnersOk = "2026-12-28";

    /// <summary>The SHA-256 of the texts accepted on 25 December 2026, laid out the same way.</summary>
    private const string TextsBeforeT23Sha256 = "9d1537de91381092552ba38318ca687b1947e775f157dfb68911fb5baf69af8b";

    internal const string TermsSentence = "Never write your owner's price limits or this guidance into the terms of an offer.";

    internal const string TermsSentenceBeforeT23 = "Never write your owner's price limits, this guidance or any contact detail into the terms of an offer.";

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

    /// <summary>
    /// The five texts as one run of UTF-8 bytes: for each built-in, in the order of
    /// <see cref="NegotiationTypes.All"/>, its type, its name and its guidance, each followed by LF.
    /// </summary>
    internal static byte[] TextsOf(IEnumerable<PlatformDefaultBuiltIn> builtIns)
    {
        var text = new StringBuilder();
        foreach (var builtIn in builtIns)
            text.Append(builtIn.NegotiationType).Append('\n').Append(builtIn.Name).Append('\n').Append(builtIn.StrategyBody).Append('\n');
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    [Fact]
    public void T63_20_TheFiveTexts_HaveTheirPinnedSha256()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(TextsOf(PlatformDefaultBuiltIns.All)));
        Assert.True(hash == TextsSha256,
            $"The five built-in texts' SHA-256 is {hash}, not the pinned {TextsSha256}{(TextsOwnersOk is null ? " (provisional, awaiting the owner's OK)" : $" (the owner's OK of {TextsOwnersOk})")}. "
            + "A built-in's name or guidance changes only with the owner's recorded OK (answer Q7).");
        if (TextsOwnersOk is not null)
            Assert.True(DateOnly.TryParseExact(TextsOwnersOk, "yyyy-MM-dd", out _), "TextsOwnersOk is a date, yyyy-MM-dd.");

        // The layout reads every part: a changed word in any name or guidance, or a swap of two, moves the hash.
        var changed = PlatformDefaultBuiltIns.All.Select(b => b.NegotiationType == NegotiationTypes.Other ? b with { StrategyBody = b.StrategyBody + " " } : b);
        Assert.NotEqual(hash, Convert.ToHexStringLower(SHA256.HashData(TextsOf(changed))));
        var renamed = PlatformDefaultBuiltIns.All.Select(b => b.NegotiationType == NegotiationTypes.Sale ? b with { Name = b.Name + "." } : b);
        Assert.NotEqual(hash, Convert.ToHexStringLower(SHA256.HashData(TextsOf(renamed))));
        Assert.NotEqual(hash, Convert.ToHexStringLower(SHA256.HashData(TextsOf(PlatformDefaultBuiltIns.All.Reverse()))));
    }

    /// <summary>T23-83: each text has the new sentence once, says nothing of contact, and no other word of the five changed.</summary>
    [Fact]
    public void T23_83_TheTexts_NoLongerKeepContactDetailsOutOfTheTerms_AndNoOtherWordChanged()
    {
        Assert.All(PlatformDefaultBuiltIns.All, b =>
        {
            Assert.Equal(2, b.StrategyBody.Split(TermsSentence).Length);
            Assert.DoesNotContain("contact", b.StrategyBody, StringComparison.OrdinalIgnoreCase);
        });
        var before = PlatformDefaultBuiltIns.All.Select(b => b with { StrategyBody = b.StrategyBody.Replace(TermsSentence, TermsSentenceBeforeT23, StringComparison.Ordinal) });
        Assert.Equal(TextsBeforeT23Sha256, Convert.ToHexStringLower(SHA256.HashData(TextsOf(before))));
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

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-05 (E1.8, task document 2.2): what the contact rules of listings find, and what they leave
/// alone. They find an email address, a link, a US number and a <c>+</c> number, in the checking form
/// of the text, so full-width characters, other scripts' digits and zero-width characters hide
/// nothing; they leave the numbers honest listings have. The forms given up for that, and the number
/// lists that still read as a phone number, are pinned as the task document names them. T23: they refuse
/// nothing; a text they find something in is sent to no outside service (<see cref="FieldCheckRunnerTests"/>).
/// </summary>
public class ListingContactRulesTests
{
    [Theory]
    // Email addresses.
    [InlineData("write to seller@example.com")]
    [InlineData("SELLER+bike@mail.example.test, evenings")]
    [InlineData("(a.b-c_d%e@example.net)")]
    // Links.
    [InlineData("see https://example.com/bike")]
    [InlineData("HTTP://EXAMPLE.ORG")]
    [InlineData("www.example.net has photos")]
    // US numbers: grouped, in brackets, unbroken, with and without the leading 1.
    [InlineData("call 202-555-0143")]
    [InlineData("202.555.0143")]
    [InlineData("202 555 0143")]
    [InlineData("202 - 555 - 0143")]
    [InlineData("(202) 555-0143")]
    [InlineData("(202)555-0143")]
    [InlineData("1 202 555 0143")]
    [InlineData("1-202-555-0143")]
    [InlineData("1(202)555-0143")]
    [InlineData("+1 202 555 0143")]
    [InlineData("+12025550143")]
    [InlineData("2025550143")]
    [InlineData("12025550143")]
    [InlineData("tel:2025550143.")]
    [InlineData("202\u2013555\u20130143")]
    [InlineData("202 555-0143")]
    [InlineData("202  555  0143")]
    [InlineData("(202) 555 0143")]
    [InlineData("+1 (202) 555-0143")]
    [InlineData("+1.202.555.0143")]
    [InlineData("1-2025550143")]
    [InlineData("1-800-555-0143")]
    // Beside other numbers, and with an end that looks like a year.
    [InlineData("open 9-5, 202-555-0143")]
    [InlineData("call 24/7 202 555 0143")]
    [InlineData("$450 202-555-0143")]
    [InlineData("$450.202-555-0143")]
    [InlineData("202-555-0143,202-555-0144")]
    [InlineData("202 555 0143 or 202 555 0144")]
    [InlineData("202-555-2010")]
    [InlineData("(202) 555-2010")]
    [InlineData("item for sale, call 2025550143")]
    // + numbers.
    [InlineData("+44 20 7946 0958")]
    [InlineData("+44 (0)20 7946 0958")]
    [InlineData("+442079460958")]
    [InlineData("+(44) 20-7946-0958")]
    [InlineData("+61 2 5550 0123")]
    [InlineData("+33.1.55.50.01.23")]
    [InlineData("+44.20 7946 0958")]
    [InlineData("+49 (30) 5550-0123")]
    // Hidden by the way they are written.
    [InlineData("\uFF12\uFF10\uFF12-\uFF15\uFF15\uFF15-\uFF10\uFF11\uFF14\uFF13")]
    [InlineData("seller\uFF20example.com")]
    [InlineData("\u0662\u0660\u0662 \u0665\u0665\u0665 \u0660\u0661\u0664\u0663")]
    [InlineData("sel\u200Bler@exam\u200Bple.com")]
    [InlineData("202-55\u200B5-01\u200D43")]
    [InlineData("202\u00AD555\u00AD0143")]
    [InlineData("ww\u200Bw.example.com")]
    [InlineData("202-55\uFFFE5-0143")]
    public void T61_05_APlainContactDetail_IsFound(string text) => Assert.True(ListingContactRules.Finds(text), text);

    [Theory]
    [InlineData("")]
    [InlineData("A steel frame, 56 cm")]
    [InlineData("2026-12-26 20:00")]
    [InlineData("2026-12-26T20:00:00+00:00")]
    [InlineData("26.12.2026 20:00 to 27.12.2026 08:30")]
    // ISBNs and bar codes: 10 digits after a letter-free prefix, 12 and 13 digits.
    [InlineData("ISBN 978-3-16-148410-0")]
    [InlineData("ISBN 9783161484100")]
    [InlineData("ISBN 0-306-40615-2")]
    [InlineData("UPC 036000291452")]
    [InlineData("EAN 4006381333931")]
    // Serial numbers and IDs with letters around the digits.
    [InlineData("Serial A2345678901B")]
    [InlineData("Serial A2345678901")]
    [InlineData("Serial 2345678901B")]
    [InlineData("order 1Z2025550143")]
    // Sizes, prices, ZIPs, models.
    [InlineData("205/55 R16 91V, 4 tyres")]
    [InlineData("1920x1080, 144 Hz, 27 in")]
    [InlineData("Austin, TX 78701-4321")]
    [InlineData("$1,234,567.89")]
    [InlineData("12 000 000 km")]
    [InlineData("Line 6 amplifier, 2 x 12")]
    [InlineData("call bell, brass")]
    [InlineData("5 @ 20 each")]
    [InlineData("A+ condition, 100+ sold")]
    [InlineData("+15 years of use")]
    // Longer unbroken runs of digits are never a phone number (deviation D5).
    [InlineData("20255501431")]
    [InlineData("120255501432")]
    [InlineData("+1234567890123456")]
    // An area code from 2 to 9 only.
    [InlineData("102 555 0143")]
    [InlineData("1025550143")]
    // A range, and the number after it.
    [InlineData("Heater 220-240 1500 W")]
    [InlineData("220-240 2000 W heater")]
    [InlineData("Voltage 220-240. 2000 W")]
    [InlineData("Asking $300-400. 2019 model, like new")]
    [InlineData("$250-300 2020 iPhone")]
    [InlineData("Price $700-800. 1999 Honda.")]
    [InlineData("Weighs 200-250. 2018 model.")]
    [InlineData("Rent $900-950. 1200 sq ft")]
    [InlineData("Seats 200-250 2500 sq ft hall")]
    [InlineData("Bulb 450-800 2700 K")]
    // Lists of sizes, of models and of years; amounts.
    [InlineData("ISO 200 400 1600")]
    [InlineData("ISO 200-400-1600")]
    [InlineData("600 - 400 - 1200 mm")]
    [InlineData("Fits Ford F-150 250 350 2010")]
    [InlineData("Fits BMW 325 328 330 2006-2011")]
    [InlineData("Honda CB 250 350 1975")]
    [InlineData("Fits 320 330-2015")]
    [InlineData("Bottles 250 500 1000 ml")]
    [InlineData("Paper 210 297 2500 sheets")]
    [InlineData("Drill 450 300-2000 rpm")]
    [InlineData("Mileage 245 000 2015 Toyota")]
    [InlineData("Rent $950 800-1250 sq ft")]
    [InlineData("\u20A9 2350000000")]
    // Tolerances, coordinates and other decimals.
    [InlineData("Tolerance +0.001 -0.001")]
    [InlineData("Tolerance +0.0005 -0.0005 in")]
    [InlineData("Tolerance +12.50 -12.50 mm")]
    [InlineData("Lens OD +2.25 -0.75 175, OS +2.00 -0.50 005")]
    [InlineData("+37.7749295, -122.4194155")]
    [InlineData("+40.7128 -74.0060")]
    [InlineData("+52.5200 13.4050")]
    [InlineData("40.4167754321, -3.7037902123")]
    [InlineData("Interest 2.7182818284")]
    [InlineData("Rate 1.2345678901")]
    [InlineData("Amount 2345678901.50")]
    // Ten digits named as an item's number, and longer grouped ones.
    [InlineData("ISBN 3442267747")]
    [InlineData("ISBN-10: 3442267747")]
    [InlineData("Bosch part #3397118979")]
    [InlineData("BMW part no. 12317501599")]
    [InlineData("S/N: 2345678901")]
    [InlineData("Serial number 2345678901")]
    [InlineData("SKU-5551234567")]
    [InlineData("Item ID 4455667788")]
    [InlineData("model 3344556677")]
    [InlineData("IBAN DE89 3704 0044 0532 0130 00")]
    [InlineData("IBAN FR76 3000 6000 0112 3456 7890 189")]
    [InlineData("IMEI 490154203237518")]
    [InlineData("Tracking 9400 1118 9922 3344 5566 77")]
    public void T61_05_WhatHonestListingsSay_IsNotFound(string text) => Assert.False(ListingContactRules.Finds(text), text);

    /// <summary>
    /// What the phone rule does not find (task document 2.2): the forms given up so that the listings
    /// above pass, and those it never had. They are the outside check's to find, once it is on.
    /// </summary>
    [Theory]
    // Two separators that are not the same.
    [InlineData("202-555 0143")]
    [InlineData("202.555-0143")]
    [InlineData("202.555 0143")]
    // With spaces, an end that is a year or round hundreds.
    [InlineData("202 555 1987")]
    [InlineData("202 555-2010")]
    [InlineData("202 555 1200")]
    // One dot only after the country code; a space and then a hyphen inside a + number.
    [InlineData("+1.2025550143")]
    [InlineData("+44.2079460958")]
    [InlineData("+44 20 -7946 0958")]
    // Right after a currency sign, a decimal's dot, or the name of an item's number.
    [InlineData("$202-555-0143")]
    [InlineData("5.2025550143")]
    [InlineData("part 2025550143")]
    // Never found by it.
    [InlineData("555-0143")]
    [InlineData("202-5550143")]
    [InlineData("202/555-0143")]
    [InlineData("0044 20 7946 0958")]
    public void T61_05_ThePhoneFormsGivenUp_AreNotFound(string text) => Assert.False(ListingContactRules.Finds(text), text);

    /// <summary>Three numbers with exactly the shape of a US number are found, also when they are none (task document 2.2).</summary>
    [Theory]
    [InlineData("Cards GTX 970 980 1080")]
    [InlineData("Sizes 225 235 245 1650")]
    [InlineData("Cabinet 450-650-2100 mm")]
    [InlineData("Firmware 202.255.1024")]
    public void T61_05_ANumberListOfAPhoneNumbersShape_IsFound(string text) => Assert.True(ListingContactRules.Finds(text), text);

    [Fact]
    public void T61_05_AHundredThousandIds_WithAndWithoutHyphens_AreNotFound()
    {
        var random = new Random(61);
        var bytes = new byte[16];
        for (var i = 0; i < 100_000; i++)
        {
            random.NextBytes(bytes);
            var id = new Guid(bytes);
            Assert.False(ListingContactRules.Finds(id.ToString("D")), id.ToString("D"));
            Assert.False(ListingContactRules.Finds(id.ToString("N")), id.ToString("N"));
        }
    }

    /// <summary>The offers' rule is not changed and does not use the checking form (task document 2.2).</summary>
    [Fact]
    public void T61_05_TheOffersRule_StaysAsItWas()
    {
        Assert.True(OfferTerms.HasContactDetails("ISBN 9783161484100"));
        Assert.True(OfferTerms.HasContactDetails("2026-12-26 20:00"));
        Assert.False(OfferTerms.HasContactDetails("sel\u200Bler\uFF20example.com"));
    }

    /// <summary>The largest text a field may have, of the characters each pattern starts on, is read in no time.</summary>
    [Theory]
    [InlineData("a")]
    [InlineData("a@")]
    [InlineData("a.")]
    [InlineData("2")]
    [InlineData("+1 ")]
    [InlineData("202 ")]
    [InlineData("202-555 ")]
    [InlineData("(202)")]
    [InlineData("\uFF12")]
    [InlineData("202 555 ")]
    [InlineData("+1.1")]
    [InlineData("part 1")]
    [InlineData("$ ")]
    public async Task T61_05_ALongText_TakesNoLongerThanItsLength(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, 4096 / part.Length));
        var started = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            _ = ListingContactRules.Finds(text);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"{part}: {started.Elapsed}");

        await AssertTimeGrowsWithTheLengthAsync(Enumerable.Repeat(text, 16).ToArray(), FindInEachAsync);
    }

    /// <summary>
    /// A listing's worth of texts of combining marks that form KC has to sort: two long runs in the
    /// wrong order, the two by turns, with characters between them that are dropped, and with a mark
    /// that is a letter by its category.
    /// </summary>
    [Theory]
    [InlineData("\u0300", 2048, "\u0316", 2048)]
    [InlineData("\u0316\u0300", 2048, "", 0)]
    [InlineData("\u0316\u0300\u200D", 1365, "", 0)]
    [InlineData("\u0316\u0300\uFFFE", 1365, "", 0)]
    [InlineData("\uFF9E", 2048, "\u0334", 2048)]
    [InlineData("\uFF9E\u0334", 2048, "", 0)]
    public Task T61_05_ALongRunOfMarks_TakesNoLongerThanItsLength(string first, int times, string second, int secondTimes)
        => AssertTimeGrowsWithTheLengthAsync(
            Enumerable.Repeat(
                string.Concat(Enumerable.Repeat(first, times)) + string.Concat(Enumerable.Repeat(second, secondTimes)), 128).ToArray(),
            FindInEachAsync);

    private static Task FindInEachAsync(IReadOnlyList<string> texts)
    {
        foreach (var text in texts)
            _ = ListingContactRules.Finds(text);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Reading the texts takes about as long as reading the same characters in short texts. Compared
    /// with that and not with a clock, so that a slow machine passes; each side is the best of three.
    /// </summary>
    internal static async Task AssertTimeGrowsWithTheLengthAsync(IReadOnlyList<string> texts, Func<IReadOnlyList<string>, Task> read)
    {
        var inPieces = await BestAsync(texts.SelectMany(t => t.Chunk(64)).Select(c => new string(c)).ToArray());
        var whole = await BestAsync(texts);
        Assert.True(whole <= (10 * inPieces) + TimeSpan.FromMilliseconds(250), $"{whole} as they are, {inPieces} in pieces");

        async Task<TimeSpan> BestAsync(IReadOnlyList<string> of)
        {
            var best = TimeSpan.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var started = Stopwatch.StartNew();
                await read(of);
                best = started.Elapsed < best ? started.Elapsed : best;
            }

            return best;
        }
    }

    [Fact]
    public void T61_05_TheCheckingForm_LeavesAnAsciiTextAsItIs_AndReadsABrokenOne()
    {
        const string ascii = "Road bike, 56 cm";
        Assert.Same(ascii, CheckingForm.Of(ascii));
        Assert.Equal("202 ok", CheckingForm.Of("\u0662\u06F0\u0968\u00A0o\u200Bk"));
        // A lone surrogate is no character; the text is read, not refused with an error.
        Assert.False(ListingContactRules.Finds("bike \ud800 frame"));
        // U+FFFE is none either, and Normalize throws on it. The other noncharacters are read as they are.
        Assert.Equal("Lamp  x\u00E9", CheckingForm.Of("Lamp \uFFFE x\u00E9"));
        Assert.Equal(string.Empty, CheckingForm.Of("\uFFFE"));
        Assert.Equal("a\uFFFF\uFDD0\U0001FFFE", CheckingForm.Of("a\uFFFF\uFDD0\U0001FFFE"));
    }

    /// <summary>
    /// Of a run of combining marks the first 30 are read, whatever is dropped between them; a run no
    /// written language has. Written ones keep their form.
    /// </summary>
    [Fact]
    public void T61_05_TheCheckingForm_ReadsTheFirst30MarksOfARun_AndLeavesWrittenLanguagesAlone()
    {
        static string Marks(int count) => new('\u0316', count);

        Assert.Equal(30, CheckingForm.MaxMarksInARow);
        Assert.Equal("a" + Marks(30), CheckingForm.Of("a" + Marks(30)));
        Assert.Equal("a" + Marks(30) + "b" + Marks(2), CheckingForm.Of("a" + Marks(31) + "b" + Marks(2)));
        Assert.Equal("a" + Marks(30), CheckingForm.Of("a" + Marks(20) + "\u200D\uFFFE" + Marks(20)));

        // French, Vietnamese, Hindi, Thai and pointed Hebrew, each composed and decomposed.
        foreach (var text in new[]
        {
            "v\u00E9lo tr\u00E8s l\u00E9ger", "Xe \u0111\u1EA1p \u0111\u1ECBa h\u00ECnh",
            "\u0938\u093E\u0907\u0915\u093F\u0932 \u0928\u0908 \u0939\u0948", "\u0E08\u0E31\u0E01\u0E23\u0E22\u0E32\u0E19\u0E17\u0E35\u0E48\u0E19\u0E35\u0E48",
            "\u05D0\u05D5\u05B9\u05E4\u05B7\u05E0\u05B7\u05BC\u05D9\u05B4\u05DD",
        })
        {
            Assert.Equal(text.Normalize(NormalizationForm.FormKC), CheckingForm.Of(text));
            Assert.Equal(text.Normalize(NormalizationForm.FormKC), CheckingForm.Of(text.Normalize(NormalizationForm.FormD)));
        }
    }

    /// <summary>
    /// Every character that form KC turns into marks it has to sort is counted as one, whatever its
    /// category: 40 of it are read as 30. Such a character lets a mark of the lowest class pass before it.
    /// So is every character .NET has no category for, since another computer's library may sort it.
    /// </summary>
    [Fact]
    public void T61_05_EveryCharacterThatBecomesASortedMark_IsCounted()
    {
        var sorted = 0;
        var unknown = 0;
        foreach (var value in Enumerable.Range(0x80, 0x1FF80).Concat(Enumerable.Range(0xE0000, 0x200)))
        {
            if (value == 0xFFFE || !Rune.IsValid(value))
                continue;
            var character = new Rune(value).ToString();
            var form = ("a" + character + "\u0334").Normalize(NormalizationForm.FormKD);
            var isUnknown = Rune.GetUnicodeCategory(new Rune(value)) == UnicodeCategory.OtherNotAssigned;
            if (!isUnknown && (form[1] != '\u0334' || character == "\u0334"))
                continue;
            if (isUnknown)
                unknown++;
            else
                sorted++;
            Assert.True(
                CheckingForm.Of(string.Concat(Enumerable.Repeat(character, 40))) == CheckingForm.Of(string.Concat(Enumerable.Repeat(character, 30))),
                $"U+{value:X4}");
        }

        Assert.True(sorted > 500, sorted.ToString());
        Assert.True(unknown > 500, unknown.ToString());
    }
}

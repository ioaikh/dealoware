using Dealoware.Domain.FieldChecks;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Tests;

/// <summary>
/// T61-05 (E1.8, task document 2.2): what the contact rules of listings find, and what they leave
/// alone. They find an email address, a link, a US number and a <c>+</c> number, in the checking form
/// of the text, so full-width characters, other scripts' digits and zero-width characters hide
/// nothing; they leave the numbers honest listings have. That each checked field of a listing goes
/// through them is <see cref="ListingFieldCheckTests"/>.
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
    // + numbers.
    [InlineData("+44 20 7946 0958")]
    [InlineData("+44 (0)20 7946 0958")]
    [InlineData("+442079460958")]
    [InlineData("+(44) 20-7946-0958")]
    [InlineData("+61 2 5550 0123")]
    // Hidden by the way they are written.
    [InlineData("\uFF12\uFF10\uFF12-\uFF15\uFF15\uFF15-\uFF10\uFF11\uFF14\uFF13")]
    [InlineData("seller\uFF20example.com")]
    [InlineData("\u0662\u0660\u0662 \u0665\u0665\u0665 \u0660\u0661\u0664\u0663")]
    [InlineData("sel\u200Bler@exam\u200Bple.com")]
    [InlineData("202-55\u200B5-01\u200D43")]
    [InlineData("202\u00AD555\u00AD0143")]
    [InlineData("ww\u200Bw.example.com")]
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
    public void T61_05_WhatHonestListingsSay_IsNotFound(string text) => Assert.False(ListingContactRules.Finds(text), text);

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
    public void T61_05_ALongText_TakesNoLongerThanItsLength(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, 4096 / part.Length));
        var started = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
            _ = ListingContactRules.Finds(text);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), $"{part}: {started.Elapsed}");
    }

    [Fact]
    public void T61_05_TheCheckingForm_LeavesAnAsciiTextAsItIs_AndReadsABrokenOne()
    {
        const string ascii = "Road bike, 56 cm";
        Assert.Same(ascii, CheckingForm.Of(ascii));
        Assert.Equal("202 ok", CheckingForm.Of("\u0662\u06F0\u0968\u00A0o\u200Bk"));
        // A lone surrogate is no character; the text is read, not refused with an error.
        Assert.False(ListingContactRules.Finds("bike \ud800 frame"));
    }
}

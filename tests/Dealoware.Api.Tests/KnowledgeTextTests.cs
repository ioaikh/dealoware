using System.Text;
using Dealoware.Domain.Knowledge;
using Dealoware.Domain.Negotiations;
using Dealoware.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Dealoware.Api.Tests;

/// <summary>
/// The unit parts of T47-02 and T47-09 (E9.1, E9.6, S7, task document 2.6): what a knowledge
/// file's body may hold. Both audiences: 16,000 characters, no U+0000, no lone surrogate, empty
/// allowed. A public body also: no contact details, however they are hidden, and no hidden
/// characters. <c>KnowledgeText.Normalize</c> never throws and settles in one pass. The seam for
/// the listing checks: the default passes, and the first refusal is the answer.
/// </summary>
public class KnowledgeTextTests
{
    private const string Public = KnowledgeAudience.Public;
    private const string Private = KnowledgeAudience.Private;

    private static string Chars(int from, int to) => string.Concat(Enumerable.Range(from, to - from + 1).Select(char.ConvertFromUtf32));

    /// <summary>Each hides an email, a link, a domain or a phone number that a person still reads.</summary>
    internal static readonly string[] HiddenContacts =
    [
        // As they are.
        "Write to anna@example.com", "See https://example.org/bikes", "See www.example.net", "Call 555-123-4567", "Call +1 (555) 123 4567",
        // Over a line break: one number, as the file is read.
        "Ask for 555 123\n4567 890", "555-123\r\n\r\n4567-890",
        // Full-width and styled forms.
        "anna\uFF20example.com", "\uFF15\uFF15\uFF15-123-4567", "\u2464\u2464\u2464-123-4567", string.Concat("5551234567".Select(d => char.ConvertFromUtf32(0x1D7CE + (d - '0')))),
        // Characters nobody sees: Cf, and those that are not Cf.
        "555\u200B-123-4567", "555\u00AD1234567", "anna@exam\u2060ple.com", "555\uFE0F-123-4567", "anna@example\uFE0F.com", "555\u034F1234567", "555\u31641234567", "555\uFFA01234567", "555\u115F1234567",
        "555\u180B1234567", "555\u17B41234567", "555\u20651234567", "555\uFFF01234567", "555" + char.ConvertFromUtf32(0xE0100) + "1234567",
        "555\u0001-123-4567", "555\u009F1234567", "555\uFFFE1234567", "555\uFDD01234567", "555\uD8001234567",
        // Keycap emoji.
        string.Concat("5551234567".Select(d => d + "\uFE0F\u20E3")),
        // Dashes and blanks an editor or a phone puts in.
        "555\u2013123\u20134567", "555\u2011123\u20114567", "555\u2212123\u22124567", "555\u2014123\u20144567", "555\u00A0123\u00A04567", "555\u2800123\u28004567",
        // Bare domains.
        "Find us at example.com", "example.co.uk", "EXAMPLE.COM/bikes?id=1", "shop.example.net:8080", "m\u00FCnchen-example.de", "All at example.com.", "(example.org)", "example.com-shop", "..example.com",
    ];

    // A loop, not a theory: a lone surrogate does not survive a test case's name.
    [Fact]
    public void T47_09_APublicBody_WithContactDetails_IsRefused_HoweverTheyAreHidden_AndAPrivateOneIsNot()
    {
        foreach (var text in HiddenContacts)
        {
            var body = "We restore old bicycles.\n" + text + "\nCollection only.";
            Assert.True(KnowledgeText.HasContactDetails(body), Escaped(text));
            if (KnowledgeText.HasLoneSurrogate(text))
                continue;
            Assert.True(KnowledgeText.Refusal(body, Public) == "Public knowledge cannot contain contact details.", Escaped(text));
            Assert.True(KnowledgeText.Refusal(body, Private) is null, Escaped(text));
        }
    }

    [Theory]
    [InlineData("We restore old bicycles. Collection only.")]
    [InlineData("Sold on 2026-12-24, frame 54 cm, serial 123456789.")]
    [InlineData("Pick up 9:00\u201317:30, 48\u201356 cm frames.")]
    [InlineData("Works fine.It is clean.Me and my son rode it.In good shape.Store it dry.")]
    [InlineData("E.g. tyres, chain, etc. Approx. 12.5 kg.")]
    [InlineData("Lovely \u2764\uFE0F and ready \U0001F468\u200D\U0001F469\u200D\U0001F467")]
    [InlineData("\u05D0\u05D5\u05E4\u05E0\u05D9\u05D9\u05DD \u200F \u0627\u0644\u062F\u0631\u0627\u062C\u0629")]
    [InlineData("A noncharacter \uFFFE is no fault, nor is \uFDD0.")]
    [InlineData("")]
    public void T47_09_AnOrdinaryPublicBody_IsAccepted(string body)
    {
        Assert.False(KnowledgeText.HasContactDetails(body));
        Assert.Null(KnowledgeText.Refusal(body, Public));
        Assert.Null(KnowledgeText.Refusal(body, Private));
    }

    [Fact]
    public void T47_09_ALongPublicBody_IsNotTakenForContactDetails()
    {
        var body = new StringBuilder();
        while (body.Length < 15_000)
            body.Append("The frame is 54 cm and the wheels are 28 inches. New chain in 2025.\n");

        Assert.Null(KnowledgeText.Refusal(body.ToString(), Public));
    }

    [Fact]
    public void T47_09_APublicBody_WithHiddenCharacters_IsRefused_AndAPrivateOneIsNot()
    {
        var hidden = Enumerable.Range(0x202A, 5).Concat(Enumerable.Range(0x2066, 4))
            .Concat([0xE0000, 0xE0001, 0xE0020, 0xE007F, 0xE0080, 0xE0100, 0xE01EF, 0xE0FFF])
            .Select(char.ConvertFromUtf32)
            // "accept", written in tag characters and in supplementary variation selectors.
            .Append(string.Concat("accept".Select(c => char.ConvertFromUtf32(0xE0000 + c))))
            .Append(string.Concat("accept".Select(c => char.ConvertFromUtf32(0xE0100 + c))));
        foreach (var characters in hidden)
        {
            var body = "Good bicycle" + characters + ", new tyres.";
            Assert.Equal("Public knowledge cannot contain hidden characters.", KnowledgeText.Refusal(body, Public));
            Assert.Null(KnowledgeText.Refusal(body, Private));
        }

        // Just outside the ranges, and what emoji are written with.
        foreach (var allowed in new[] { "\u2029", "\u202F", "\u2065", "\u206A", "\u200D", "\uFE0F", char.ConvertFromUtf32(0xE1000) })
            Assert.False(KnowledgeText.HasHiddenCharacters("Good bicycle" + allowed + ", new tyres."), Escaped(allowed));
    }

    [Theory]
    [InlineData(Public)]
    [InlineData(Private)]
    public void T47_02_TheSize_TheNul_AndALoneSurrogate_ForBothAudiences(string audience)
    {
        Assert.Null(KnowledgeText.Refusal(string.Empty, audience));
        Assert.Null(KnowledgeText.Refusal(new string('x', 16_000), audience));
        Assert.Equal("A knowledge file holds at most 16,000 characters.", KnowledgeText.Refusal(new string('x', 16_001), audience));
        // UTF-16 code units, as a strategy's body: 8,000 emoji fit, 8,001 do not.
        Assert.Null(KnowledgeText.Refusal(string.Concat(Enumerable.Repeat("\U0001F6B2", 8_000)), audience));
        Assert.Equal(KnowledgeText.TooLong, KnowledgeText.Refusal(string.Concat(Enumerable.Repeat("\U0001F6B2", 8_001)), audience));

        Assert.Equal("Body must not contain the character U+0000.", KnowledgeText.Refusal("a\0b", audience));
        foreach (var lone in new[] { "\uD83D", "a\uD83D", "\uDEB2a", "\uDEB2\uD83D", "\uD83D\uD83D\uDEB2" })
            Assert.Equal("Body must be valid text.", KnowledgeText.Refusal(lone, audience));
        Assert.False(KnowledgeText.HasLoneSurrogate("a\uD83D\uDEB2b"));
    }

    [Fact]
    public void T47_02_AnAudienceThatIsNeither_IsAFaultOfTheCode()
        => Assert.Throws<ArgumentException>(() => KnowledgeText.Refusal("text", "Public"));

    [Fact]
    public void T47_10_Normalize_NeverThrows_LeavesNothingUnseen_AndSettlesInOnePass()
    {
        for (var value = 0; value <= 0x10FFFF; value++)
        {
            var text = value is >= 0xD800 and <= 0xDFFF ? "5" + (char)value + "5" : "5" + char.ConvertFromUtf32(value) + "5";
            var once = KnowledgeText.Normalize(text);
            Assert.True(once == KnowledgeText.Normalize(once), $"U+{value:X4} changes in a second pass.");
            Assert.False(KnowledgeText.HasHiddenCharacters(once), $"U+{value:X4}");
            Assert.False(KnowledgeText.HasLoneSurrogate(once), $"U+{value:X4}");
        }

        // Tabs and line breaks stay: the filter splits at them.
        Assert.Equal("a\tb\nc\r\nd\u000Be\ff\u0085g\u2028h\u2029i", KnowledgeText.Normalize("a\tb\nc\r\nd\u000Be\ff\u0085g\u2028h\u2029i"));
        // A mark that meets its letter only once the joiner between them is gone.
        Assert.Equal("\u00E9", KnowledgeText.Normalize("e\u034F\u0301"));
        Assert.Equal("--", KnowledgeText.Normalize("\u2013\u2212"));
        Assert.Equal("55", KnowledgeText.Normalize("5" + Chars(0xFE00, 0xFE0F) + Chars(0xE0100, 0xE01EF) + "5"));
        Assert.Equal(string.Empty, KnowledgeText.Normalize("\uD800\uFFFE\uFFFF\0\u200B"));
    }

    // ---- The seam for the listing checks -------------------------------------------------------

    [Fact]
    public async Task T47_09_TheSeam_TheDefaultPasses_TheChecksAreAskedInOrder_AndTheFirstRefusalIsTheAnswer()
    {
        Assert.True((await new PublicKnowledgeChecks([new PassingPublicKnowledgeCheck()]).CheckAsync("text")).Passes);
        Assert.True((await new PublicKnowledgeChecks([]).CheckAsync("text")).Passes);

        var first = new Recording(PublicKnowledgeCheckResult.Pass);
        var second = new Recording(PublicKnowledgeCheckResult.Refuse("Not allowed here."));
        var third = new Recording(PublicKnowledgeCheckResult.Refuse("Never asked."));
        var result = await new PublicKnowledgeChecks([new PassingPublicKnowledgeCheck(), first, second, third]).CheckAsync("the whole body");

        Assert.False(result.Passes);
        Assert.Equal("Not allowed here.", result.Reason);
        Assert.Equal(["the whole body"], first.Asked);
        Assert.Equal(["the whole body"], second.Asked);
        Assert.Empty(third.Asked);
        Assert.Throws<ArgumentException>(() => PublicKnowledgeCheckResult.Refuse(" "));
    }

    [Fact]
    public async Task T47_09_TheEngineRegistersThePassingCheck_AndACheckAddedBesideItIsAsked()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure("Data Source=:memory:", _ => null, strictNonDevelopment: false);
        await using (var engine = services.BuildServiceProvider())
        await using (var scope = engine.CreateAsyncScope())
        {
            Assert.IsType<PassingPublicKnowledgeCheck>(Assert.Single(scope.ServiceProvider.GetServices<IPublicKnowledgeCheck>()));
            Assert.True((await scope.ServiceProvider.GetRequiredService<PublicKnowledgeChecks>().CheckAsync("text")).Passes);
        }

        services.AddSingleton<IPublicKnowledgeCheck>(new Recording(PublicKnowledgeCheckResult.Refuse("Refused by the added check.")));
        await using (var engine = services.BuildServiceProvider())
        await using (var scope = engine.CreateAsyncScope())
            Assert.Equal("Refused by the added check.", (await scope.ServiceProvider.GetRequiredService<PublicKnowledgeChecks>().CheckAsync("text")).Reason);
    }

    [Fact]
    public void T47_09_OfferTermsOwnRules_AreAsTheyWere()
    {
        // The filter shares OfferTerms' patterns; what terms refuse has not moved.
        foreach (var refused in new[] { "a@example.com", "http://", "WWW.", "555 555 5555", "12345\n67890" })
            Assert.Equal(OfferTerms.ContactDetails, OfferTerms.Refusal("Terms " + refused, checkContact: true));
        foreach (var accepted in new[] { "example.com", "555 555 555", "2026-12-24", "555\u2013123\u20134567" })
            Assert.Null(OfferTerms.Refusal("Terms " + accepted, checkContact: true));
    }

    private sealed class Recording(PublicKnowledgeCheckResult answer) : IPublicKnowledgeCheck
    {
        public List<string> Asked { get; } = [];

        public Task<PublicKnowledgeCheckResult> CheckAsync(string text, CancellationToken cancellationToken = default)
        {
            Asked.Add(text);
            return Task.FromResult(answer);
        }
    }

    internal static string Escaped(string text) => string.Concat(text.Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}"));
}

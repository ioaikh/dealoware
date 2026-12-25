namespace Dealoware.Api.Tests;

/// <summary>
/// The test helper <see cref="TestIds.WithoutGuids"/>: it takes out a GUID that holds a searched
/// value, so the absence check cannot fail by chance, and keeps the value where it stands outside
/// a GUID, so a real leak is still found.
/// </summary>
public class TestIdsTests
{
    // Shaped like the bot ID of CI run 51824548427, whose third group read 4321.
    private const string IdHoldingTheValue = "10d9f099-a552-4321-ac86-3e5b7c90f1d2";

    [Fact]
    public void WithoutGuids_TakesOutAGuidThatHoldsTheValue_InEitherCase()
    {
        var line = $"Doorway call: tool accept_offer, assistant bot {IdHoldingTheValue}, target {IdHoldingTheValue.ToUpperInvariant()}, outcome done, 12 ms";

        var without = TestIds.WithoutGuids(line);

        Assert.Equal("Doorway call: tool accept_offer, assistant bot <id>, target <id>, outcome done, 12 ms", without);
        Assert.DoesNotContain("4321", without, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutGuids_KeepsTheValueOutsideAGuid_ARealLeakIsStillFound()
    {
        // Also right against a GUID, with no separator, before or after it.
        var body = $$"""{"listingId":"{{IdHoldingTheValue}}","copy":{"endsAfterMinutes":4321},"note":"4321-{{IdHoldingTheValue}}","before":"x4321{{IdHoldingTheValue}}","after":"{{IdHoldingTheValue}}4321"}""";

        var without = TestIds.WithoutGuids(body);

        Assert.Equal("""{"listingId":"<id>","copy":{"endsAfterMinutes":4321},"note":"4321-<id>","before":"x4321<id>","after":"<id>4321"}""", without);
        Assert.Contains("4321", without, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutGuids_ChangesNothingElse_NoOtherHexTimeOrNumber()
    {
        // A GUID without its dashes, a GUID cut short, a time and plain numbers all stay.
        const string text = "10d9f099a5524321ac863e5b7c90f1d2 10d9f099-a552-4321-ac86 2026-12-25T18:27:50.4321535+00:00 4321 4321.77";

        Assert.Equal(text, TestIds.WithoutGuids(text));
    }
}
